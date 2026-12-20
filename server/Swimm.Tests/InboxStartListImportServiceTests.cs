using System.Text;
using Microsoft.EntityFrameworkCore;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.Inbox;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Занесение стартового листа из папки Azure (И2, docs/plans/azure-inbox-plan.md §9) на InMemory:
/// поддельное хранилище, разбор и занесение — моки (их правила проверены в своих тестах).
/// </summary>
public class InboxStartListImportServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 20);
    private const string Sheet = "ISR/20261222_comp500_loglig16174_A/start-list.pdf";

    private sealed class Store : IInboxBlobStore
    {
        public bool Configured = true;
        public int OpenCalls;
        public readonly Dictionary<string, (string ETag, byte[] Content)> Files = new();
        public bool IsConfigured => Configured;
        public void Put(string path, string etag, string content = "%PDF-1.4 лист") =>
            Files[path] = (etag, Encoding.UTF8.GetBytes(content));

        public Task<IReadOnlyList<InboxBlob>> ListAsync(string prefix, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<InboxBlob>>(Files
                .Select(f => new InboxBlob(f.Key, f.Value.ETag, f.Value.Content.Length, Now)).ToList());

        public Task<Stream> OpenReadAsync(string path, CancellationToken ct)
        {
            OpenCalls++;
            return Task.FromResult<Stream>(new MemoryStream(Files[path].Content));
        }
    }

    private sealed class FixedTime : TimeProvider
    {
        public DateTime Utc = Now;
        public override DateTimeOffset GetUtcNow() => new(Utc, TimeSpan.Zero);
    }

    private static SwimmDbContext Db() =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase("inbox-sl-" + Guid.NewGuid()).Options);

    private static DateTime D(int offset) =>
        DateTime.SpecifyKind(Today.AddDays(offset).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

    private static async Task SeedAsync(SwimmDbContext db, int compId = 500, int start = 2, int end = 6)
    {
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition
            { OrgCompId = compId, Name = "A", DateStart = D(start), DateEnd = D(end), LogligId = 16174 });
        await db.SaveChangesAsync();
    }

    private static StartListPullReport Pull(int compId, string status, string? error = null, int entries = 0) =>
        new(compId, 16174, status, error, 3, 0, entries, entries, 0, 0, 0, 0, 0, 0, Now);

    private static (InboxStartListImportService Svc, Mock<IStartListPdfParser> Parser, Mock<IStartListPullService> Puller, FixedTime Time)
        Make(SwimmDbContext db, Store store)
    {
        var parser = new Mock<IStartListPdfParser>();
        parser.Setup(p => p.Parse(It.IsAny<byte[]>())).Returns(new LogligStartListPdfDto(null, "A", []));
        var puller = new Mock<IStartListPullService>();
        puller.Setup(p => p.ImportSheetPdfAsync(It.IsAny<int>(), It.IsAny<LogligStartListPdfDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, LogligStartListPdfDto _, CancellationToken _) => Pull(id, "ok", entries: 120));
        var time = new FixedTime();
        return (new InboxStartListImportService(db, store, parser.Object, puller.Object, time), parser, puller, time);
    }

    [Fact]
    public async Task NewSheet_IsImported_AndVersionRemembered()
    {
        await using var db = Db();
        await SeedAsync(db);
        var store = new Store();
        store.Put(Sheet, "e1");
        store.Put("ISR/20261222_comp500_loglig16174_A/takanon.pdf", "t1");
        var (svc, _, puller, _) = Make(db, store);

        var report = await svc.RunAsync(Today, default);

        Assert.Equal(1, report.Imported);
        puller.Verify(p => p.ImportSheetPdfAsync(500, It.IsAny<LogligStartListPdfDto>(), It.IsAny<CancellationToken>()), Times.Once);
        var row = await db.InboxFiles.SingleAsync();
        Assert.Equal(InboxFileStatuses.Done, row.Status);
        Assert.Equal(InboxStartListImportRules.Kind, row.Kind);
        Assert.Equal(500, row.OrgCompId);
        Assert.Equal(64, row.ContentHash!.Length);
        Assert.Contains("120", row.Note);

        // Та же версия второй раз не читается и не заносится.
        var again = await svc.RunAsync(Today, default);
        Assert.Equal(0, again.Imported);
        Assert.Equal(1, store.OpenCalls);
        puller.Verify(p => p.ImportSheetPdfAsync(It.IsAny<int>(), It.IsAny<LogligStartListPdfDto>(), It.IsAny<CancellationToken>()), Times.Once);

        // Друг перезалил файл — новая версия заносится заново.
        store.Put(Sheet, "e2");
        Assert.Equal(1, (await svc.RunAsync(Today, default)).Imported);
        Assert.Equal(2, await db.InboxFiles.CountAsync());
    }

    [Fact]
    public async Task JournalRowFromScan_IsUpdatedNotDuplicated()
    {
        await using var db = Db();
        await SeedAsync(db);
        db.InboxFiles.Add(new InboxFile
            { Path = Sheet, ETag = "e1", Country = "ISR", OrgCompId = 500, Status = InboxFileStatuses.New, ContentHash = new string('a', 64) });
        await db.SaveChangesAsync();
        var store = new Store();
        store.Put(Sheet, "e1");

        await Make(db, store).Svc.RunAsync(Today, default);

        var row = await db.InboxFiles.SingleAsync();
        Assert.Equal(InboxFileStatuses.Done, row.Status);
        Assert.Equal(InboxStartListImportRules.Kind, row.Kind);
        Assert.Equal(new string('a', 64), row.ContentHash);
    }

    [Fact]
    public async Task BadFiles_AreRejectedWithReason_AndNotRetried()
    {
        await using var db = Db();
        await SeedAsync(db, 500);
        await SeedAsync(db, 501);
        await SeedAsync(db, 502);
        var store = new Store();
        store.Put(Sheet, "e1", "<html>это не PDF</html>");
        const string broken = "ISR/20261222_comp501_loglig1_B/start-list.pdf";
        const string foreign = "ISR/20261222_comp502_loglig2_C/start-list.pdf";
        store.Put(broken, "e1", "%PDF-битый");
        store.Put(foreign, "e1", "%PDF-чужой");
        var (svc, parser, puller, _) = Make(db, store);
        parser.Setup(p => p.Parse(It.Is<byte[]>(b => Encoding.UTF8.GetString(b).Contains("битый"))))
            .Throws(new InvalidDataException("нет таблицы"));
        puller.Setup(p => p.ImportSheetPdfAsync(502, It.IsAny<LogligStartListPdfDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(502, "error", "Дата листа не из дней соревнования"));

        var report = await svc.RunAsync(Today, default);

        Assert.Equal(3, report.Failed);
        Assert.Equal(0, report.Imported);
        var rows = await db.InboxFiles.ToDictionaryAsync(r => r.Path);
        Assert.All(rows.Values, r => Assert.Equal(InboxFileStatuses.Failed, r.Status));
        Assert.Equal("не PDF", rows[Sheet].Note);
        Assert.StartsWith("не разобрался: нет таблицы", rows[broken].Note);
        Assert.Equal("Дата листа не из дней соревнования", rows[foreign].Note);
        // Не PDF до разбора и занесения не доходит.
        puller.Verify(p => p.ImportSheetPdfAsync(500, It.IsAny<LogligStartListPdfDto>(), It.IsAny<CancellationToken>()), Times.Never);

        var opened = store.OpenCalls;
        Assert.Equal(0, (await svc.RunAsync(Today, default)).Failed);
        Assert.Equal(opened, store.OpenCalls);
    }

    [Fact]
    public async Task EmptySheet_IsRejected()
    {
        await using var db = Db();
        await SeedAsync(db);
        var store = new Store();
        store.Put(Sheet, "e1");
        var (svc, _, puller, _) = Make(db, store);
        puller.Setup(p => p.ImportSheetPdfAsync(500, It.IsAny<LogligStartListPdfDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Pull(500, "empty"));

        Assert.Equal(1, (await svc.RunAsync(Today, default)).Failed);
        Assert.Contains("empty", (await db.InboxFiles.SingleAsync()).Note);
    }

    [Fact]
    public async Task FinishedImportedOrUnknownCompetitions_AreLeftAlone()
    {
        await using var db = Db();
        await SeedAsync(db, 500, start: -3, end: -1);                 // закончилось
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition      // протокол уже затянут
            { OrgCompId = 501, Name = "B", DateStart = D(0), DateEnd = D(1), Status = DiscoveredCompetitionStatus.Imported });
        await db.SaveChangesAsync();
        var store = new Store();
        store.Put(Sheet, "e1");
        store.Put("ISR/20261220_comp501_loglig1_B/start-list.pdf", "e1");
        store.Put("ISR/20261220_comp999_loglig1_X/start-list.pdf", "e1"); // такого у нас нет
        store.Put("ISR/_cards/start-list.pdf", "e1");
        var (svc, _, puller, _) = Make(db, store);

        var report = await svc.RunAsync(Today, default);

        Assert.Equal(0, report.Imported + report.Failed);
        Assert.Equal(0, store.OpenCalls);
        Assert.Empty(db.InboxFiles);
        puller.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task LastDayOfCompetition_StillImports()
    {
        await using var db = Db();
        await SeedAsync(db, 500, start: -2, end: 0);
        var store = new Store();
        store.Put(Sheet, "e1");
        Assert.Equal(1, (await Make(db, store).Svc.RunAsync(Today, default)).Imported);
    }

    [Fact]
    public async Task Crash_WritesNoRow_AndRetriesOnlyAfterPause()
    {
        await using var db = Db();
        await SeedAsync(db);
        var store = new Store();
        store.Put(Sheet, "crash-" + Guid.NewGuid()); // версия своя: память о сбоях — на процесс
        var (svc, _, puller, time) = Make(db, store);
        puller.SetupSequence(p => p.ImportSheetPdfAsync(500, It.IsAny<LogligStartListPdfDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("база не ответила"))
            .ReturnsAsync(Pull(500, "ok", entries: 7));

        var first = await svc.RunAsync(Today, default);
        Assert.Equal(1, first.Deferred);
        Assert.Empty(db.InboxFiles);

        // Сразу — не трогаем; после паузы — заносим.
        Assert.Equal(1, (await svc.RunAsync(Today, default)).Deferred);
        Assert.Equal(1, store.OpenCalls);
        time.Utc = Now + InboxStartListImportRules.RetryAfter + TimeSpan.FromSeconds(1);
        Assert.Equal(1, (await svc.RunAsync(Today, default)).Imported);
    }

    [Fact]
    public async Task NoMoreThanLimitPerRun()
    {
        await using var db = Db();
        var store = new Store();
        for (var i = 0; i < InboxStartListImportRules.MaxPerRun + 2; i++)
        {
            await SeedAsync(db, 600 + i);
            store.Put($"ISR/20261222_comp{600 + i}_loglig1_X/start-list.pdf", "e1");
        }
        var (svc, _, _, _) = Make(db, store);

        var report = await svc.RunAsync(Today, default);
        Assert.Equal(InboxStartListImportRules.MaxPerRun, report.Imported);
        Assert.Equal(2, report.Deferred);
        Assert.Equal(2, (await svc.RunAsync(Today, default)).Imported);
    }

    [Fact]
    public async Task StoreNotConfigured_DoesNothing()
    {
        await using var db = Db();
        var report = await Make(db, new Store { Configured = false }).Svc.RunAsync(Today, default);
        Assert.False(report.Configured);
    }

    // ── Статус и отчёт: сигнал занесению и отказ файлу ───────────────────────

    private sealed class Signal : IInboxImportSignal
    {
        public int Count;
        public void Notify() => Count++;
        public Task WaitAsync(CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task Report_FoundStartList_WakesImport()
    {
        await using var db = Db();
        await SeedAsync(db);
        var signal = new Signal();
        var svc = new InboxService(db, importSignal: signal);
        var key = (await svc.CreateKeyAsync("друг", Now.AddDays(1))).Id;

        Assert.True((await svc.ReportAsync(key, new("comp500.SL_ALL", "not_found"), Today, Now)).Accepted);
        Assert.True((await svc.ReportAsync(key, new("comp500.REGULATION", "found"), Today, Now)).Accepted);
        Assert.Equal(0, signal.Count);
        Assert.True((await svc.ReportAsync(key, new("comp500.SL_ALL", "found"), Today, Now)).Accepted);
        Assert.Equal(1, signal.Count);
    }

    [Fact]
    public async Task Status_PendingSheet_WakesImport_RejectedSheet_IsAskedAgain()
    {
        await using var db = Db();
        await SeedAsync(db);
        var store = new Store();
        store.Put(Sheet, "e1");
        var signal = new Signal();
        var svc = new InboxService(db, store, importSignal: signal);

        // Лежит, ещё не разбирался: для друга «скачан», занесение разбужено.
        var pending = await svc.GetStatusAsync(Today, Now);
        Assert.Equal("downloaded", pending.Competitions.Single().Files["SL_ALL"].Status);
        Assert.Equal(1, signal.Count);

        // Занесение файл не приняло: задание возвращается с причиной, занесение зря не будим.
        db.InboxFiles.Add(new InboxFile
        {
            Path = Sheet, ETag = "e1", Country = "ISR", OrgCompId = 500, Kind = InboxStartListImportRules.Kind,
            Status = InboxFileStatuses.Failed, Note = "не PDF",
        });
        await db.SaveChangesAsync();
        var rejected = await svc.GetStatusAsync(Today, Now);
        var file = rejected.Competitions.Single().Files["SL_ALL"];
        Assert.Equal("to_download", file.Status);
        Assert.Equal("не PDF", file.Rejected);
        Assert.Contains("не подошёл: не PDF", rejected.Tasks.Single(t => t.Id == "comp500.SL_ALL").What);
        Assert.Contains("не подошёл: не PDF", Swimm.API.Inbox.InboxStatusHtml.Render(rejected));
        Assert.Equal(1, signal.Count);

        // Друг положил новый файл — снова «скачан» и сигнал.
        store.Put(Sheet, "e2");
        var replaced = await svc.GetStatusAsync(Today, Now);
        Assert.Equal("downloaded", replaced.Competitions.Single().Files["SL_ALL"].Status);
        Assert.Null(replaced.Competitions.Single().Files["SL_ALL"].Rejected);
        Assert.Equal(2, signal.Count);
    }
}
