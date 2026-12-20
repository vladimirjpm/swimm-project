using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.Inbox;

/// <summary>
/// Занесение стартового листа из папки Azure (И2, docs/plans/azure-inbox-plan.md §9). Берёт
/// <c>start-list.pdf</c> папок соревнований, которые ещё не закончились, и заносит тем же путём, что кнопка
/// «Из PDF» (<see cref="IStartListPullService.ImportSheetPdfAsync"/>: сверка даты и названия — там).
///
/// Что уже сделано, помнит журнал <c>Sys_InboxFiles</c>: строка версии (путь + ETag) с
/// <c>Kind = start-list</c> — <c>done</c> или <c>failed</c> с причиной. Файл не подошёл — отказ остаётся за
/// этой версией, друг кладёт новую. Сбой не по вине файла (база, сеть) строки не пишет: версия пойдёт в
/// следующий проход, но не раньше <see cref="InboxStartListImportRules.RetryAfter"/>.
/// </summary>
public sealed class InboxStartListImportService(
    SwimmDbContext db, IInboxBlobStore store, IStartListPdfParser parser, IStartListPullService pull,
    TimeProvider time, ILogger<InboxStartListImportService>? log = null) : IInboxStartListImportService
{
    /// <summary>Версии, на которых проход недавно упал (путь + ETag → когда). На процесс.</summary>
    private static readonly ConcurrentDictionary<string, DateTime> Stumbled = new();

    public async Task<InboxStartListImportReport> RunAsync(DateOnly today, CancellationToken ct)
    {
        if (!store.IsConfigured)
            return new InboxStartListImportReport(false, 0, 0, 0, ["папка не настроена (Inbox:BlobAccountUrl пуст)"]);

        var files = (await store.ListAsync(InboxPathRules.ScanPrefix, ct))
            .Select(b => (Blob: b, CompId: InboxStartListImportRules.CompIdOf(b)))
            .Where(x => x.CompId is not null)
            .Select(x => (x.Blob, CompId: x.CompId!.Value))
            .OrderBy(x => x.Blob.LastModifiedUtc).ThenBy(x => x.Blob.Path, StringComparer.Ordinal)
            .ToList();
        var lines = new List<string>();
        if (files.Count == 0) return new InboxStartListImportReport(true, 0, 0, 0, lines);

        // Только соревнования, которые ещё идут или впереди: лист прошедшего старта никому не нужен,
        // а старые файлы папки при первом включении занесения поехали бы в базу разом.
        var todayUtc = DateTime.SpecifyKind(today.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        var compIds = files.Select(f => f.CompId).Distinct().ToList();
        var live = (await db.DiscoveredCompetitions.AsNoTracking()
                .Where(d => compIds.Contains(d.OrgCompId) && d.Discipline == Disciplines.Swimming
                            && d.Status != DiscoveredCompetitionStatus.Ignored
                            && d.Status != DiscoveredCompetitionStatus.Imported
                            && d.MissingSince == null && d.DateEnd >= todayUtc)
                .Select(d => d.OrgCompId).ToListAsync(ct))
            .ToHashSet();
        files = files.Where(f => live.Contains(f.CompId)).ToList();
        if (files.Count == 0) return new InboxStartListImportReport(true, 0, 0, 0, lines);

        var paths = files.Select(f => f.Blob.Path).ToList();
        var journal = await db.InboxFiles.Where(r => paths.Contains(r.Path)).ToListAsync(ct);

        int imported = 0, failed = 0, deferred = 0;
        var now = time.GetUtcNow().UtcDateTime;
        foreach (var (blob, compId) in files)
        {
            var row = journal.FirstOrDefault(r => r.Path == blob.Path && r.ETag == blob.ETag);
            if (row?.Kind == InboxStartListImportRules.Kind) continue;

            var version = blob.Path + "\n" + blob.ETag;
            if (Stumbled.TryGetValue(version, out var at) && now - at < InboxStartListImportRules.RetryAfter)
            {
                deferred++;
                continue;
            }
            if (imported + failed >= InboxStartListImportRules.MaxPerRun)
            {
                deferred++;
                continue;
            }

            string? hash = null;
            string? reject = InboxFileRules.RejectBySize(blob.Size);
            StartListPullReport? report = null;
            try
            {
                if (reject is null)
                {
                    var bytes = await ReadAsync(blob, ct);
                    reject = InboxFileRules.RejectByContent(bytes.AsSpan(0, Math.Min(bytes.Length, 16)));
                    hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                    if (reject is null)
                    {
                        LogligStartListPdfDto? sheet = null;
                        try
                        {
                            sheet = parser.Parse(bytes);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            // Битый PDF у PdfPig — своё исключение; любое здесь — «файл не тот».
                            reject = "не разобрался: " + ex.Message;
                        }
                        if (sheet is not null)
                        {
                            report = await pull.ImportSheetPdfAsync(compId, sheet, ct);
                            if (!InboxStartListImportRules.Accepted(report.Status))
                                reject = report.Error ?? $"заявок не записано ({report.Status})";
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // База или хранилище, не файл: строки не пишем, версия пойдёт в следующий проход.
                db.ChangeTracker.Clear();
                journal = await db.InboxFiles.Where(r => paths.Contains(r.Path)).ToListAsync(ct);
                Stumbled[version] = now;
                deferred++;
                log?.LogWarning(ex, "Стартовый лист из папки: {Path} — сбой, повторим позже", blob.Path);
                lines.Add($"сбой: {blob.Path} — {InboxStartListImportRules.Note(ex.Message)}");
                continue;
            }

            if (row is null)
            {
                var info = InboxPathRules.Parse(blob.Path)!;
                row = new InboxFile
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
                db.InboxFiles.Add(row);
                journal.Add(row);
            }
            row.Kind = InboxStartListImportRules.Kind;
            row.SeenAt = now; // у строки обхода — когда разобрали: по нему карточка службы показывает «последний файл»
            row.ContentHash ??= hash;
            if (reject is null)
            {
                row.Status = InboxFileStatuses.Done;
                row.Note = $"заявок {report!.Entries}: +{report.Added}, перенесено {report.Moved}, снято {report.Removed}";
                imported++;
                lines.Add($"занесён: {blob.Path} — {row.Note}");
            }
            else
            {
                row.Status = InboxFileStatuses.Failed;
                row.Note = InboxStartListImportRules.Note(reject);
                failed++;
                lines.Add($"отказ: {blob.Path} — {row.Note}");
            }
            await db.SaveChangesAsync(ct);
            Stumbled.TryRemove(version, out _);
        }

        if (deferred > 0) lines.Add($"ещё ждут: {deferred}");
        return new InboxStartListImportReport(true, imported, failed, deferred, lines);
    }

    public async Task<IReadOnlyList<InboxStartListImportRow>> RecentAsync(int take, CancellationToken ct) =>
        await db.InboxFiles.AsNoTracking()
            .Where(r => r.Kind == InboxStartListImportRules.Kind)
            .OrderByDescending(r => r.Id).Take(take)
            .Select(r => new InboxStartListImportRow(r.Path, r.OrgCompId, r.SeenAt, r.Status, r.Note))
            .ToListAsync(ct);

    private async Task<byte[]> ReadAsync(InboxBlob blob, CancellationToken ct)
    {
        await using var stream = await store.OpenReadAsync(blob.Path, ct);
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            ms.Write(buffer, 0, read);
            // Размер в списке мог устареть, пока файл перезаписывают, — потолок держим и при чтении.
            if (ms.Length > InboxFileRules.MaxSizeBytes) throw new IOException("файл вырос больше 20 МБ во время чтения");
        }
        return ms.ToArray();
    }
}
