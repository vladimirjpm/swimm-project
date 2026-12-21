using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Sources;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.Sources;

/// <summary>
/// Задача <c>source-docs</c> (docs/plans/data-sources-plan.md §5): один прогон по одному источнику.
/// <list type="number">
/// <item>Список источника (один запрос) → <c>Sys_SourceCompetitions</c> / <c>Sys_SourceDocuments</c>:
///   новые строки, обновлённые подписи, пропавшие ссылки — <c>gone</c>. Берём только соревнования
///   по фильтру <c>SourceDocsFilter</c>.</item>
/// <item>Lenex: у соревнований, где файл ещё не найден, проверяем адрес <c>results.lxf</c> рядом с
///   онлайн-результатами (HEAD, без скачивания) — не больше <c>LenexChecksPerRun</c> проверок за прогон,
///   «нет» перепроверяется через <c>LenexRecheckDays</c>. Итог — <c>Sys_SourceCompetitions.LenexStatus</c>;
///   найденный файл становится документом вида <c>lenex</c> и качается общим порядком.</item>
/// <item>Скачивание: соревнования, у которых есть ждущий документ и которым пора
///   (<c>SourceDocsCompetitionGapHours</c>), от новых к старым; не больше <c>SourceDocsPerRun</c>
///   файлов за прогон, пауза <c>SourceDocsRequestGapMs</c> перед каждым файлом.</item>
/// </list>
/// Сбой одного файла — строка <c>failed</c> с причиной, прогон идёт дальше; повтор — когда
/// соревнованию снова пора. Скачанное заново не качается: смена файла у источника — это новая ссылка.
/// </summary>
public sealed class SourceDocsService : ISourceDocsService
{
    private const string PdfContentType = "application/pdf";
    private const string LenexContentType = "application/zip";
    private const string LenexLabel = "Lenex (results.lxf)";

    private readonly SwimmDbContext _db;
    private readonly ISourceArchiveClient _client;
    private readonly ISourceDocumentStore _store;
    private readonly ISettingsService _settings;
    private readonly TimeProvider _time;

    public SourceDocsService(
        SwimmDbContext db, ISourceArchiveClient client, ISourceDocumentStore store,
        ISettingsService settings, TimeProvider time)
    {
        _db = db;
        _client = client;
        _store = store;
        _settings = settings;
        _time = time;
    }

    public async Task<SourceDocsReport> RunAsync(bool dryRun, CancellationToken ct)
    {
        var source = _client.SourceKey;
        if (!dryRun && !_store.IsConfigured)
            return Skip(source, $"источник {source}: склад документов {_store.Describe} — в сеть не ходили");

        var filter = _settings.GetValue(SourceDocRules.FilterKey, SourceDocRules.DefaultFilter);
        var gapHours = Clamp(_settings.GetValue(SourceDocRules.CompetitionGapKey, SourceDocRules.DefaultCompetitionGapHours),
            SourceDocRules.MinCompetitionGapHours, SourceDocRules.MaxCompetitionGapHours);
        var perRun = Clamp(_settings.GetValue(SourceDocRules.PerRunKey, SourceDocRules.DefaultPerRun),
            SourceDocRules.MinPerRun, SourceDocRules.MaxPerRun);
        var requestGap = TimeSpan.FromMilliseconds(Clamp(
            _settings.GetValue(SourceDocRules.RequestGapKey, SourceDocRules.DefaultRequestGapMs),
            SourceDocRules.MinRequestGapMs, SourceDocRules.MaxRequestGapMs));

        var entries = await _client.ListAsync(ct);
        if (entries.Count == 0)
            throw new InvalidOperationException($"Источник {source}: в списке 0 соревнований — похоже, вёрстка страницы поменялась.");

        var matched = entries.Where(e => SourceDocRules.MatchesFilter(e.ExternalKey, filter)).ToList();
        var now = _time.GetUtcNow().UtcDateTime;
        var lines = new List<string>();

        var known = await _db.SourceCompetitions.Include(c => c.Documents)
            .Where(c => c.SourceKey == source).ToDictionaryAsync(c => c.ExternalKey, StringComparer.Ordinal, ct);

        var competitions = new List<SourceCompetition>();
        var added = 0;
        foreach (var entry in matched)
        {
            if (!known.TryGetValue(entry.ExternalKey, out var competition))
            {
                competition = new SourceCompetition { SourceKey = source, ExternalKey = entry.ExternalKey, FirstSeenAt = now };
                if (!dryRun) _db.SourceCompetitions.Add(competition);
                added++;
            }
            Apply(competition, entry, now);
            competitions.Add(competition);
        }
        if (!dryRun) await _db.SaveChangesAsync(ct);

        var (lenexChecked, lenexFound) = await CheckLenexAsync(competitions, now, requestGap, dryRun, lines, ct);

        var due = competitions
            .Where(c => c.Documents.Any(d => SourceDocRules.NeedsDownload(d.Kind, d.Status))
                        && SourceDocRules.IsCompetitionDue(c.LastPulledAt, now, gapHours))
            .OrderByDescending(c => c.DateStart ?? DateOnly.MinValue).ThenBy(c => c.ExternalKey, StringComparer.Ordinal)
            .ToList();

        int downloaded = 0, failed = 0;
        foreach (var competition in due)
        {
            if (downloaded + failed >= perRun) break;
            if (!dryRun) competition.LastPulledAt = _time.GetUtcNow().UtcDateTime;

            foreach (var doc in competition.Documents.Where(d => SourceDocRules.NeedsDownload(d.Kind, d.Status)).ToList())
            {
                if (downloaded + failed >= perRun) break;
                var path = SourceDocRules.BlobPath(competition.Country, competition.DateStart, source, competition.ExternalKey, doc.Kind);
                if (dryRun)
                {
                    lines.Add($"скачала бы: {path} ← {doc.Url}");
                    downloaded++;
                    continue;
                }

                await Task.Delay(requestGap, _time, ct);
                if (await DownloadAsync(doc, path, ct)) downloaded++;
                else failed++;
                lines.Add(doc.Status == SourceDocStatuses.Downloaded
                    ? $"скачано: {path} ({doc.Size} байт)"
                    : $"ошибка: {competition.ExternalKey} — {doc.Error}");
                await _db.SaveChangesAsync(ct);
            }
            SyncLenexStatus(competition);
        }
        if (!dryRun) await _db.SaveChangesAsync(ct);

        var waiting = competitions.Sum(c => c.Documents.Count(d => SourceDocRules.NeedsDownload(d.Kind, d.Status)))
                      - (dryRun ? downloaded : 0);
        return new SourceDocsReport(source, entries.Count, matched.Count, added, due.Count, downloaded, failed, waiting, lines,
            LenexChecked: lenexChecked, LenexFound: lenexFound);
    }

