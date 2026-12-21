using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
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
/// <item>Календарь источника раз в сутки (<see cref="ReadCalendarAsync"/>): будущие старты по
///   <c>SourceDocsCalendarFilter</c> → те же <c>Sys_SourceCompetitions</c>. Их документы — регламент,
///   положение, заявочный протокол — берёт шаг страниц событий по датам старта, а протокол придёт из архива.</item>
/// <item>Lenex: у соревнований, где файл ещё не найден, проверяем адрес <c>results.lxf</c> рядом с
///   онлайн-результатами (HEAD, без скачивания) — не больше <c>LenexChecksPerRun</c> проверок за прогон,
///   «нет» перепроверяется через <c>LenexRecheckDays</c>. Итог — <c>Sys_SourceCompetitions.LenexStatus</c>;
///   найденный файл становится документом вида <c>lenex</c> и качается общим порядком.</item>
/// <item>Скачивание: соревнования, у которых есть ждущий документ и которым пора
///   (<c>SourceDocsCompetitionGapHours</c>), от новых к старым; не больше <c>SourceDocsPerRun</c>
///   файлов за прогон, пауза <c>SourceDocsRequestGapMs</c> перед каждым файлом.</item>
/// <item>Внос (только при <c>SourceDocsImportEnabled</c>): скачанные итоговые протоколы, которые ещё не
///   пробовали, от новых к старым, не больше <c>SourceDocsImportPerRun</c> за прогон. Файл читается со
///   склада, переводится читалкой (<see cref="ISourceProtocolReader"/>) в JSON импорта и идёт обычной
///   дорогой <see cref="IImportService"/>. Название соревнования — из журнала источника (в PDF шапка —
///   картинка). Итог — <c>ImportStatus</c> документа. «Уже внесено» — по паре
///   <c>Competitions.SourceKey</c> + <c>SourceExternalKey</c>. Неудачный внос сам не повторяется.</item>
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
    private readonly ISourceProtocolReader _reader;
    private readonly IServiceScopeFactory _scopes;

    public SourceDocsService(
        SwimmDbContext db, ISourceArchiveClient client, ISourceDocumentStore store,
        ISettingsService settings, TimeProvider time, ISourceProtocolReader reader, IServiceScopeFactory scopes)
    {
        _reader = reader;
        _scopes = scopes;
        _db = db;
        _client = client;
        _store = store;
        _settings = settings;
        _time = time;
    }

    public async Task<SourceDocsReport> RunAsync(bool dryRun, CancellationToken ct, bool retryFailedImports = false)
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

        var lines = new List<string>();

        var known = await _db.SourceCompetitions.Include(c => c.Documents)
            .Where(c => c.SourceKey == source).ToDictionaryAsync(c => c.ExternalKey, StringComparer.Ordinal, ct);

        // Серии календаря общий фильтр архива не берёт: узнаём старт по журналу, а недавний — и без журнала
        // (задача не работала, и старт попал в архив раньше, чем мы прочитали календарь).
        var calendarFilter = _settings.GetValue(SourceDocRules.CalendarFilterKey, SourceDocRules.DefaultCalendarFilter);
        var now = _time.GetUtcNow().UtcDateTime;
        var matched = entries.Where(e => SourceDocRules.MatchesFilter(e.ExternalKey, filter)
            || SourceDocRules.IsCalendarEntryWanted(e, calendarFilter, now)
            || (known.ContainsKey(e.ExternalKey) && SourceDocRules.MatchesFilter(e.ExternalKey, calendarFilter))).ToList();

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

        var archived = entries.Select(e => e.ExternalKey).ToHashSet(StringComparer.Ordinal);
        var calendar = await ReadCalendarAsync(known, archived, calendarFilter, now, dryRun, lines, ct);

        // Lenex — только у соревнований архива: у будущего онлайн-результатов ещё нет, и «нет» отложило бы проверку на месяц.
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

        var importFilter = _settings.GetValue(SourceDocRules.ImportFilterKey, SourceDocRules.DefaultImportFilter);
        var eventDocs = await PullEventDocsAsync([.. competitions, .. calendar.Upcoming], gapHours, dryRun, lines, ct);
        var (imported, importFailed, importWaiting) = await ImportAsync(
            competitions.Where(c => SourceDocRules.MatchesFilter(c.ExternalKey, importFilter)).ToList(), dryRun, retryFailedImports, lines, ct);
        return new SourceDocsReport(source, entries.Count, matched.Count, added, due.Count, downloaded, failed, waiting, lines,
            LenexChecked: lenexChecked, LenexFound: lenexFound,
            Imported: imported, ImportFailed: importFailed, ImportWaiting: importWaiting,
            EventPages: eventDocs.Pages, EventDocsDownloaded: eventDocs.Downloaded,
            EventDocsFailed: eventDocs.Failed, EventDocsWaiting: eventDocs.Waiting,
            CalendarListed: calendar.Listed, CalendarMatched: calendar.Matched, CalendarNew: calendar.Added, CalendarError: calendar.Error);
    }

    private sealed record CalendarRead(
        IReadOnlyList<SourceCompetition> Upcoming, int Listed = 0, int Matched = 0, int Added = 0, string? Error = null);

    /// <summary>
    /// Старты, которых ещё нет в архиве. Календарь читается раз в сутки
    /// (<see cref="SourceDocRules.IsCalendarDue"/>), между чтениями — строки последнего чтения из журнала:
    /// старт, пропавший из календаря (отменён), дальше не проверяем. Не прочитался — прогон идёт дальше
    /// по прошлому списку, причина в итоге, повтор в следующий прогон. Нужен только ради документов
    /// событий: они выключены (<c>SourceDocsEventDocsPerRun</c> = 0) — не читаем.
    /// </summary>
    private async Task<CalendarRead> ReadCalendarAsync(
        Dictionary<string, SourceCompetition> known, HashSet<string> archived, string? filter, DateTime now,
        bool dryRun, List<string> lines, CancellationToken ct)
    {
        if (_settings.GetValue(SourceDocRules.EventDocsPerRunKey, SourceDocRules.DefaultEventDocsPerRun) <= 0)
            return new CalendarRead([]);

        var rows = known.Values.Where(c => !archived.Contains(c.ExternalKey)).ToList();
        DateTime? lastRead = rows.Count == 0 ? null : rows.Max(c => c.LastSeenAt);
        var previous = rows.Where(c => c.LastSeenAt == lastRead && SourceDocRules.MatchesFilter(c.ExternalKey, filter)).ToList();
        if (!SourceDocRules.IsCalendarDue(lastRead, now)) return new CalendarRead(previous);

        IReadOnlyList<SourceArchiveEntry> listed;
        try
        {
            await Task.Delay(EventDocsGap(), _time, ct);
            listed = await _client.ListCalendarAsync(ct);
            if (listed.Count == 0) throw new InvalidOperationException("0 стартов — похоже, вёрстка страницы поменялась");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new CalendarRead(previous, Error: ex.Message);
        }

        var upcoming = new List<SourceCompetition>();
        var added = 0;
        foreach (var entry in listed.Where(e => !archived.Contains(e.ExternalKey)
                                                && SourceDocRules.IsCalendarEntryWanted(e, filter, now)))
        {
            if (!known.TryGetValue(entry.ExternalKey, out var competition))
            {
                competition = new SourceCompetition { SourceKey = _client.SourceKey, ExternalKey = entry.ExternalKey, FirstSeenAt = now };
                if (!dryRun) _db.SourceCompetitions.Add(competition);
                added++;
                lines.Add($"новый старт в календаре: {entry.Title}, {entry.DateLabel}");
            }
            else if (competition.DateStart != entry.DateStart)
            {
                lines.Add($"старт перенесён: {entry.Title} — было {competition.DateLabel}, стало {entry.DateLabel}");
            }
            ApplyCard(competition, entry, now);
            upcoming.Add(competition);
        }
        if (!dryRun) await _db.SaveChangesAsync(ct);
        return new CalendarRead(upcoming, listed.Count, upcoming.Count, added);
    }

    /// <summary>Пауза перед запросом календаря, страницы события или её файла.</summary>
    private TimeSpan EventDocsGap() => TimeSpan.FromMilliseconds(Clamp(
        _settings.GetValue(SourceDocRules.EventDocsGapKey, SourceDocRules.DefaultEventDocsGapMs),
        SourceDocRules.MinEventDocsGapMs, SourceDocRules.MaxEventDocsGapMs));

    /// <summary>
    /// Документы со страниц соревнований (регламент, положение, заявочный протокол — виды задаёт
    /// <c>SourceDocsEventDocKinds</c>). Сначала старты, ближайшие к сегодняшнему дню: прочитать страницу события, если
    /// пора (<see cref="SourceDocRules.IsEventPageDue"/>), и скачать ждущие файлы в подпапку <c>docs</c>.
    /// Запросов к источнику (страницы + файлы) — не больше <c>SourceDocsEventDocsPerRun</c> за прогон,
    /// перед КАЖДЫМ — пауза <c>SourceDocsEventDocsGapMs</c> (минута, решение Влада 21.12.2026).
    /// Файл, который уже лежит на складе по своему пути, берётся оттуда без запроса к источнику.
    /// </summary>
    private async Task<(int Pages, int Downloaded, int Failed, int Waiting)> PullEventDocsAsync(
        List<SourceCompetition> competitions, int gapHours, bool dryRun, List<string> lines, CancellationToken ct)
    {
        var budget = Clamp(_settings.GetValue(SourceDocRules.EventDocsPerRunKey, SourceDocRules.DefaultEventDocsPerRun),
            SourceDocRules.MinEventDocsPerRun, SourceDocRules.MaxEventDocsPerRun);
        if (budget == 0) return (0, 0, 0, 0);
        var gap = EventDocsGap();
        var kinds = SourceDocRules.ParseEventDocKinds(
            _settings.GetValue(SourceDocRules.EventDocKindsKey, SourceDocRules.DefaultEventDocKinds));
        var source = _client.SourceKey;

        bool Waits(SourceDocument d) => SourceDocRules.NeedsEventDownload(d.Kind, d.Status, d.Attempts, kinds);
        bool PageDue(SourceCompetition c) => c.EventUrl is not null
            && SourceDocRules.IsEventPageDue(c.EventPageCheckedAt, c.DateStart, _time.GetUtcNow().UtcDateTime, gapHours);

        // Ближайший старт важнее далёкого будущего и архива: лимит запросов тратим на него первым.
        var today = SourceDocRules.SourceDay(_time.GetUtcNow().UtcDateTime).DayNumber;
        int requests = 0, pages = 0, downloaded = 0, failed = 0;
        foreach (var competition in competitions
                     .OrderBy(c => Math.Abs((c.DateStart ?? DateOnly.MinValue).DayNumber - today)).ThenBy(c => c.ExternalKey, StringComparer.Ordinal))
        {
            if (PageDue(competition) && requests < budget)
            {
                requests++;
                if (dryRun)
                {
                    pages++;
                    lines.Add($"прочитала бы страницу события: {competition.EventUrl}");
                }
                else
                {
                    await Task.Delay(gap, _time, ct);
                    try
                    {
                        var found = await _client.ListEventDocumentsAsync(competition.EventUrl!, ct);
                        var now = _time.GetUtcNow().UtcDateTime;
                        var firstRead = competition.EventPageCheckedAt is null;
                        var (appeared, removed) = ApplyEventDocuments(competition, found, now);
                        if (!firstRead && appeared + removed > 0)
                            lines.Add($"документы изменились: {competition.ExternalKey} — новых {appeared}, убрано {removed}");
                        competition.EventPageCheckedAt = now;
                        pages++;
                        lines.Add($"страница события: {competition.ExternalKey} — документов {found.Count}, " +
                                  $"к скачиванию {competition.Documents.Count(Waits)}");
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        // Страница не прочиталась — время не ставим, повторим в следующий прогон.
                        lines.Add($"страница события не прочитана: {competition.ExternalKey} — {ex.Message}");
                    }
                    await _db.SaveChangesAsync(ct);
                }
            }

            foreach (var doc in competition.Documents.Where(Waits).ToList())
            {
                var taken = competition.Documents.Where(d => d != doc && d.BlobPath is not null).Select(d => d.BlobPath!).ToList();
                var path = SourceDocRules.EventDocBlobPath(
                    competition.Country, competition.DateStart, source, competition.ExternalKey, doc.Kind, doc.Label, taken);
                if (dryRun)
                {
                    if (requests >= budget) break;
                    requests++;
                    downloaded++;
                    lines.Add($"скачала бы: {path} ← {doc.Url}");
                    continue;
                }

                // Уже на складе (положили руками или прошлый прогон упал после записи) — источник не трогаем.
                if (await AdoptFromStoreAsync(doc, path, ct))
                {
                    downloaded++;
                    lines.Add($"уже на складе: {path} ({doc.Size} байт)");
                    await _db.SaveChangesAsync(ct);
                    continue;
                }

                if (requests >= budget) break;
                requests++;
                await Task.Delay(gap, _time, ct);
                if (await DownloadAsync(doc, path, ct)) downloaded++;
                else failed++;
                lines.Add(doc.Status == SourceDocStatuses.Downloaded
                    ? $"скачано: {path} ({doc.Size} байт)"
                    : $"ошибка: {competition.ExternalKey} — {doc.Label}: {doc.Error}");
                await _db.SaveChangesAsync(ct);
            }
        }

        var waiting = competitions.Count(PageDue) + competitions.Sum(c => c.Documents.Count(Waits))
                      - (dryRun ? requests : 0);
        return (pages, downloaded, failed, Math.Max(0, waiting));
    }

    /// <summary>
    /// Перенести документы страницы события в журнал: новые — строками <c>seen</c>, пропавшие со
    /// страницы — <c>gone</c> (скачанное остаётся на складе). Ссылку, которая уже есть у соревнования
    /// из архива (итоговый протокол), не трогаем. Ответ — сколько ссылок появилось и сколько пропало:
    /// новая редакция регламента — это одна новая и одна пропавшая.
    /// </summary>
    private static (int Appeared, int Removed) ApplyEventDocuments(
        SourceCompetition competition, IReadOnlyList<SourceArchiveDocument> found, DateTime now)
    {
        int appeared = 0, removed = 0;
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var link in found)
        {
            if (link.Url.Length > 1000) continue;
            var doc = competition.Documents.FirstOrDefault(d => d.Url == link.Url);
            if (doc is not null && !SourceDocKinds.IsEventPageKind(doc.Kind)) continue;
            live.Add(link.Url);
            if (doc is null)
            {
                doc = new SourceDocument { Url = link.Url, Status = SourceDocStatuses.Seen, FirstSeenAt = now };
                competition.Documents.Add(doc);
                appeared++;
            }
            else if (doc.Status == SourceDocStatuses.Gone)
            {
                doc.Status = doc.BlobPath is null ? SourceDocStatuses.Seen : SourceDocStatuses.Downloaded;
            }
            doc.Kind = link.Kind;
            doc.Label = Clip(link.Label, 200);
            doc.LastSeenAt = now;
        }
        foreach (var doc in competition.Documents)
            if (SourceDocKinds.IsEventPageKind(doc.Kind) && !live.Contains(doc.Url) && doc.Status != SourceDocStatuses.Gone)
            {
                doc.Status = SourceDocStatuses.Gone;
                removed++;
            }
        return (appeared, removed);
    }

    /// <summary>
    /// Файл уже лежит на складе по своему пути — записать его в строку документа без запроса к
    /// источнику. false — файла нет, он не PDF или склад не ответил (тогда качаем обычным порядком).
    /// </summary>
    private async Task<bool> AdoptFromStoreAsync(SourceDocument doc, string path, CancellationToken ct)
    {
        try
        {
            if (!await _store.ExistsAsync(path, ct)) return false;
            var content = await _store.ReadAsync(path, ct);
            if (!SourceDocRules.LooksLikePdf(content)) return false;
            doc.Status = SourceDocStatuses.Downloaded;
            doc.BlobPath = path;
            doc.Size = content.LongLength;
            doc.ContentHash = Convert.ToHexStringLower(SHA256.HashData(content));
            doc.DownloadedAt = _time.GetUtcNow().UtcDateTime;
            doc.Error = null;
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Внос скачанных итоговых протоколов в базу. Выключен (<c>SourceDocsImportEnabled</c>) — ничего
    /// не делает и нули в итоге. Пробный прогон файл читает и разбирает, но в базу не пишет.
    /// </summary>
    private async Task<(int Imported, int Failed, int Waiting)> ImportAsync(
        List<SourceCompetition> competitions, bool dryRun, bool retryFailed, List<string> lines, CancellationToken ct)
    {
        if (!_settings.GetValue(SourceDocRules.ImportEnabledKey, false) || !_store.IsConfigured) return (0, 0, 0);
        var perRun = Clamp(_settings.GetValue(SourceDocRules.ImportPerRunKey, SourceDocRules.DefaultImportPerRun),
            SourceDocRules.MinImportPerRun, SourceDocRules.MaxImportPerRun);

        if (retryFailed && !dryRun)
        {
            foreach (var doc in competitions.SelectMany(c => c.Documents)
                         .Where(d => d.ImportStatus == SourceImportStatuses.Failed))
            {
                doc.ImportStatus = null;
                doc.ImportError = null;
            }
            await _db.SaveChangesAsync(ct);
        }

        bool Waits(SourceDocument d) => SourceDocRules.NeedsImport(d.Kind, d.Status, d.BlobPath, d.ImportStatus)
            || (retryFailed && dryRun && d.ImportStatus == SourceImportStatuses.Failed && d.BlobPath is not null);

        int imported = 0, failed = 0;
        foreach (var competition in competitions
                     .OrderByDescending(c => c.DateStart ?? DateOnly.MinValue).ThenBy(c => c.ExternalKey, StringComparer.Ordinal))
        {
            foreach (var doc in competition.Documents.Where(Waits).ToList())
            {
                if (imported + failed >= perRun) break;
                var outcome = await ImportOneAsync(competition, doc, dryRun, ct);
                if (outcome.Skipped) continue; // файл не прочитался — попробуем в следующий прогон
                if (outcome.Ok) imported++;
                else failed++;
                lines.Add(outcome.Line);
                if (!dryRun) await _db.SaveChangesAsync(ct);
            }
            if (imported + failed >= perRun) break;
        }

        var waiting = competitions.Sum(c => c.Documents.Count(Waits)) - (dryRun ? imported + failed : 0);
        return (imported, failed, Math.Max(0, waiting));
    }

    private sealed record ImportOutcome(bool Ok, string Line, bool Skipped = false);

    /// <summary>Один протокол: прочитать со склада, перевести, внести, записать итог в строку документа.</summary>
    private async Task<ImportOutcome> ImportOneAsync(
        SourceCompetition competition, SourceDocument doc, bool dryRun, CancellationToken ct)
    {
        var key = competition.ExternalKey;
        var now = _time.GetUtcNow().UtcDateTime;

        // Уже в базе (внесли руками или прошлый прогон упал после импорта) — второй раз не вносим.
        var existing = await _db.Competitions.AsNoTracking()
            .CountAsync(c => c.SourceKey == competition.SourceKey && c.SourceExternalKey == key, ct);
        if (existing > 0)
        {
            if (!dryRun) Mark(doc, SourceImportStatuses.Imported, now, null, "соревнование уже было в базе");
            return new ImportOutcome(true, $"уже в базе: {key} (дней {existing})");
        }

        byte[] content;
        try
        {
            content = await _store.ReadAsync(doc.BlobPath!, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Склад недоступен — это не про протокол: строку не трогаем, повторим в следующий прогон.
            return new ImportOutcome(false, $"не прочитан со склада: {key} — {ex.Message}", Skipped: true);
        }

        SourceProtocolRead read;
        try
        {
            read = _reader.Read(content, new SourceProtocolRequest(
                competition.Title, competition.Country, competition.DateStart, competition.SourceKey, key));
        }
        catch (Exception ex)
        {
            read = new SourceProtocolRead($"читалка упала: {ex.Message}", null, 0, 0, []);
        }
        if (read.Refusal is { } refusal)
        {
            if (!dryRun) Mark(doc, SourceImportStatuses.Failed, now, null, refusal);
            return new ImportOutcome(false, $"не внесён: {key} — {refusal}");
        }
        if (dryRun) return new ImportOutcome(true, $"внесла бы: {key} — строк {read.Rows}, дней {read.Days}");

        ImportResult result;
        try
        {
            // Свой scope: импорт пишет тысячи строк и распоряжается своим контекстом, журнал документов — нашим.
            await using var scope = _scopes.CreateAsyncScope();
            var importer = scope.ServiceProvider.GetRequiredService<IImportService>();
            // Несколько дней — одно многодневное событие с названием соревнования.
            var options = read.Days > 1 ? new ImportEventOptions(EventId: null, NewEventName: competition.Title) : null;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(read.Json!));
            result = await importer.ImportAsync(stream, Path.GetFileName(doc.BlobPath), eventOptions: options);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Mark(doc, SourceImportStatuses.Failed, now, null, $"импорт упал: {ex.Message}");
            return new ImportOutcome(false, $"не внесён: {key} — импорт упал: {ex.Message}");
        }

        // Inserted — подмножество Created (upsert-счётчик), складывать нельзя: строки удвоятся.
        var written = result.Created;
        if (result.Errors > 0 || written == 0)
        {
            var why = $"импорт: строк {result.TotalRows}, записано {written}, ошибок {result.Errors}. " +
                      (result.ErrorMessages.FirstOrDefault() ?? result.Message);
            Mark(doc, SourceImportStatuses.Failed, now, written == 0 ? null : written, why);
            return new ImportOutcome(false, $"не внесён: {key} — {why}");
        }

        var note = result.ReconciliationMismatches > 0
            ? $"сверка импорта с файлом: расхождений {result.ReconciliationMismatches}" : null;
        Mark(doc, SourceImportStatuses.Imported, now, written, note);
        return new ImportOutcome(true, $"внесён: {key} — строк {written}, дней {read.Days}" + (note is null ? "" : $" ({note})"));
    }

    private static void Mark(SourceDocument doc, string status, DateTime at, int? rows, string? note)
    {
        doc.ImportStatus = status;
        doc.ImportAttemptAt = at;
        doc.ImportedRows = rows;
        doc.ImportError = Clip(note, 1000);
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

    /// <summary>Поля самого соревнования из карточки архива или календаря (без документов).</summary>
    private void ApplyCard(SourceCompetition competition, SourceArchiveEntry entry, DateTime now)
    {
        competition.Country = _client.Country;
        competition.Title = Clip(entry.Title, 300)!;
        competition.City = Clip(entry.City, 200);
        competition.DateLabel = Clip(entry.DateLabel, 100);
        competition.DateStart = entry.DateStart;
        competition.EventUrl = Clip(entry.EventUrl, 500);
        competition.LastSeenAt = now;
    }

    /// <summary>Перенести карточку архива в строку соревнования и её документы.</summary>
    private void Apply(SourceCompetition competition, SourceArchiveEntry entry, DateTime now)
    {
        ApplyCard(competition, entry, now);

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
            // Документы со страницы события в архиве не стоят — их судьбу решает ApplyEventDocuments.
            if (!live.Contains(doc.Url) && !SourceDocKinds.IsEventPageKind(doc.Kind) && doc.Status != SourceDocStatuses.Gone)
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
