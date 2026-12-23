using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// API «что качать» (docs/plans/azure-inbox-plan.md §7-бис, И3-бис). Всё через
/// <see cref="SwimmDbContext"/>: ключи и «Входящие» — Sys_-таблицы, swimm_ro их не видит.
///
/// Первая версия — на данных, что уже есть в базе: «Входящие» (даты, loglig-id, отмена),
/// заявки и журнал заборов старт-листа, сохранённый разбор регламента, затянутые дни с результатами. Журнал папки
/// (<c>Sys_InboxFiles</c>, И1) появится позже — тогда сюда добавится «что пришло в папку».
/// </summary>
public sealed class InboxService : IInboxService
{
    private readonly SwimmDbContext _db;

    private readonly IInboxBlobStore? _store;
    private readonly ILogger<InboxService>? _log;

    private readonly ISettingsService? _settings;
    private readonly IInboxCardService? _cards;
    private readonly IInboxPagesService? _pages;
    private readonly IInboxImportSignal? _importSignal;

    public InboxService(SwimmDbContext db, IInboxBlobStore? store = null, ILogger<InboxService>? log = null,
        ISettingsService? settings = null, IInboxCardService? cards = null, IInboxPagesService? pages = null,
        IInboxImportSignal? importSignal = null)
    {
        _importSignal = importSignal;
        _pages = pages;
        _settings = settings;
        _cards = cards;
        _db = db;
        _store = store;
        _log = log;
    }

    public async Task<int?> AuthenticateAsync(string? rawKey, DateTime nowUtc, CancellationToken ct = default)
    {
        var normalized = InboxKeyRules.Normalize(rawKey);
        if (normalized is null) return null;
        var hash = InboxKeyRules.Hash(normalized);

        // Действующих ключей единицы — сверяем каждый за константное время, а не ищем по
        // индексу: так время ответа не зависит от того, насколько ключ «похож».
        var active = await _db.InboxKeys.AsNoTracking()
            .Where(k => k.RevokedAt == null && k.ExpiresAt > nowUtc)
            .Select(k => new { k.Id, k.KeyHash })
            .ToListAsync(ct);

        int? matched = null;
        foreach (var k in active)
            if (InboxKeyRules.HashEquals(hash, k.KeyHash)) matched = k.Id;
        if (matched is null) return null;

        var key = await _db.InboxKeys.FirstAsync(k => k.Id == matched.Value, ct);
        key.LastUsedAt = nowUtc;
        await _db.SaveChangesAsync(ct);
        return matched;
    }