    /// <summary>
    /// Проверить наличие Lenex у соревнований, где он ещё не найден. От новых к старым; запрос к
    /// источнику — только HEAD. Сбой проверки статус не меняет и время проверки не ставит: повторим
    /// в следующий прогон. Нет онлайн-результатов — проверять нечего, сразу «нет».
    /// </summary>
    private async Task<(int Checked, int Found)> CheckLenexAsync(
        List<SourceCompetition> competitions, DateTime now, TimeSpan requestGap, bool dryRun, List<string> lines, CancellationToken ct)
    {
        int checkedCount = 0, found = 0;
        foreach (var competition in competitions
                     .OrderByDescending(c => c.DateStart ?? DateOnly.MinValue).ThenBy(c => c.ExternalKey, StringComparer.Ordinal))
        {
            SyncLenexStatus(competition);
            if (competition.LenexStatus is SourceLenexStatuses.Present or SourceLenexStatuses.Downloaded) continue;
            if (!SourceDocRules.IsLenexCheckDue(competition.LenexCheckedAt, now, SourceDocRules.LenexRecheckDays)) continue;

            var url = SourceDocRules.LenexUrlFor(OnlineResultsUrl(competition));
            if (url is null)
            {
                if (dryRun) continue;
                competition.LenexStatus = SourceLenexStatuses.Absent;
                competition.LenexCheckedAt = now;
                continue;
            }
            if (checkedCount >= SourceDocRules.LenexChecksPerRun) continue;
            checkedCount++;
            if (dryRun)
            {
                lines.Add($"проверила бы Lenex: {url}");
                continue;
            }

            await Task.Delay(requestGap, _time, ct);
            try
            {
                var exists = await _client.ExistsAsync(url, ct);
                competition.LenexCheckedAt = _time.GetUtcNow().UtcDateTime;
                if (!exists)
                {
                    competition.LenexStatus = SourceLenexStatuses.Absent;
                    continue;
                }
                competition.Documents.Add(new SourceDocument
                {
                    Url = url, Kind = SourceDocKinds.Lenex, Label = LenexLabel,
                    Status = SourceDocStatuses.Seen, FirstSeenAt = now, LastSeenAt = now,
                });
                competition.LenexStatus = SourceLenexStatuses.Present;
                found++;
                lines.Add($"Lenex есть: {competition.ExternalKey} — {url}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lines.Add($"Lenex не проверен: {competition.ExternalKey} — {ex.Message}");
            }
        }
        if (!dryRun) await _db.SaveChangesAsync(ct);
        return (checkedCount, found);
    }

    /// <summary>Живая ссылка на онлайн-результаты соревнования; null — её нет.</summary>
    private static string? OnlineResultsUrl(SourceCompetition competition) =>
        competition.Documents
            .FirstOrDefault(d => d.Kind == SourceDocKinds.OnlineResults && d.Status != SourceDocStatuses.Gone)?.Url;

    /// <summary>Привести <c>LenexStatus</c> соревнования к его документам вида <c>lenex</c>.</summary>
    private static void SyncLenexStatus(SourceCompetition competition) =>
        competition.LenexStatus = SourceDocRules.LenexStatusOf(competition.LenexStatus,
            competition.Documents.Where(d => d.Kind == SourceDocKinds.Lenex).Select(d => (d.Status, d.BlobPath)));

    /// <summary>Перенести карточку источника в строку соревнования и её документы.</summary>
    private void Apply(SourceCompetition competition, SourceArchiveEntry entry, DateTime now)
    {
        competition.Country = _client.Country;
        competition.Title = Clip(entry.Title, 300)!;
        competition.City = Clip(entry.City, 200);
        competition.DateLabel = Clip(entry.DateLabel, 100);
        competition.DateStart = entry.DateStart;
        competition.EventUrl = Clip(entry.EventUrl, 500);
        competition.LastSeenAt = now;

        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in entry.Documents)
        {
            if (link.Url.Length > 1000) continue;
            live.Add(link.Url);
            var doc = competition.Documents.FirstOrDefault(d => d.Url == link.Url);
            if (doc is null)
            {
                doc = new SourceDocument { Url = link.Url, Status = SourceDocStatuses.Seen, FirstSeenAt = now };
                competition.Documents.Add(doc);
            }
            else if (doc.Status == SourceDocStatuses.Gone)
            {
                // Ссылка вернулась: скачанное остаётся скачанным.
                doc.Status = doc.BlobPath is null ? SourceDocStatuses.Seen : SourceDocStatuses.Downloaded;
            }
            doc.Kind = link.Kind;
            doc.Label = Clip(link.Label, 200);
            doc.LastSeenAt = now;
        }

        // Lenex, найденный проверкой, в списке архива не стоит: он жив, пока жива ссылка на онлайн-результаты.
        if (SourceDocRules.LenexUrlFor(entry.Documents.FirstOrDefault(d => d.Kind == SourceDocKinds.OnlineResults)?.Url) is { } lenexUrl)
            live.Add(lenexUrl);

        foreach (var doc in competition.Documents)
            if (!live.Contains(doc.Url) && doc.Status != SourceDocStatuses.Gone)
                doc.Status = SourceDocStatuses.Gone;
    }

