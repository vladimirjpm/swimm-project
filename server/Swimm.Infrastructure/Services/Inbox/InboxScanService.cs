using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.Inbox;

/// <summary>
/// Обход папки Azure (docs/plans/azure-inbox-plan.md §4, §9, И1): список файлов <c>ISR/</c> → журнал
/// <c>Sys_InboxFiles</c>. Версия (путь + ETag) уже в журнале — пропуск без записи; иначе читаем, считаем
/// SHA-256: тот же хэш у строки не-<c>failed</c> под любым путём — <c>skipped-duplicate</c>, иначе <c>new</c>.
/// Файлы никуда не импортируются (И2/И4), в Blob не трогаем ничего.
/// </summary>
public sealed class InboxScanService : IInboxScanService
{
    private readonly SwimmDbContext _db;
    private readonly IInboxBlobStore _store;
    private readonly TimeProvider _time;

    public InboxScanService(SwimmDbContext db, IInboxBlobStore store, TimeProvider time)
    {
        _db = db;
        _store = store;
        _time = time;
    }

    public async Task<InboxScanReport> ScanAsync(bool dryRun, CancellationToken ct)
    {
        if (!_store.IsConfigured)
            return new InboxScanReport(false, 0, 0, 0, 0, 0, ["папка не настроена (Inbox:BlobAccountUrl пуст)"]);

        var blobs = await _store.ListAsync(InboxPathRules.ScanPrefix, ct);
        var lines = new List<string>();

        // Что уже в журнале: версии (путь + ETag) и хэши не-failed строк (первая по Id — «оригинал»).
        var known = (await _db.InboxFiles.AsNoTracking().Select(f => new { f.Path, f.ETag }).ToListAsync(ct))
            .Select(f => (f.Path, f.ETag)).ToHashSet();
        var firstByHash = new Dictionary<string, string>(StringComparer.Ordinal);
        var withHash = await _db.InboxFiles.AsNoTracking()
            .Where(f => f.ContentHash != null && f.Status != InboxFileStatuses.Failed)
            .OrderBy(f => f.Id).Select(f => new { Hash = f.ContentHash!, f.Path }).ToListAsync(ct);
        foreach (var f in withHash) firstByHash.TryAdd(f.Hash, f.Path);

        int listed = 0, added = 0, duplicates = 0, failed = 0, deferred = 0, unread = 0;
        var now = _time.GetUtcNow().UtcDateTime;

        foreach (var blob in blobs.OrderBy(b => b.LastModifiedUtc).ThenBy(b => b.Path, StringComparer.Ordinal))
        {
            var info = InboxPathRules.Parse(blob.Path);
            if (info is null) continue;
            listed++;
            if (known.Contains((blob.Path, blob.ETag))) continue;

            if (added + duplicates + failed >= InboxScanRules.MaxNewPerScan)
            {
                deferred++;
                continue;
            }

            var row = new InboxFile
            {
                Path = blob.Path,
                ETag = blob.ETag,
                Size = blob.Size,
                BlobLastModifiedAt = DateTime.SpecifyKind(blob.LastModifiedUtc, DateTimeKind.Utc),
                SeenAt = now,
                Country = info.Country,
                OrgCompId = info.OrgCompId,
                LogligId = info.LogligId,
            };

            var reject = InboxFileRules.RejectBySize(blob.Size);
            if (reject is null)
            {
                try
                {
                    var (hash, contentReject) = await ReadAsync(blob.Path, ct);
                    reject = contentReject;
                    row.ContentHash = hash;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Файл не прочитался (сеть, его как раз перезаписывают): строки в журнал НЕ пишем — иначе
                    // версия (путь + ETag) осталась бы «отказом» навсегда. Остальные файлы обходим, этот — в следующий заход.
                    unread++;
                    lines.Add($"не прочитан: {blob.Path} — {ex.Message.Split('\n', 2)[0].Trim()}");
                    continue;
                }
            }

            if (reject is not null)
            {
                row.Status = InboxFileStatuses.Failed;
                row.Note = reject;
                failed++;
                lines.Add($"отказ: {blob.Path} — {reject}");
            }
            else if (firstByHash.TryGetValue(row.ContentHash!, out var firstPath))
            {
                row.Status = InboxFileStatuses.SkippedDuplicate;
                row.Note = $"тот же файл: {firstPath}";
                duplicates++;
                lines.Add($"дубль: {blob.Path} — {row.Note}");
            }
            else
            {
                row.Status = InboxFileStatuses.New;
                firstByHash[row.ContentHash!] = blob.Path;
                added++;
                lines.Add($"новый: {blob.Path}");
            }

            known.Add((blob.Path, blob.ETag));
            if (!dryRun) _db.InboxFiles.Add(row);
        }

        if (!dryRun && _db.ChangeTracker.HasChanges()) await _db.SaveChangesAsync(ct);
        deferred += unread; // не прочитанные тоже ждут следующего захода
        if (deferred > 0) lines.Add($"ещё ждут: {deferred} (потолок {InboxScanRules.MaxNewPerScan} за обход)");
        return new InboxScanReport(true, listed, added, duplicates, failed, deferred, lines);
    }

    /// <summary>Читает файл: сигнатура PDF по первым байтам и SHA-256 всего содержимого.</summary>
    private async Task<(string? Hash, string? Reject)> ReadAsync(string path, CancellationToken ct)
    {
        await using var stream = await _store.OpenReadAsync(path, ct);
        var buffer = new byte[81920];
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var first = true;
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (first)
            {
                first = false;
                if (read < InboxFileRules.PdfSignature.Length)
                {
                    // Редкий короткий первый блок — добираем до длины сигнатуры.
                    while (read < InboxFileRules.PdfSignature.Length)
                    {
                        var more = await stream.ReadAsync(buffer.AsMemory(read, InboxFileRules.PdfSignature.Length - read), ct);
                        if (more == 0) break;
                        read += more;
                    }
                }
                var reject = InboxFileRules.RejectByContent(buffer.AsSpan(0, read));
                if (reject is not null) return (null, reject);
            }
            sha.AppendData(buffer, 0, read);
            total += read;
        }
        if (total == 0) return (null, "пустой файл");
        return (Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(), null);
    }
}