    public async Task<InboxStatusDto> GetStatusAsync(DateOnly today, DateTime nowUtc, CancellationToken ct = default)
    {
        var (from, to) = InboxStatusRules.Window(today);
        // Даты «Входящих» — timestamptz с UTC-полночью (см. CompetitionCalendarRepository).
        var fromUtc = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        var toUtc = DateTime.SpecifyKind(to.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

        var blobs = await ListFolderAsync(ct);
        var links = await ReadLinksAsync(blobs, fromUtc, toUtc, today, ct);

        var discovered = await _db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => d.Discipline == Disciplines.Swimming
                        && d.Status != DiscoveredCompetitionStatus.Ignored
                        && d.DateEnd >= fromUtc && d.DateStart <= toUtc)
            .Select(d => new
            {
                d.OrgCompId, d.Name, d.Venue, d.DateStart, d.DateEnd, d.LogligId, d.Status,
                Missing = d.MissingSince != null, Empty = d.EmptySourceAt != null,
                d.LogligRegistered, d.LogligParticipants,
            })
            .ToListAsync(ct);
        var cards = _cards is null ? [] : await _cards.GetCardsAsync(blobs, today, nowUtc, ct);
        var pages = await PageTasksAsync(blobs, today, nowUtc, ct);
        var firstTasks = _settings?.GetValue(InboxTaskRules.FirstTasksKey, "");
        if (discovered.Count == 0) return InboxStatusRules.BuildAll([], today, nowUtc, cards, pages, firstTasks);

        var ids = discovered.Select(d => d.OrgCompId).ToList();

        var entries = await _db.CompetitionEntries.AsNoTracking()
            .Where(e => ids.Contains(e.OrgCompId))
            .GroupBy(e => e.OrgCompId)
            .Select(g => new { OrgCompId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.OrgCompId, x => x.Count, ct);

        var championships = (await _db.CompetitionMeetInfos.AsNoTracking()
                .Where(m => ids.Contains(m.OrgCompId) && (m.IsChampionshipOverride ?? m.IsChampionship))
                .Select(m => m.OrgCompId)
                .ToListAsync(ct)).ToHashSet();

        // Чемпионат, предварительные есть, финалов ещё нет — лист понадобится снова к вечеру.
        var finalsPending = (await _db.CompetitionEntries.AsNoTracking()
                .Where(e => ids.Contains(e.OrgCompId) && e.Round != null && e.Round != ResultRounds.TimedFinal)
                .Select(e => new { e.OrgCompId, e.CompDate, e.Round })
                .Distinct()
                .ToListAsync(ct))
            .GroupBy(e => e.OrgCompId)
            .ToDictionary(g => g.Key, g => StartListEveningRules.PendingDays(
                championships.Contains(g.Key), g.Select(e => (e.CompDate, e.Round))));

        var pulls = (await _db.StartListPulls.AsNoTracking()
                .Where(p => ids.Contains(p.OrgCompId))
                .Select(p => new { p.OrgCompId, p.PulledAt, p.Status })
                .ToListAsync(ct))
            .GroupBy(p => p.OrgCompId)
            .ToDictionary(g => g.Key, g => g.MaxBy(p => p.PulledAt)!);

        // Затянутые дни: штамп compID у дня или у многодневного события; результаты есть хоть у одного.
        var days = await _db.Competitions.AsNoTracking()
            .Where(c => (c.OrgCompId != null && ids.Contains(c.OrgCompId.Value))
                        || (c.Event != null && c.Event.OrgCompId != null && ids.Contains(c.Event.OrgCompId.Value)))
            .Select(c => new
            {
                c.Id,
                c.EventId,
                c.OrgCompId,
                EventOrgCompId = c.Event != null ? c.Event.OrgCompId : null,
                HasResults = _db.Results.Any(r => r.CompetitionId == c.Id),
                Partial = c.PartialResultsEn != null && c.PartialResultsAcceptedAt == null,
            })
            .ToListAsync(ct);

        var pulled = new HashSet<int>();
        var partial = new HashSet<int>();
        // Наш первый день с результатами — ссылка «на swimhub» (колонка «Ссылки»).
        var siteDay = new Dictionary<int, int>();
        foreach (var d in days.Where(d => d.HasResults).OrderBy(d => d.Id))
        {
            foreach (var id in new[] { d.OrgCompId, d.EventOrgCompId })
            {
                if (id is not int x) continue;
                pulled.Add(x);
                if (d.Partial) partial.Add(x);
                siteDay.TryAdd(x, d.Id);
            }
        }

        var eventDays = await PulledDaysAsync(
            days.Select(d => (d.Id, d.EventId, d.OrgCompId, d.EventOrgCompId)).ToList(), ct);

        // Сохранённый разбор регламента (Р139): без него results-auto строку не затягивает.
        var regulations = await _db.CompetitionMeetInfos.AsNoTracking()
            .Where(m => ids.Contains(m.OrgCompId) && m.RegulationAnalysisJson != null)
            .Select(m => new { m.OrgCompId, m.RegulationSource, m.RegulationCheckedAt })
            .ToDictionaryAsync(m => m.OrgCompId, ct);

        // Ссылка на регламент loglig, если забор её находил (разбора при этом может и не быть).
        var regulationUrls = await _db.CompetitionMeetInfos.AsNoTracking()
            .Where(m => ids.Contains(m.OrgCompId) && m.RegulationUrl != null)
            .Select(m => new { m.OrgCompId, m.RegulationUrl })
            .ToDictionaryAsync(m => m.OrgCompId, m => m.RegulationUrl, ct);

        // Журнал отчётов друга: попытки по заданиям и последний «таканон найден». Старше окна не нужны.
        var journalFrom = fromUtc.AddDays(-1);
        var journal = (await _db.InboxAttempts.AsNoTracking()
                .Where(a => a.AttemptedAt >= journalFrom && a.TaskId.StartsWith("comp"))
                .Select(a => new { a.TaskId, a.AttemptedAt, a.Result, a.Url })
                .ToListAsync(ct))
            .ToLookup(a => a.TaskId);
        InboxAttempts? Journal(int compId, string key) =>
            InboxTaskRules.Attempts(journal[InboxTaskRules.FileId(compId, key)].Select(a => a.AttemptedAt));

        var folders = FolderFiles(blobs);
        var samples = blobs?.Where(b => b.Size > 0).Select(b => InboxSampleRules.Of(b.Path)).OfType<InboxSampleRules.Sample>()
            .ToLookup(s => s.OrgCompId, s => s.Key);
        var sheets = await StartListFilesAsync(blobs, ct);
        // Страховка к отчёту друга: лист лежит, а эта версия ещё не занесена — будим занесение (И2).
        if (sheets.Any(s => s.Value.Pending && discovered.Any(d => d.OrgCompId == s.Key
                && DateOnly.FromDateTime(d.DateEnd) >= today && d.Status != DiscoveredCompetitionStatus.Imported)))
            _importSignal?.Notify();
        var sweep = _settings is null ? Swimm.Application.Mapping.StartListSweepOptions.Default
            : Swimm.Application.Mapping.StartListSweepOptions.From(_settings);
        var window = sweep.L1WindowDays;

        var facts = discovered.Select(d =>
        {
            pulls.TryGetValue(d.OrgCompId, out var pull);
            regulations.TryGetValue(d.OrgCompId, out var regulation);
            var start = DateOnly.FromDateTime(d.DateStart);
            var end = DateOnly.FromDateTime(d.DateEnd);
            var inBase = eventDays.GetValueOrDefault(d.OrgCompId) ?? PulledDays.None;
            return new InboxStatusFacts
            {
                OrgCompId = d.OrgCompId,
                Name = d.Name,
                Venue = d.Venue,
                Start = start,
                End = end,
                LogligId = d.LogligId,
                Cancelled = d.Missing,
                Entries = entries.GetValueOrDefault(d.OrgCompId),
                LastPullAt = pull?.PulledAt,
                LastPullStatus = pull?.Status,
                LogligRegistered = d.LogligRegistered,
                LogligParticipants = d.LogligParticipants,
                // «Импортировано» во «Входящих» — тоже затянут (день мог уйти под другим штампом).
                ProtocolPulled = pulled.Contains(d.OrgCompId) || d.Status == DiscoveredCompetitionStatus.Imported,
                // Занесены не все дни многодневки — тоже неполный: иначе после первого дня она ушла бы из списка.
                ProtocolPartial = partial.Contains(d.OrgCompId)
                    || (d.Status != DiscoveredCompetitionStatus.Imported
                        && InboxDailyRules.DaysMissing(start, end, inBase.Days, inBase.Accepted)),
                FinalsPendingDays = finalsPending.GetValueOrDefault(d.OrgCompId) ?? new HashSet<DateOnly>(),
                PulledDays = inBase.Days,
                SplitsDays = inBase.Splits,
                ResultsFileAt = FileAt(blobs, d.OrgCompId, InboxDownloadRules.Results),
                SplitsFileAt = FileAt(blobs, d.OrgCompId, InboxDownloadRules.ResultsSplits),
                SplitsAttempts = Journal(d.OrgCompId, InboxDownloadRules.ResultsSplits),
                EmptySource = d.Empty,
                RegulationSaved = regulation is not null,
                RegulationSource = regulation?.RegulationSource,
                RegulationCheckedAt = regulation?.RegulationCheckedAt,
                RegulationUrl = regulationUrls.GetValueOrDefault(d.OrgCompId),
                SiteCompetitionId = siteDay.TryGetValue(d.OrgCompId, out var siteId) ? siteId : null,
                DownloadWindowDays = window,
                Sweep = sweep,
                // Журнал отчётов главнее; счётчики из links.json — прежний способ, пока друг не перешёл на отчёты.
                StartListAttempts = Journal(d.OrgCompId, InboxDownloadRules.StartListAll)
                    ?? (links.TryGetValue(d.OrgCompId, out var linksJson)
                        ? InboxLinksFileRules.Attempts(linksJson, InboxDownloadRules.StartListAll) : null),
                RegulationAttempts = Journal(d.OrgCompId, InboxDownloadRules.Regulation),
                ResultsAttempts = Journal(d.OrgCompId, InboxDownloadRules.Results),
                LogligIdAttempts = Journal(d.OrgCompId, InboxTaskRules.LogligIdKey),
                RegulationFoundAt = journal[InboxTaskRules.FileId(d.OrgCompId, InboxDownloadRules.Regulation)]
                    .Where(a => a.Result == InboxTaskRules.Results.Found)
                    .Select(a => (DateTime?)a.AttemptedAt).Max(),
                ReportedRegulationUrl = journal[InboxTaskRules.FileId(d.OrgCompId, InboxDownloadRules.Regulation)]
                    .Where(a => a.Result == InboxTaskRules.Results.Found && a.Url != null)
                    .OrderByDescending(a => a.AttemptedAt).FirstOrDefault()?.Url,
                FolderFiles = folders is null ? null
                    : folders.TryGetValue(d.OrgCompId, out var inFolder) ? inFolder : EmptyFolder,
                SamplesInFolder = samples?[d.OrgCompId].ToHashSet(),
                SampleAttempts = InboxSampleRules.All.Where(s => s.OrgCompId == d.OrgCompId)
                    .ToDictionary(s => s.Key, s => Journal(d.OrgCompId, s.Key)),
                StartListRejected = sheets.TryGetValue(d.OrgCompId, out var sheet) ? sheet.Rejected : null,
            };
        });

        return InboxStatusRules.BuildAll(facts, today, nowUtc, cards, pages, firstTasks);
    }

    /// <summary>Задания «страницы loglig»; их сбой статус не роняет — остальное важнее.</summary>
    private async Task<IReadOnlyList<InboxTaskDto>> PageTasksAsync(
        IReadOnlyList<InboxBlob>? blobs, DateOnly today, DateTime nowUtc, CancellationToken ct)
    {
        if (_pages is null) return [];
        try
        {
            return await _pages.GetTasksAsync(blobs, today, nowUtc, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _db.ChangeTracker.Clear();
            _log?.LogWarning(ex, "«Что качать»: задания страниц loglig не посчитаны");
            return [];
        }
    }

    public async Task<InboxReportResultDto> ReportAsync(
        int keyId, InboxReportRequest report, DateOnly today, DateTime nowUtc, CancellationToken ct = default)
    {
        if (InboxTaskRules.Parse(report.Id) is not { } id)
            return new InboxReportResultDto(false, "unknown id");
        var result = report.Result?.Trim().ToLowerInvariant();
        if (result is null || !InboxTaskRules.Results.All.Contains(result))
            return new InboxReportResultDto(false, "result must be found or not_found", id.Id);

        string? url = null;
        if (!string.IsNullOrWhiteSpace(report.Url))
        {
            // Ссылка потом показывается на странице и отдаётся в задании — берём только обычный веб-адрес.
            if (report.Url.Length > 1000 || !Uri.TryCreate(report.Url.Trim(), UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                return new InboxReportResultDto(false, "url must be http(s)", id.Id);
            url = uri.AbsoluteUri;
        }
        if (report.LogligId is int reported && reported is <= 0 or >= 10_000_000)
            return new InboxReportResultDto(false, "logligId out of range", id.Id);

        if (id.OrgCompId is int compId)
        {
            var row = await _db.DiscoveredCompetitions
                .FirstOrDefaultAsync(d => d.OrgCompId == compId && d.Discipline == Disciplines.Swimming, ct);
            if (row is null) return new InboxReportResultDto(false, "unknown id");
            if (id.Key == InboxTaskRules.LogligIdKey && result == InboxTaskRules.Results.Found && report.LogligId is null)
                return new InboxReportResultDto(false, "logligId is required", id.Id);
            if (report.LogligId is int logligId)
                ApplyLogligId(row, logligId, today, "отчёта друга");
        }

        // Карточка пловца: клуб прислан прямо в отчёте — сверяем сразу, файл в папке не нужен.
        string? verdict = null;
        if (id.CardLogligId is int cardId && result == InboxTaskRules.Results.Found
            && !string.IsNullOrWhiteSpace(report.Club) && _cards is not null)
        {
            if (report.Club.Length > 200) return new InboxReportResultDto(false, "club is too long", id.Id);
            verdict = await _cards.ApplyReportAsync(cardId, report.Club, report.Gender, ct);
            if (verdict is null) return new InboxReportResultDto(false, "card is not expected", id.Id);
        }

        _db.InboxAttempts.Add(new InboxAttempt
        {
            TaskId = id.Id,
            Result = result,
            Url = url,
            LogligId = report.LogligId,
            AttemptedAt = nowUtc,
            InboxKeyId = keyId,
        });
        await _db.SaveChangesAsync(ct);
        // Стартовый лист положен — заносит фоновая служба (И2); отчёт её не ждёт.
        if (id.Key == InboxDownloadRules.StartListAll && result == InboxTaskRules.Results.Found)
            _importSignal?.Notify();
        return new InboxReportResultDto(true, null, id.Id, verdict);
    }

    /// <summary>
    /// loglig-id, который сообщил друг (отчёт или <c>links.json</c>): в базе его нет — записываем; есть другой —
    /// обновляем только у предстоящего и ещё не затянутого соревнования (на прошедшем id уже отработал).
    /// true — строка изменена, сохранить — дело вызывающего.
    /// </summary>
    private bool ApplyLogligId(DiscoveredCompetition row, int logligId, DateOnly today, string source)
    {
        if (logligId == row.LogligId) return false;
        if (row.LogligId is int old)
        {
            var upcoming = DateOnly.FromDateTime(row.DateEnd) >= today
                           && row.Status != DiscoveredCompetitionStatus.Imported;
            if (!upcoming) return false;
            _log?.LogWarning("«Что качать»: loglig-id compID {OrgCompId} сменился {Old} → {LogligId} по данным {Source}",
                row.OrgCompId, old, logligId, source);
        }
        else
        {
            _log?.LogInformation("«Что качать»: loglig-id {LogligId} для compID {OrgCompId} взят из {Source}",
                logligId, row.OrgCompId, source);
        }
        row.LogligId = logligId;
        if (row.LastError == DiscoveryErrors.NoLogligIframe) row.LastError = null;
        return true;
    }

    private static readonly HashSet<string> EmptyFolder = [];

    /// <summary>Дни соревнования в базе: с результатами, с промежуточными, принято ли «других дней не будет».</summary>
    private sealed record PulledDays(HashSet<DateOnly> Days, HashSet<DateOnly> Splits, bool Accepted)
    {
        public static readonly PulledDays None = new([], [], false);
    }

    /// <summary>
    /// compID → его дни в базе. Штамп compID стоит только у первого дня (или у события), поэтому берём и соседние
    /// дни того же события; дни с ДРУГИМ compID не считаем — у окружных протоколов одного события они чужие.
    /// </summary>
    private async Task<Dictionary<int, PulledDays>> PulledDaysAsync(
        IReadOnlyList<(int Id, int? EventId, int? OrgCompId, int? EventOrgCompId)> stamped, CancellationToken ct)
    {
        var result = new Dictionary<int, PulledDays>();
        if (stamped.Count == 0) return result;
        var ids = stamped.Select(s => s.Id).ToList();
        var eventIds = stamped.Where(s => s.EventId != null).Select(s => s.EventId!.Value).Distinct().ToList();
        var rows = await _db.Competitions.AsNoTracking()
            .Where(c => ids.Contains(c.Id) || (c.EventId != null && eventIds.Contains(c.EventId.Value)))
            .Select(c => new
            {
                c.Id, c.EventId, c.OrgCompId, c.Date, c.HasSplits,
                HasResults = _db.Results.Any(r => r.CompetitionId == c.Id),
                Accepted = c.PartialResultsEn == null && c.PartialResultsAcceptedAt != null,
            })
            .ToListAsync(ct);
        foreach (var s in stamped)
        {
            foreach (var compId in new[] { s.OrgCompId, s.EventOrgCompId }.OfType<int>().Distinct())
            {
                if (!result.TryGetValue(compId, out var days)) days = new PulledDays([], [], false);
                foreach (var r in rows.Where(r => (r.Id == s.Id || (s.EventId != null && r.EventId == s.EventId))
                                                  && (r.OrgCompId is null || r.OrgCompId == compId)))
                {
                    if (r.Accepted) days = days with { Accepted = true };
                    if (!r.HasResults || !DateOnly.TryParseExact(r.Date, "dd/MM/yyyy",
                            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)) continue;
                    days.Days.Add(date);
                    if (r.HasSplits) days.Splits.Add(date);
                }
                result[compId] = days;
            }
        }
        return result;
    }

    /// <summary>Когда файл <paramref name="key"/> положен в папку соревнования (свежайший, если папок две); null — его нет.</summary>
    private static DateTime? FileAt(IReadOnlyList<InboxBlob>? blobs, int compId, string key) =>
        blobs?.Where(b => b.Size > 0 && InboxPathRules.Parse(b.Path) is { } p
                          && p.OrgCompId == compId && InboxDownloadRules.KeyOf(p.FileName) == key)
            .Select(b => (DateTime?)b.LastModifiedUtc).Max();

    /// <summary>
    /// Что лежит в папках соревнований прямо сейчас: compID из имени папки → ключи файлов. Читаем само
    /// хранилище, а не журнал <c>Sys_InboxFiles</c>: журнал отстаёт на шаг обхода, а другу статус нужен
    /// сразу после загрузки. null — хранилище не настроено или не ответило (статусы тогда по базе).
    /// </summary>
    private static Dictionary<int, HashSet<string>>? FolderFiles(IReadOnlyList<InboxBlob>? blobs)
    {
        if (blobs is null) return null;
        var result = new Dictionary<int, HashSet<string>>();
        foreach (var blob in blobs)
        {
            if (blob.Size <= 0) continue;
            if (InboxPathRules.Parse(blob.Path) is not { OrgCompId: int compId } info) continue;
            if (InboxDownloadRules.KeyOf(info.FileName) is not { } key) continue;
            if (!result.TryGetValue(compId, out var set)) result[compId] = set = [];
            set.Add(key);
        }
        return result;
    }

    /// <summary>
    /// Стартовые листы папок и что о них знает журнал занесения (И2): compID → версия ещё не разбиралась
    /// (<c>Pending</c>) или не подошла (<c>Rejected</c> — причина). Сбой журнала статус не роняет.
    /// </summary>
    private async Task<Dictionary<int, (bool Pending, string? Rejected)>> StartListFilesAsync(
        IReadOnlyList<InboxBlob>? blobs, CancellationToken ct)
    {
        var result = new Dictionary<int, (bool Pending, string? Rejected)>();
        if (blobs is null) return result;
        var files = blobs.Where(b => b.Size > 0)
            .Select(b => (Blob: b, CompId: InboxStartListImportRules.CompIdOf(b)))
            .Where(x => x.CompId is not null).ToList();
        if (files.Count == 0) return result;
        try
        {
            var paths = files.Select(f => f.Blob.Path).ToList();
            var rows = await _db.InboxFiles.AsNoTracking()
                .Where(r => paths.Contains(r.Path) && r.Kind == InboxStartListImportRules.Kind)
                .Select(r => new { r.Path, r.ETag, r.Status, r.Note })
                .ToListAsync(ct);
            foreach (var (blob, compId) in files)
            {
                var row = rows.FirstOrDefault(r => r.Path == blob.Path && r.ETag == blob.ETag);
                result[compId!.Value] = row is null ? (true, null)
                    : row.Status == InboxFileStatuses.Failed ? (false, row.Note ?? "файл не принят") : (false, null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning(ex, "«Что качать»: журнал занесения стартовых листов прочитать не удалось");
        }
        return result;
    }

    /// <summary>Список файлов папки; null — хранилище не настроено или не ответило.</summary>
    private async Task<IReadOnlyList<InboxBlob>?> ListFolderAsync(CancellationToken ct)
    {
        if (_store is not { IsConfigured: true }) return null;
        try
        {
            return await _store.ListAsync(InboxPathRules.ScanPrefix, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning(ex, "«Что качать»: папку Azure прочитать не удалось — статусы файлов по базе");
            return null;
        }
    }

    /// <summary>
    /// <c>links.json</c> папок соревнований: compID → содержимое. Заодно сверяет loglig-id (Влад, 19.12.2026):
    /// в базе его нет, а в файле есть — записываем во «Входящие»; в базе есть — отдаём свой; в файле другой —
    /// обновляем, но только у предстоящего и ещё не затянутого соревнования (на прошедшем id уже отработал).
    /// Читаем файлы соревнований окна статуса и тех, у кого id пуст. Сбой чтения запрос не роняет.
    /// </summary>
    private async Task<Dictionary<int, string>> ReadLinksAsync(
        IReadOnlyList<InboxBlob>? blobs, DateTime fromUtc, DateTime toUtc, DateOnly today, CancellationToken ct)
    {
        var result = new Dictionary<int, string>();
        if (blobs is null || _store is null) return result;
        var files = new Dictionary<int, InboxBlob>();
        foreach (var blob in blobs)
        {
            if (blob.Size is <= 0 or > InboxLinksFileRules.MaxSizeBytes) continue;
            if (InboxPathRules.LinksFileCompId(blob.Path) is not int compId) continue;
            files[compId] = blob;
        }
        if (files.Count == 0) return result;

        try
        {
            var ids = files.Keys.ToList();
            var rows = await _db.DiscoveredCompetitions
                .Where(d => ids.Contains(d.OrgCompId)
                            && (d.LogligId == null || (d.DateEnd >= fromUtc && d.DateStart <= toUtc)))
                .ToListAsync(ct);
            var written = 0;
            foreach (var row in rows)
            {
                var blob = files[row.OrgCompId];
                var json = await Inbox.InboxLinksReader.ReadAsync(_store, blob, ct);
                result[row.OrgCompId] = json;

                if (InboxLinksFileRules.LogligId(json) is int logligId && ApplyLogligId(row, logligId, today, blob.Path))
                    written++;
            }
            if (written > 0) await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning(ex, "«Что качать»: links.json прочитать не удалось — loglig-id и попытки не учтены");
        }
        return result;
    }

    public async Task<InboxKeyCreatedDto> CreateKeyAsync(string name, DateTime expiresAt, CancellationToken ct = default)
    {
        var key = InboxKeyRules.Generate();
        var row = new InboxKey
        {
            Name = name.Trim(),
            KeyHash = InboxKeyRules.Hash(InboxKeyRules.Normalize(key)!),
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc),
        };
        _db.InboxKeys.Add(row);
        await _db.SaveChangesAsync(ct);
        return new InboxKeyCreatedDto(row.Id, row.Name, key, row.ExpiresAt);
    }

    public async Task<bool> RevokeKeyAsync(int id, DateTime nowUtc, CancellationToken ct = default)
    {
        var row = await _db.InboxKeys.FirstOrDefaultAsync(k => k.Id == id, ct);
        if (row is null || row.RevokedAt is not null) return false;
        row.RevokedAt = nowUtc;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<InboxKeyInfoDto>> ListKeysAsync(CancellationToken ct = default) =>
        await _db.InboxKeys.AsNoTracking()
            .OrderBy(k => k.Id)
            .Select(k => new InboxKeyInfoDto(k.Id, k.Name, k.CreatedAt, k.ExpiresAt, k.RevokedAt, k.LastUsedAt))
            .ToListAsync(ct);
}