    /// <summary>Скачать, проверить, положить на склад, записать итог в строку. true — скачано.</summary>
    private async Task<bool> DownloadAsync(SourceDocument doc, string path, CancellationToken ct)
    {
        doc.Attempts++;
        doc.LastAttemptAt = _time.GetUtcNow().UtcDateTime;
        try
        {
            var file = await _client.DownloadAsync(doc.Url, SourceDocRules.MaxFileBytes, ct);
            var isLenex = doc.Kind == SourceDocKinds.Lenex;
            if (isLenex && !SourceDocRules.LooksLikeZip(file.Content))
                throw new InvalidOperationException("не Lenex (zip) по сигнатуре");
            if (!isLenex && !SourceDocRules.LooksLikePdf(file.Content))
                throw new InvalidOperationException("не PDF по сигнатуре");

            await _store.SaveAsync(path, file.Content, isLenex ? LenexContentType : PdfContentType, ct);

            doc.Status = SourceDocStatuses.Downloaded;
            doc.BlobPath = path;
            doc.Size = file.Content.LongLength;
            doc.ContentHash = Convert.ToHexStringLower(SHA256.HashData(file.Content));
            doc.SourceLastModifiedAt = file.LastModifiedUtc;
            doc.DownloadedAt = _time.GetUtcNow().UtcDateTime;
            doc.Error = null;
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Сбой сети, 403 склада, не PDF — строка failed, прогон идёт дальше.
            doc.Status = SourceDocStatuses.Failed;
            doc.Error = Clip(ex.Message, 1000);
            return false;
        }
    }

    private static SourceDocsReport Skip(string source, string reason) =>
        new(source, 0, 0, 0, 0, 0, 0, 0, [], reason);

    private static int Clamp(int value, int min, int max) => Math.Clamp(value, min, max);

    private static string? Clip(string? text, int max) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length > max ? text[..max] : text;
}
