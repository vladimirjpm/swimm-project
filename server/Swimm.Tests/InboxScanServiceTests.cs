using System.Text;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.Inbox;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Обход папки Azure (docs/plans/azure-inbox-plan.md §4, И1) на InMemory с поддельным хранилищем.
/// </summary>
public class InboxScanServiceTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 8, 0, 0, DateTimeKind.Utc);
    private const string Folder = "ISR/20261210_comp16929_loglig16322_cup/";

    private sealed class FakeStore : IInboxBlobStore
    {
        public bool Configured = true;
        public int ListCalls, OpenCalls;
        public string? BrokenPath;
        public readonly Dictionary<string, (string ETag, byte[] Content)> Files = new();
        public bool IsConfigured => Configured;

        public void Put(string path, string etag, string content) => Files[path] = (etag, Encoding.UTF8.GetBytes(content));
        public void Put(string path, string etag, byte[] content) => Files[path] = (etag, content);

        public Task<IReadOnlyList<InboxBlob>> ListAsync(string prefix, CancellationToken ct)
        {
            ListCalls++;
            IReadOnlyList<InboxBlob> list = Files.Where(f => f.Key.StartsWith(prefix, StringComparison.Ordinal))
                .Select(f => new InboxBlob(f.Key, f.Value.ETag, f.Value.Content.Length, T0)).ToList();
            return Task.FromResult(list);
        }

        public Task<Stream> OpenReadAsync(string path, CancellationToken ct)
        {
            OpenCalls++;
            if (path == BrokenPath) throw new IOException("сеть оборвалась");
            return Task.FromResult<Stream>(new MemoryStream(Files[path].Content));
        }
    }

    private sealed class FixedTime(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private static SwimmDbContext Db(string? name = null) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name ?? "inbox-scan-" + Guid.NewGuid()).Options);

    private static InboxScanService Svc(SwimmDbContext db, FakeStore store) => new(db, store, new FixedTime(T0));

    [Fact]
    public async Task NewFile_WritesNewRow()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "a.pdf", "e1", "%PDF-1.4 a");

        var report = await Svc(db, store).ScanAsync(false, default);

        Assert.True(report.Configured);
        Assert.Equal(1, report.New);
        var row = await db.InboxFiles.SingleAsync();
        Assert.Equal(InboxFileStatuses.New, row.Status);
        Assert.Equal("ISR", row.Country);
        Assert.Equal(16929, row.OrgCompId);
        Assert.Equal(16322, row.LogligId);
        Assert.Equal(64, row.ContentHash!.Length);
        Assert.Equal(T0, row.SeenAt);
    }

    [Fact]
    public async Task UnreadableFile_IsSkippedWithoutRow_OthersStillJournaled()
    {
        await using var db = Db();
        var store = new FakeStore { BrokenPath = Folder + "a.pdf" };
        store.Put(Folder + "a.pdf", "e1", "%PDF-1.4 a");
        store.Put(Folder + "b.pdf", "e2", "%PDF-1.4 b");

        var report = await Svc(db, store).ScanAsync(false, default);

        Assert.Equal(1, report.New);
        Assert.Equal(1, report.Deferred);
        Assert.Equal(Folder + "b.pdf", (await db.InboxFiles.SingleAsync()).Path);

        // Следующий заход: файл читается — попадает в журнал, отказом он не остался.
        store.BrokenPath = null;
        var second = await Svc(db, store).ScanAsync(false, default);
        Assert.Equal(1, second.New);
        Assert.Equal(2, await db.InboxFiles.CountAsync());
    }

    [Fact]
    public async Task SecondScan_WritesNothing()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "a.pdf", "e1", "%PDF-1.4 a");
        var svc = Svc(db, store);
        await svc.ScanAsync(false, default);
        var opened = store.OpenCalls;

        var report = await svc.ScanAsync(false, default);

        Assert.Equal(0, report.New + report.Duplicates + report.Failed);
        Assert.Equal(1, await db.InboxFiles.CountAsync());
        Assert.Equal(opened, store.OpenCalls);   // известную версию заново не читаем
    }

    [Fact]
    public async Task SamePath_NewEtagAndNewContent_SecondNewRow()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "a.pdf", "e1", "%PDF-1.4 a");
        var svc = Svc(db, store);
        await svc.ScanAsync(false, default);

        store.Put(Folder + "a.pdf", "e2", "%PDF-1.4 b — с эстафетами");
        var report = await svc.ScanAsync(false, default);

        Assert.Equal(1, report.New);
        var rows = await db.InboxFiles.OrderBy(f => f.Id).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(InboxFileStatuses.New, r.Status));
    }

    [Fact]
    public async Task SameContent_OtherName_IsDuplicate()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "a.pdf", "e1", "%PDF-1.4 same");
        var svc = Svc(db, store);
        await svc.ScanAsync(false, default);

        store.Put(Folder + "copy.pdf", "e9", "%PDF-1.4 same");
        var report = await svc.ScanAsync(false, default);

        Assert.Equal(1, report.Duplicates);
        var dup = await db.InboxFiles.SingleAsync(f => f.Path == Folder + "copy.pdf");
        Assert.Equal(InboxFileStatuses.SkippedDuplicate, dup.Status);
        Assert.Equal("тот же файл: " + Folder + "a.pdf", dup.Note);
    }

    [Fact]
    public async Task NewEtag_SameContent_IsDuplicate()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "a.pdf", "e1", "%PDF-1.4 same");
        var svc = Svc(db, store);
        await svc.ScanAsync(false, default);

        store.Put(Folder + "a.pdf", "e2", "%PDF-1.4 same");   // друг перезаписал тем же файлом
        var report = await svc.ScanAsync(false, default);

        Assert.Equal(1, report.Duplicates);
        Assert.Equal(2, await db.InboxFiles.CountAsync());
    }

    [Fact]
    public async Task NotPdf_IsFailed_AndSameFileLaterIsNotDuplicateOfFailed()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "x.pdf", "e1", "это не пдф");
        var svc = Svc(db, store);
        var first = await svc.ScanAsync(false, default);
        Assert.Equal(1, first.Failed);
        Assert.Equal("не PDF", (await db.InboxFiles.SingleAsync()).Note);

        store.Put(Folder + "y.pdf", "e2", "это не пдф");
        var second = await svc.ScanAsync(false, default);

        // Второй такой же файл — снова failed, а не дубль failed-строки.
        Assert.Equal(1, second.Failed);
        Assert.Equal(0, second.Duplicates);
        Assert.All(await db.InboxFiles.ToListAsync(), r => Assert.Equal(InboxFileStatuses.Failed, r.Status));
    }

    [Fact]
    public async Task FailedRow_KeepsNoHash_SoItCannotBlockLaterFiles()
    {
        // Отказ не хранит хэш, поэтому не может «занять» хэш нормального файла.
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "x.pdf", "e1", "garbage");
        await Svc(db, store).ScanAsync(false, default);

        Assert.Null((await db.InboxFiles.SingleAsync()).ContentHash);
    }

    [Fact]
    public async Task TooBig_Failed_WithoutReading()
    {
        await using var db = Db();
        var store = new FakeStore();
        var big = new byte[InboxFileRules.MaxSizeBytes + 1];
        "%PDF-"u8.CopyTo(big);
        store.Put(Folder + "big.pdf", "e1", big);

        var report = await Svc(db, store).ScanAsync(false, default);

        Assert.Equal(1, report.Failed);
        Assert.Equal(0, store.OpenCalls);
        var row = await db.InboxFiles.SingleAsync();
        Assert.Equal("больше 20 МБ", row.Note);
        Assert.Null(row.ContentHash);
    }

    [Fact]
    public async Task EmptyFile_Failed()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "e.pdf", "e1", Array.Empty<byte>());

        var report = await Svc(db, store).ScanAsync(false, default);

        Assert.Equal(1, report.Failed);
        Assert.Equal("пустой файл", (await db.InboxFiles.SingleAsync()).Note);
    }

    [Fact]
    public async Task ServiceFilesAndForeignPrefix_AreIgnored()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "_итог.txt", "e1", "x");
        store.Put("ISR/_readme.txt", "e2", "x");
        store.Put("ISR/loose.pdf", "e3", "%PDF-1");
        store.Put("USA/20261210_comp1/a.pdf", "e4", "%PDF-1");   // чужой префикс в И1 не обходим

        var report = await Svc(db, store).ScanAsync(false, default);

        Assert.Equal(0, report.Listed);
        Assert.Empty(await db.InboxFiles.ToListAsync());
    }

    [Fact]
    public async Task DryRun_WritesNothing_ButCounts()
    {
        await using var db = Db();
        var store = new FakeStore();
        store.Put(Folder + "a.pdf", "e1", "%PDF-1.4 a");
        store.Put(Folder + "b.pdf", "e2", "%PDF-1.4 a");   // дубль внутри самого обхода

        var report = await Svc(db, store).ScanAsync(true, default);

        Assert.Equal(1, report.New);
        Assert.Equal(1, report.Duplicates);
        Assert.Empty(await db.InboxFiles.ToListAsync());
    }

    [Fact]
    public async Task NotConfigured_ReportsAndNeverListsOrReads()
    {
        await using var db = Db();
        var store = new FakeStore { Configured = false };

        var report = await Svc(db, store).ScanAsync(false, default);

        Assert.False(report.Configured);
        Assert.Equal(0, store.ListCalls);
        Assert.Equal(0, store.OpenCalls);
    }

    [Fact]
    public async Task Ceiling_50NewPerScan_RestWaits()
    {
        await using var db = Db();
        var store = new FakeStore();
        for (var i = 0; i < 60; i++) store.Put($"{Folder}f{i:D2}.pdf", "e" + i, "%PDF-1.4 unique " + i);
        var svc = Svc(db, store);

        var first = await svc.ScanAsync(false, default);

        Assert.Equal(InboxScanRules.MaxNewPerScan, first.New);
        Assert.Equal(10, first.Deferred);
        Assert.Equal(50, await db.InboxFiles.CountAsync());

        var second = await svc.ScanAsync(false, default);
        Assert.Equal(10, second.New);
        Assert.Equal(0, second.Deferred);
        Assert.Equal(60, await db.InboxFiles.CountAsync());
    }
}
