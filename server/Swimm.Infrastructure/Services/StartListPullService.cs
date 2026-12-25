using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Забор стартового протокола соревнования (docs/plans/start-list-plan.md, шаг С4).
///
/// Порядок: программа дня (<c>AthleticsDisciplines</c>) → стартовый протокол каждого заплыва
/// (<c>StartList/{disciplineId}</c>) → заявки в <c>CompetitionEntries</c>.
///
/// Три решения, которые нельзя переизобрести:
///
/// 1. <b>Справочник <c>Competitions</c> не трогаем.</b> У предстоящего старта строки там нет,
///    и заводить её заранее нельзя: <c>BulkPullService</c> отбирает к затягиванию по
///    <c>MatchedCompetitionId is null</c>, и проштампованное соревнование выпало бы из пачки
///    навсегда. Идентичность заявки — <c>OrgCompId</c> (И7), имя и дата денормализованы.
///
/// 2. <b>Пловец матчится по <c>LogligId</c>, а не по имени.</b> В стартовом протоколе имена
///    только на иврите, зато у каждой строки стоит ссылка на карточку. Имя — фоллбек через
///    <see cref="LogligSwimmerNameResolver"/>, тот же, что у пособытийного импорта.
///
/// 3. <b>Клубы НЕ заводятся.</b> Именно матчинг-по-имени с созданием плодил клубы-дубли
///    (инцидент И-13: 59 клубов на 5141 результат за один переимпорт). Не нашёлся — заявка
///    уходит на псевдоклуб «No club» и ждёт импорта протокола, а число таких строк попадает
///    в отчёт.
///
/// Повторный запуск идемпотентен: он же и есть штатный режим, потому что посев меняется
/// до последнего дня.
/// </summary>
public sealed partial class StartListPullService : IStartListPullService
{
    /// <summary>Псевдоклуб для строк без опознанного клуба — тот же, что у импорта результатов.</summary>
    private const string NoClubName = "No club";

    /// <summary>
    /// Как часто перечитывать регламент. Забор идемпотентен и запускается хоть каждый час
    /// (посев меняется до последнего дня), а регламент за это время не меняется — качать
    /// PDF на каждый прогон значит платить за одно и то же.
    /// </summary>
    private static readonly TimeSpan RegulationRecheckAfter = TimeSpan.FromDays(7);

    private readonly SwimmDbContext _db;
    private readonly ICompetitionDiscoveryProvider _provider;
    private readonly IRegulationFetchService _regulations;
    private readonly IStartListPdfParser? _sheetParser;
    private readonly ISettingsService? _settings;
    private readonly ILogger<StartListPullService> _logger;

    public StartListPullService(
        SwimmDbContext db,
        ICompetitionDiscoveryProvider provider,
        IRegulationFetchService regulations,
        ILogger<StartListPullService> logger,
        IStartListPdfParser? sheetParser = null,
        ISettingsService? settings = null)
    {
        _settings = settings;
        _db = db;
        _provider = provider;
        _regulations = regulations;
        _logger = logger;
        _sheetParser = sheetParser;
    }

    public Task<StartListPullReport> PullAsync(int orgCompId, CancellationToken ct = default) =>
        PullAsync(orgCompId, StartListPullOptions.Full, ct);

    public async Task<StartListPullReport> PullAsync(int orgCompId, StartListPullOptions options, CancellationToken ct)
    {
        var stopEarlyIfNoSeed = options.StopEarlyIfNoSeed;
        var discovered = await _db.DiscoveredCompetitions
            .FirstOrDefaultAsync(d => d.OrgCompId == orgCompId, ct);

        if (discovered is null)
            return await FinishAsync(Fail(orgCompId, null,
                $"Соревнование {orgCompId} не значится во «Входящих» — сначала синхронизируйте список."), ct);

        // Риск №1 плана (§1.6): единственный путь к logligId — iframe на comp.asp. Он есть и
        // ДО старта (проверено 20.10 на compID 16853), но дочитывает его только фон, а фон
        // работает лишь в ProdAdmin. Поэтому кнопка дочитывает страницу сама, а не отсылает
        // админа к «Обновить» (И-54).
        if (discovered.LogligId is null)
        {
            var detailsError = await RefreshDetailsAsync(discovered, ct);
            if (detailsError is not null)
                return await FinishAsync(Fail(orgCompId, null,
                    $"Страница соревнования isr.org.il (compID {orgCompId}) не прочиталась: {detailsError}"), ct);
        }

        // iframe нет и на свежей странице — федерация ещё не выложила программу. Это не сбой
        // забора, а «тянуть пока нечего».
        if (discovered.LogligId is not int logligId)
            return await FinishAsync(Empty(orgCompId, null,
                $"На странице соревнования (isr.org.il/comp.asp?compID={orgCompId}) пока нет " +
                "программы loglig — федерация её ещё не выложила. Повторите позже."), ct);

        // Справка о старте (Т1): чемпионат ли это — по регламенту. Делается ДО заплывов и
        // независимо от того, сделан ли посев: флаг нужен табу Start list и тогда, когда
        // тянуть ещё нечего. Свои ошибки эта ветка глотает — регламент не повод завалить забор.
        // Программа, SL, заплывы и регламент — всё на loglig.com:2053 (09.12.2026): закрыт — честный отказ.
        // В журнал заборов отказ НЕ пишется: забора не было, а последняя запись журнала — это шаг
        // «Стартовый протокол» в чек-листе. Иначе «Обновить» после удачного «Из PDF» перекрашивал
        // шаг в «сорвался» при целых заявках (Влад, 09.12.2026, compID 16919).
        if (_settings is not null && !Swimm.Application.Mapping.OutboundPaceRules.Loglig2053Allowed(_settings))
            return Fail(orgCompId, logligId,
                $"Стартовый протокол не забран: {Swimm.Application.Mapping.OutboundPaceRules.Loglig2053SkippedText(_settings)}. Журнал заборов не тронут.");

        // Уровень 1 (loglig-request-levels-plan §2.7): только SL за даты федерации — без регламента и программы.
        if (options.SheetDaysFromFederation && _sheetParser is not null)
            return await PullSheetByFederationDaysAsync(discovered, logligId, ct);

        await RefreshMeetInfoAsync(orgCompId, logligId, ct);

        IReadOnlyList<LogligDisciplineGridRowDto> grid;
        try
        {
            grid = await _provider.FetchDisciplineGridAsync(logligId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Стартовый протокол {OrgCompId}: программа дня не прочиталась", orgCompId);
            return await FinishAsync(Fail(orgCompId, logligId, ex.Message), ct);
        }

        // Итоги программы «записалось / участвует» — для «что качать» (status_details). Сохранит любой
        // следующий SaveChanges (журнал заборов пишется на каждом выходе ниже).
        if (grid.Count > 0)
        {
            discovered.LogligRegistered = grid.Sum(e => e.Registered);
            discovered.LogligParticipants = grid.Sum(e => e.Participants);
            discovered.LogligCountsAt = DateTime.UtcNow;
        }

        // ── «Сначала SL» (фоновый обход, 08.12.2026): лист дня одним запросом ──
        string? sheetHash = null;
        var sheetOutcome = StartListSheetOutcome.NotAsked;
        if (options.SheetFirst && grid.Count > 0)
        {
            var (sheet, daySheets) = await ReadSheetAsync(orgCompId, logligId, grid, discovered, ct);
            if (sheet is null)
            {
                // SL не прочитался — обход как без него, с ранней остановкой, если она просилась.
                sheetOutcome = StartListSheetOutcome.Failed;
            }
            else if (sheet.AllEmpty)
            {
                return await FinishAsync(
                    Empty(orgCompId, logligId,
                        $"Посев ещё не сделан: общий стартовый лист («SL») пуст у всех дней программы " +
                        $"({grid.Count} заплывов) — заплывы не спрашивали. Повторите ближе к старту.")
                        with { Events = grid.Count, Sheet = StartListSheetOutcome.Empty }, ct);
            }
            else
            {
                var last = await _db.StartListPulls.AsNoTracking()
                    .Where(p => p.OrgCompId == orgCompId && p.Status != StartListPullStatus.Error)
                    .OrderByDescending(p => p.PulledAt).ThenByDescending(p => p.Id)
                    .Select(p => new { p.Status, p.SourceHash, p.Events, p.Entries })
                    .FirstOrDefaultAsync(ct);

                if (last is not null && StartListSheetRules.IsUnchanged(last.Status, last.SourceHash, sheet.Hash))
                {
                    // Посев тот же, что при прошлом удачном заборе: заявки в базе уже ему равны.
                    // Строка журнала — ok с прошлыми числами, чтобы правило частоты видело «посев забран».
                    return await FinishAsync(new StartListPullReport(
                        orgCompId, logligId, StartListPullStatus.Ok, null,
                        last.Events, 0, last.Entries, 0, 0, 0, last.Entries, 0, 0, 0,
                        DateTime.UtcNow, sheet.Hash, StartListSheetOutcome.Unchanged), ct);
                }

                // «One SL» (09.12.2026): посев изменился — заявки из самого листа, заплывы не спрашиваем.
                if (options.SheetOnly && _sheetParser is not null)
                    return await ImportFetchedSheetsAsync(discovered, logligId, grid.Count, daySheets, sheet.Hash, ct);

                // Посев есть и изменился: полный обход, без ранней остановки — SL уже сказал, что сеять есть что.
                sheetHash = sheet.Hash;
                sheetOutcome = StartListSheetOutcome.Changed;
                stopEarlyIfNoSeed = false;
            }
        }

        // ── Фаза A: читаем все заплывы, копим сырые строки ───────────────────
        var raw = new List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)>();
        var fetchedDisciplines = new List<int>();
        var failed = 0;

        // Ранняя остановка (дальние старты фонового обхода): личные заплывы первыми — эстафеты
        // сеют позже; первые ProbeDisciplines прочитались и все пусты — посева ещё нет, остальные
        // не спрашиваем. Сбой хоть одного запроса пробу отменяет: идём полным обходом.
        IReadOnlyList<LogligDisciplineGridRowDto> order =
            stopEarlyIfNoSeed ? grid.OrderBy(e => e.IsRelay).ToList() : grid;
        var stoppedEarly = false;

        foreach (var ev in order)
        {
            ct.ThrowIfCancellationRequested();
            if (stopEarlyIfNoSeed && raw.Count == 0 && failed == 0
                && fetchedDisciplines.Count >= StartListSweepRules.ProbeDisciplines)
            {
                stoppedEarly = true;
                break;
            }
            try
            {
                var startList = await _provider.FetchStartListAsync(ev.DisciplineId, ct);
                fetchedDisciplines.Add(ev.DisciplineId);
                foreach (var row in startList.Rows) raw.Add((ev, row));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                _logger.LogWarning(ex,
                    "Стартовый протокол {OrgCompId}: заплыв {DisciplineId} не прочитался",
                    orgCompId, ev.DisciplineId);
            }
        }

        // Программа есть, а стартовых протоколов нет — посев ещё не сделан. За неделю до
        // старта это норма, и красить её в ошибку значит приучить не смотреть на статус.
        if (raw.Count == 0 && failed == 0)
            return await FinishAsync(
                Empty(orgCompId, logligId,
                    $"Посев ещё не сделан: программа ({grid.Count} заплывов) выложена, записалось " +
                    $"{grid.Sum(e => e.Registered)} (графа «נרשמים»), но «Start list» " +
                    (stoppedEarly
                        ? $"у первых {fetchedDisciplines.Count} заплывов пуст — остальные не спрашивали (дальний старт, ранняя остановка). "
                        : "у всех заплывов пуст. ") +
                    "Заявки без заплыва и дорожки не тянем (решение В4) — повторите ближе к старту.")
                    with { Events = grid.Count, EventsFetched = fetchedDisciplines.Count, Sheet = sheetOutcome }, ct);

        // ── Фазы B и C: справочники, сверка с тем, что лежит, применение ─────
        // Полный удачный обход заодно убирает временные заявки из PDF «SL» (отрицательный номер
        // заплыва, StartListPullService.Pdf.cs): теперь у тех же заплывов есть настоящие номера.
        var applied = await ApplyAsync(raw, discovered, fetchedDisciplines, dropProvisional: failed == 0, ct);

        var status = failed > 0 ? StartListPullStatus.Partial : StartListPullStatus.Ok;
        return await FinishAsync(new StartListPullReport(
            orgCompId, logligId, status,
            failed > 0 ? $"Не прочиталось заплывов: {failed} из {grid.Count}." : null,
            grid.Count, fetchedDisciplines.Count, applied.Drafts,
            applied.Added, applied.Moved, applied.Removed, applied.Matched,
            applied.SwimmersCreated, applied.SwimmersStamped, applied.ClubsUnmatched,
            applied.PulledAt,
            // Отпечаток — только полному удачному: при partial часть заявок не сверена.
            status == StartListPullStatus.Ok ? sheetHash : null,
            sheetOutcome), ct);
    }

    /// <summary>Итог фаз B и C — общий у забора со страниц и у загрузки PDF «SL».</summary>
    private sealed record ApplyResult(
        int Drafts, int Added, int Moved, int Removed, int Matched,
        int SwimmersCreated, int SwimmersStamped, int ClubsUnmatched, DateTime PulledAt);

    /// <summary>
    /// Фазы B и C: справочники (пловцы и стили могут создаваться, клубы — нет), сверка с тем, что
    /// уже лежит, применение. Скоуп сверки — ТОЛЬКО прочитанные заплывы (<paramref name="scope"/>):
    /// иначе оборванная сеть на середине выглядела бы как «все снялись» и вычистила бы половину
    /// протокола. <paramref name="dropProvisional"/> — в скоуп входят и временные заявки из PDF
    /// (отрицательный номер заплыва) этого соревнования.
    /// </summary>
    private async Task<ApplyResult> ApplyAsync(
        List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)> raw,
        DiscoveredCompetition discovered, List<int> scope, bool dropProvisional, CancellationToken ct)
    {
        var resolution = await ResolveReferencesAsync(raw, ct);
        var drafts = BuildDrafts(raw, resolution, discovered);

        var orgCompId = discovered.OrgCompId;
        var existing = await _db.CompetitionEntries
            .Where(e => e.OrgCompId == orgCompId
                        && (scope.Contains(e.OrgDisciplineId) || (dropProvisional && e.OrgDisciplineId < 0)))
            .ToListAsync(ct);

        var match = StartListMatcher.Match(
            existing, drafts,
            e => new StartListKey(e.OrgDisciplineId, e.Heat, e.Lane, e.SwimmerId),
            d => new StartListKey(d.OrgDisciplineId, d.Heat, d.Lane, d.SwimmerId));

        var pulledAt = DateTime.UtcNow;
        foreach (var (old, fresh) in match.Matched) Apply(old, fresh, pulledAt);
        foreach (var (old, fresh) in match.Moved) Apply(old, fresh, pulledAt);
        foreach (var fresh in match.Added) _db.CompetitionEntries.Add(Apply(new CompetitionEntry(), fresh, pulledAt));
        _db.CompetitionEntries.RemoveRange(match.Removed);

        await _db.SaveChangesAsync(ct);

        return new ApplyResult(
            drafts.Count, match.Added.Count, match.Moved.Count, match.Removed.Count, match.Matched.Count,
            resolution.SwimmersCreated, resolution.SwimmersStamped, resolution.ClubsUnmatched, pulledAt);
    }

    /// <summary>
    /// Общий лист «SL» за все дни программы (<see cref="StartListSheetRules.Days"/>) одним запросом → итог.
    /// null — лист не прочитался: вызывающий идёт обходом как без SL.
    /// </summary>
    private async Task<(StartListSheetSummary? Summary, IReadOnlyList<LogligStartListSheetDto> Sheets)> ReadSheetAsync(
        int orgCompId, int logligId, IReadOnlyList<LogligDisciplineGridRowDto> grid,
        DiscoveredCompetition discovered, CancellationToken ct) =>
        await ReadSheetDaysAsync(orgCompId, logligId,
            StartListSheetRules.Days(grid, s => TrustedEventStart(s, discovered), discovered.DateStart), ct);

    /// <summary>
    /// Уровень 1 (docs/plans/loglig-request-levels-plan.md §2.7): только общий SL за все дни («הכל», один запрос; до
    /// 18.12.2026 — по запросу на каждую дату федерации) — ни программы, ни
    /// регламента, ни страниц заплывов. Пусто → empty; тот же отпечаток → ok с прошлыми числами; изменился → заявки из
    /// листа (номер заплыва — из прошлого забора по номеру события, иначе временный); не прочитался → error.
    /// </summary>
    private async Task<StartListPullReport> PullSheetByFederationDaysAsync(
        DiscoveredCompetition discovered, int logligId, CancellationToken ct)
    {
        var orgCompId = discovered.OrgCompId;
        var days = StartListSheetRules.FederationDays(discovered.DateStart, discovered.DateEnd);
        var last = await _db.StartListPulls.AsNoTracking()
            .Where(p => p.OrgCompId == orgCompId && p.Status != StartListPullStatus.Error)
            .OrderByDescending(p => p.PulledAt).ThenByDescending(p => p.Id)
            .Select(p => new { p.Status, p.SourceHash, p.Events, p.Entries })
            .FirstOrDefaultAsync(ct);
        var events = last?.Events ?? 0;

        var (sheet, daySheets) = await ReadSheetDaysAsync(orgCompId, logligId, days, ct);
        if (sheet is null)
            return await FinishAsync(Fail(orgCompId, logligId,
                    "Общий лист «SL» (все дни одним файлом) не прочитался. " +
                    "Уровень 1 обходом заплывов не подменяет — следующая проверка в следующий слот.")
                with { Events = events, Sheet = StartListSheetOutcome.Failed }, ct);

        if (sheet.AllEmpty)
            return await FinishAsync(
                Empty(orgCompId, logligId,
                    "Посева нет: общий лист «SL» за все дни пуст " +
                    "(даты федерации; уровень 1 программу не читает — если у loglig другая дата, затяните кнопкой «Обновить»).")
                    with { Events = events, Sheet = StartListSheetOutcome.Empty }, ct);

        if (last is not null && StartListSheetRules.IsUnchanged(last.Status, last.SourceHash, sheet.Hash))
            return await FinishAsync(new StartListPullReport(
                orgCompId, logligId, StartListPullStatus.Ok, null,
                last.Events, 0, last.Entries, 0, 0, 0, last.Entries, 0, 0, 0,
                DateTime.UtcNow, sheet.Hash, StartListSheetOutcome.Unchanged), ct);

        return await ImportFetchedSheetsAsync(discovered, logligId, events, daySheets, sheet.Hash, ct);
    }

    /// <summary>
    /// Общий лист «SL» за все дни ОДНИМ запросом («הכל», 18.12.2026; до того — запрос на каждый день) → итог.
    /// <paramref name="days"/> — дни старта для подписи и сообщений; первый — подпись листа в отпечатке.
    /// null — лист не прочитался.
    /// </summary>
    private async Task<(StartListSheetSummary? Summary, IReadOnlyList<LogligStartListSheetDto> Sheets)> ReadSheetDaysAsync(
        int orgCompId, int logligId, IReadOnlyList<DateOnly> days, CancellationToken ct)
    {
        var sheets = new List<LogligStartListSheetDto>(1);
        try
        {
            sheets.Add(await _provider.FetchStartListSheetAllAsync(logligId, days[0], ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Стартовый протокол {OrgCompId}: общий лист «SL» (все дни) не прочитался", orgCompId);
            return (null, []);
        }
        return (StartListSheetRules.Combine(sheets), sheets);
    }

    // ── Справка о старте (Т1) ────────────────────────────────────────────────

    /// <summary>
    /// Обновляет <see cref="CompetitionMeetInfo"/> по регламенту: чемпионат ли это.
    ///
    /// Три вещи, которые тут важны:
    /// 1. <b>Ручную правку не трогаем.</b> Пишем только <c>IsChampionship</c> — то, что
    ///    определил анализатор; решение админа живёт в <c>IsChampionshipOverride</c> и
    ///    переживает любое число перезаборов.
    /// 2. <b>Разминку не трогаем вовсе</b> — она вводится руками (решение Влада 29.08.2026).
    /// 3. <b>«Регламента нет» не значит «не чемпионат».</b> Не прочитали — оставляем прошлое
    ///    значение: обнулять флаг из-за оборванной сети значит менять вид витрины на пустом месте.
    /// </summary>
    private async Task RefreshMeetInfoAsync(int orgCompId, int logligId, CancellationToken ct)
    {
        try
        {
            var info = await _db.CompetitionMeetInfos
                .FirstOrDefaultAsync(m => m.OrgCompId == orgCompId, ct);

            var now = DateTime.UtcNow;
            if (info?.RegulationCheckedAt is DateTime checkedAt &&
                now - checkedAt < RegulationRecheckAfter)
                return;

            var fetched = await _regulations.FetchAsync(logligId, ct);
            // Не ходили (выключатель :2053) — «проверено» не ставим, иначе неделю не перечитаем.
            if (fetched.Skipped) return;

            if (info is null)
            {
                info = new CompetitionMeetInfo { OrgCompId = orgCompId };
                _db.CompetitionMeetInfos.Add(info);
            }

            info.RegulationCheckedAt = now;
            info.UpdatedAt = now;
            if (fetched.Url is { Length: > 0 }) info.RegulationUrl = fetched.Url;
            if (fetched.Analysis is { } analysis) info.IsChampionship = analysis.IsChampionship;

            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex,
                "Стартовый протокол {OrgCompId}: справку о старте обновить не удалось", orgCompId);
        }
    }

    // ── Справочники ──────────────────────────────────────────────────────────

    private sealed class Resolution
    {
        /// <summary>Ключ строки источника → пловец. Ключ — loglig-id либо «имя#год».</summary>
        public Dictionary<string, Swimmer> Swimmers { get; } = [];
        public Dictionary<string, Club> Clubs { get; } = [];
        public Dictionary<string, Style> Styles { get; } = [];
        public Club NoClub { get; set; } = null!;
        public int SwimmersCreated { get; set; }
        public int SwimmersStamped { get; set; }
        public int ClubsUnmatched { get; set; }
    }

    private async Task<Resolution> ResolveReferencesAsync(
        List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)> raw, CancellationToken ct)
    {
        var result = new Resolution();

        var swimmers = await _db.Swimmers
            .Include(s => s.Club)
            .ToListAsync(ct);
        var byLogligId = swimmers
            .Where(s => s.LogligId is not null)
            .ToDictionary(s => s.LogligId!.Value);
        var byNameKey = new Dictionary<string, Swimmer>();
        foreach (var s in swimmers)
        {
            var key = NameKey(s.LastName, s.FirstName, s.BirthYear);
            byNameKey.TryAdd(key, s);
        }

        // Имя источника — одной ячейкой в порядке «имя фамилия»; резать вслепую нельзя.
        var resolver = new LogligSwimmerNameResolver(swimmers.Select(s =>
            new KnownSwimmerName(s.LastName, s.FirstName, s.BirthYear, s.Club?.Name ?? string.Empty)));

        var clubs = await _db.Clubs.Where(c => c.MergedIntoId == null).ToListAsync(ct);
        foreach (var c in clubs) result.Clubs.TryAdd(c.Name.Trim(), c);

        result.NoClub = result.Clubs.GetValueOrDefault(NoClubName)
                        ?? await FindOrCreateNoClubAsync(result, ct);

        foreach (var s in await _db.Styles.ToListAsync(ct)) result.Styles.TryAdd(s.Name, s);

        // Новички этого забора: один ребёнок записан в несколько заплывов, и без общей
        // корзины он заводился бы по разу на каждый.
        var createdThisPull = new Dictionary<string, Swimmer>();

        foreach (var (ev, row) in raw)
        {
            // ── пловец ──
            var rowKey = RowSwimmerKey(row);
            if (!result.Swimmers.ContainsKey(rowKey))
            {
                Swimmer? swimmer = null;

                if (row.LogligId is int logligId && byLogligId.TryGetValue(logligId, out var byId))
                    swimmer = byId;

                if (swimmer is null)
                {
                    var resolved = resolver.Resolve(row.FullName, row.BirthYear, row.Club);
                    var nameKey = NameKey(resolved.LastName, resolved.FirstName, row.BirthYear ?? 0);

                    // Доверяем ключу имени, только когда резолвер СОПОСТАВИЛ его с базой.
                    // При Matched=false фамилия угадана эвристикой «последний токен», и
                    // склеивать по ней с существующим пловцом — это заводить тёзку-двойника.
                    if (resolved.Matched && byNameKey.TryGetValue(nameKey, out var byName))
                    {
                        swimmer = byName;
                    }
                    else if (createdThisPull.TryGetValue(nameKey, out var justCreated))
                    {
                        // Тот же новичок во втором своём заплыве. Без этой ветки один
                        // ребёнок заводился бы столько раз, во скольких заплывах записан.
                        swimmer = justCreated;
                    }
                    else
                    {
                        // Решение В5: новичка заводим сразу. Иначе родитель ребёнка, который
                        // ещё ни разу не плыл, не получит ссылку — а это ровно тот, кому
                        // стартовый протокол нужнее всего.
                        swimmer = new Swimmer
                        {
                            LastName = resolved.LastName,
                            FirstName = resolved.FirstName,
                            BirthYear = row.BirthYear ?? 0,
                            Gender = PersonGender(ev.Gender),
                            Origin = "isr"
                        };
                        _db.Swimmers.Add(swimmer);
                        createdThisPull[nameKey] = swimmer;
                        result.SwimmersCreated++;
                    }
                }

                // Штамп loglig-id: источник печатает его ССЫЛКОЙ на карточку самого пловца —
                // доказательство того же класса, что и протокол (ср. LogligStampService).
                if (row.LogligId is int id && swimmer.LogligId is null)
                {
                    swimmer.LogligId = id;
                    swimmer.LogligIdStatus = "Verified";
                    swimmer.LogligIdSource = "startlist";
                    swimmer.LogligIdVerifiedAt = DateTime.UtcNow;
                    byLogligId[id] = swimmer;
                    if (swimmer.Id != 0) result.SwimmersStamped++;
                }

                result.Swimmers[rowKey] = swimmer;
            }

            // ── клуб: только матчинг, без создания (см. решение 3 в шапке класса) ──
            var clubName = row.Club.Trim();
            if (clubName.Length == 0 || !result.Clubs.ContainsKey(clubName))
                result.ClubsUnmatched++;

            // ── стиль: канонический ключ, создаём при отсутствии ──
            if (ev.StyleName.Length > 0 && !result.Styles.ContainsKey(ev.StyleName))
            {
                var style = new Style { Name = ev.StyleName };
                _db.Styles.Add(style);
                result.Styles[ev.StyleName] = style;
            }
        }

        // Один SaveChanges: дальше нужны Id новых пловцов и стилей.
        await _db.SaveChangesAsync(ct);
        return result;
    }

    private async Task<Club> FindOrCreateNoClubAsync(Resolution result, CancellationToken ct)
    {
        var noClub = await _db.Clubs.FirstOrDefaultAsync(c => c.MergedIntoId == null && c.Name == NoClubName, ct);
        if (noClub is null)
        {
            noClub = new Club { Name = NoClubName, NameEn = NoClubName };
            _db.Clubs.Add(noClub);
            await _db.SaveChangesAsync(ct);
        }

        result.Clubs[NoClubName] = noClub;
        return noClub;
    }

    // ── Черновики заявок ─────────────────────────────────────────────────────

    private sealed record EntryDraft(
        int OrgCompId, DateTime CompDate, string CompName,
        int OrgDisciplineId, int? OrgEventNumber, int Heat, int Lane,
        int SwimmerId, int ClubId, int StyleId,
        string Distance, string Gender, string? EventCategory, string? AgeBand,
        DateTime? HeatStartAtUtc, string? Round, int? SeedTimeMs, string SeedTimeOriginal);

    private static List<EntryDraft> BuildDrafts(
        List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)> raw,
        Resolution resolution,
        DiscoveredCompetition discovered)
    {
        var drafts = new List<EntryDraft>(raw.Count);
        var seen = new HashSet<StartListKey>();
        var heatShifts = HeatShiftsBehindProgramme(raw, discovered);
        var eventDays = EventDays(raw, discovered);

        foreach (var (ev, row) in raw)
        {
            var swimmer = resolution.Swimmers[RowSwimmerKey(row)];
            var club = resolution.Clubs.GetValueOrDefault(row.Club.Trim()) ?? resolution.NoClub;
            var style = resolution.Styles.GetValueOrDefault(ev.StyleName);
            if (style is null) continue;   // дисциплина без опознанного стиля — не заявка

            var key = new StartListKey(ev.DisciplineId, row.Heat, row.Lane, swimmer.Id);
            // Источник изредка печатает строку дважды; уникальный индекс это отобьёт
            // исключением, а нам дубль в одном заборе просто не нужен.
            if (!seen.Add(key)) continue;

            // Дата дня — из САМОГО заплыва, если источник её назначил: у многодневки день
            // зашит в дату старта, и это точнее, чем DateStart всего события.
            //
            // SpecifyKind обязателен на фоллбеке: DateStart приходит из timestamptz и несёт
            // Kind=Utc, а колонка CompDate — календарная (timestamp without time zone), и
            // Npgsql на такой паре бросает ArgumentException. Ловится только на протоколах,
            // где хоть у одного заплыва не назначено время старта (пример — compID 16787:
            // соседние округа того же чемпионата затянулись, а этот падал).
            var day = eventDays[ev.DisciplineId];
            // Время события — на дне события: у финала, перенесённого на день предварительных, часы свои.
            var eventStart = TrustedEventStart(ev.StartAtLocal, discovered) is DateTime trusted
                ? day.ToDateTime(TimeOnly.FromDateTime(trusted))
                : (DateTime?)null;
            var compDate = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);

            drafts.Add(new EntryDraft(
                discovered.OrgCompId, compDate, discovered.Name,
                ev.DisciplineId, ev.EventNumber, row.Heat, row.Lane,
                swimmer.Id, club.Id, style.Id,
                ev.Distance, ev.Gender, ev.Category, ev.AgeBand,
                ToUtc(eventStart, row.HeatStartAt, heatShifts.GetValueOrDefault(ev.DisciplineId)), row.Round,
                ParseSeedMs(row.SeedTime), row.SeedTime ?? string.Empty));
        }

        return drafts;
    }

    /// <summary>
    /// День каждого события забора (И-87, 16923, 25.12.2026).
    /// <list type="number">
    /// <item>Дата старта заплыва, если источник её назначил и она в днях соревнования
    ///   (<see cref="TrustedEventStart"/>).</item>
    /// <item>Иначе день, напечатанный у события (<c>LogligDisciplineGridRowDto.Day</c>): в общем листе «SL»
    ///   финал до посева стоит без часов, но со своим днём. Раньше такой финал падал на <c>DateStart</c> —
    ///   заявки финалов 24.12 ложились под 22.12, и сшивка теряла их результаты.</item>
    /// <item>Иначе <c>DateStart</c>.</item>
    /// </list>
    /// Поверх — правило финала: финал не плывут раньше его предварительных. Если день финала раньше дня
    /// утренних событий той же дисциплины и пола (loglig напечатал финалы 50 вольным №823/824 под 24.12,
    /// а предварительные и сами финалы — 25.12), финал встаёт на день последнего из них (предварительных; нет их — «גמר ישיר»). Позже — не трогаем:
    /// финал на следующий день бывает.
    /// </summary>
    private static Dictionary<int, DateOnly> EventDays(
        List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)> raw, DiscoveredCompetition discovered)
    {
        var firstDay = DateOnly.FromDateTime(discovered.DateStart);
        var lastDay = DateOnly.FromDateTime(discovered.DateEnd).AddDays(ExtraDaysAfterEnd);

        var events = raw.GroupBy(r => r.Event.DisciplineId)
            .Select(g =>
            {
                var ev = g.First().Event;
                var day = TrustedEventStart(ev.StartAtLocal, discovered) is DateTime start
                    ? DateOnly.FromDateTime(start)
                    : ev.Day is DateOnly printed && printed >= firstDay && printed <= lastDay ? printed : firstDay;
                return (Event: ev, Day: day, Round: g.All(r => r.Row.Round == Swimm.Domain.ResultRounds.Final) ? Swimm.Domain.ResultRounds.Final
                    : g.Any(r => r.Row.Round == Swimm.Domain.ResultRounds.Prelim) ? Swimm.Domain.ResultRounds.Prelim
                    : Swimm.Domain.ResultRounds.TimedFinal);
            })
            .ToList();

        var days = events.ToDictionary(e => e.Event.DisciplineId, e => e.Day);
        foreach (var final in events.Where(e => e.Round == Swimm.Domain.ResultRounds.Final))
        {
            var same = events
                .Where(e => e.Round != Swimm.Domain.ResultRounds.Final && e.Event.StyleName == final.Event.StyleName
                            && e.Event.Distance == final.Event.Distance && e.Event.Gender == final.Event.Gender)
                .ToList();
            // В финал выходят из предварительных; «גמר ישיר» младших годов — только если предварительных нет вовсе.
            var prelims = same.Where(e => e.Round == Swimm.Domain.ResultRounds.Prelim).ToList();
            var feeders = (prelims.Count > 0 ? prelims : same).Select(e => e.Day).ToList();
            if (feeders.Count > 0 && feeders.Max() > final.Day) days[final.Event.DisciplineId] = feeders.Max();
        }
        return days;
    }

    private static CompetitionEntry Apply(CompetitionEntry entry, EntryDraft d, DateTime pulledAt)
    {
        entry.OrgCompId = d.OrgCompId;
        entry.CompDate = d.CompDate;
        entry.CompName = d.CompName;
        entry.OrgDisciplineId = d.OrgDisciplineId;
        entry.OrgEventNumber = d.OrgEventNumber;
        entry.Heat = d.Heat;
        entry.Lane = d.Lane;
        entry.SwimmerId = d.SwimmerId;
        entry.ClubId = d.ClubId;
        entry.StyleId = d.StyleId;
        entry.Distance = d.Distance;
        entry.Gender = d.Gender;
        entry.EventCategory = d.EventCategory;
        entry.AgeBand = d.AgeBand;
        entry.HeatStartAt = d.HeatStartAtUtc;
        entry.Round = d.Round;
        entry.SeedTimeMs = d.SeedTimeMs;
        entry.SeedTimeOriginal = d.SeedTimeOriginal;
        entry.PulledAt = pulledAt;
        return entry;
    }

    // ── Мелочи ───────────────────────────────────────────────────────────────

    /// <summary>Ключ строки источника: loglig-id, а если его нет — имя с годом.</summary>
    private static string RowSwimmerKey(LogligStartListRowDto row) =>
        row.LogligId is int id ? $"L{id}" : $"N{row.FullName.Trim()}#{row.BirthYear}";

    private static string NameKey(string last, string first, int year) =>
        $"{SwimmerDedupService.Normalize(last)}|{SwimmerDedupService.Normalize(first)}|{year}";

    /// <summary>
    /// Пол ЧЕЛОВЕКА из категории заплыва. «none» (микст) не пишем: человек не бывает
    /// «none», и записать это в карточку значило бы нарушить И14 — пол живёт в карточке.
    /// </summary>
    private static string? PersonGender(string eventGender) =>
        eventGender is "male" or "female" ? eventGender : null;

    /// <summary>
    /// Дата события + время заплыва → момент в UTC. Времени заплыва нет — берём время события.
    /// Перевод не удался (несуществующий час при переводе часов) — null: приблизительное
    /// время на витрине и так помечено «≈», а врать точным моментом нельзя.
    /// </summary>
    /// <summary>
    /// Время старта заплыва из сетки — только если его ДАТА лежит в днях соревнования.
    /// Иначе это опечатка источника, а не день: у compID 16853 (22.10.2026) заплыв №1 стоит
    /// на «15/10/2026 16:30», остальные без времени (И-54). Поверь мы ей — заявки заплыва
    /// уехали бы на неделю раньше, в прошлое. Такое время считаем неназначенным: день —
    /// <c>DateStart</c>, время старта — нет.
    ///
    /// Вперёд граница мягче: федерация бывает скупее программы. compID 16854 на isr.org.il —
    /// один день 23.10.2026, а у loglig заплывы №37–70 стоят на 24.10 (Р86, поправка 21.10).
    /// Отбрось мы их — половина протокола осталась бы без времени. Поэтому за <c>DateEnd</c>
    /// пускаем ещё <see cref="ExtraDaysAfterEnd"/> дня; дальше — уже опечатка месяца/года.
    /// </summary>
    private static DateTime? TrustedEventStart(DateTime? startLocal, DiscoveredCompetition discovered)
    {
        if (startLocal is not DateTime start) return null;
        var day = start.Date;
        return day >= discovered.DateStart.Date && day <= discovered.DateEnd.Date.AddDays(ExtraDaysAfterEnd)
            ? start : null;
    }

    /// <summary>Сколько дней после <c>DateEnd</c> «Входящих» ещё считаем днями соревнования (Р86).</summary>
    private const int ExtraDaysAfterEnd = 3;

    /// <summary>
    /// Сдвиг времён заплывов события, чей стартовый протокол ОПЕРЕЖАЕТ программу дня (Р89, И-57).
    /// У compID 16891 (06.11.2026) событие №28 в программе стоит на 18:48, а в его Start list
    /// у заплывов «שעת הזנקה» 00:26…00:53 — родитель видел «плывёт ночью». Программа тут права:
    /// заплывы события не начинаются раньше самого события. Поэтому первый заплыв ставим на
    /// время программы, остальные сдвигаем на ту же величину — шаг между ними из протокола.
    ///
    /// Допуск <see cref="HeatAheadTolerance"/>: программа печатает секунды («15:23:30»), а
    /// заплыв — только минуты («15:23»), это не расхождение. Событие, у которого ночное время
    /// стоит и в программе (№9 там же, 00:13), правило не трогает — сверять не с чем.
    /// </summary>
    private static Dictionary<int, TimeSpan> HeatShiftsBehindProgramme(
        List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)> raw,
        DiscoveredCompetition discovered)
    {
        var shifts = new Dictionary<int, TimeSpan>();
        foreach (var group in raw.GroupBy(r => r.Event.DisciplineId))
        {
            if (TrustedEventStart(group.First().Event.StartAtLocal, discovered) is not DateTime eventStart)
                continue;

            var firstHeat = group
                .Select(r => ParseHeatTime(r.Row.HeatStartAt))
                .Where(t => t is not null)
                .Min();
            if (firstHeat is not TimeOnly first) continue;

            var lag = eventStart.TimeOfDay - first.ToTimeSpan();
            if (lag > HeatAheadTolerance) shifts[group.Key] = lag;
        }
        return shifts;
    }

    /// <summary>На сколько заплыв может стоять раньше программы, не считаясь опечаткой (Р89).</summary>
    private static readonly TimeSpan HeatAheadTolerance = TimeSpan.FromMinutes(2);

    private static TimeOnly? ParseHeatTime(string? hhmm) =>
        hhmm is { Length: > 0 } && TimeOnly.TryParse(hhmm, out var t) ? t : null;

    private static DateTime? ToUtc(DateTime? eventStartLocal, string? heatStartHhmm, TimeSpan heatShift = default)
    {
        if (eventStartLocal is not DateTime eventStart) return null;

        var local = eventStart;
        if (ParseHeatTime(heatStartHhmm) is TimeOnly heatTime)
            local = eventStart.Date + heatTime.ToTimeSpan() + heatShift;

        // Пояс и перевод — общие с ручным вводом разминки (Т1), см. IsraelTime.
        return IsraelTime.ToUtc(local);
    }

    private static int? ParseSeedMs(string? seed) =>
        seed is null ? null : LogligClient.ParseTimeToMilliseconds(seed);

    // ── Журнал заборов ───────────────────────────────────────────────────────

    /// <summary>
    /// Дочитать детальную страницу comp.asp (venue + logligId) прямо в строку «Входящих» —
    /// то же, что «Обновить» (<see cref="CompetitionDiscoveryService.RefreshDetailsAsync"/>),
    /// но со своей развилкой: здесь «страница не прочиталась» и «на ней нет iframe» — разные
    /// ответы админу. Возвращает текст ошибки чтения либо null.
    /// </summary>
    private async Task<string?> RefreshDetailsAsync(DiscoveredCompetition discovered, CancellationToken ct)
    {
        try
        {
            var details = await _provider.FetchDetailsAsync(discovered.OrgCompId, ct);
            discovered.Venue = details.Venue;
            discovered.LogligId = details.LogligId;
            discovered.LastError = details.LogligId is null
                ? DiscoveryErrors.NoLogligIframe
                : null;
            await _db.SaveChangesAsync(ct);
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
                                       || ex is TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Стартовый протокол {OrgCompId}: детальная страница не прочиталась",
                discovered.OrgCompId);
            discovered.LastError = ex.Message;
            await _db.SaveChangesAsync(ct);
            return ex.Message;
        }
    }

    private static StartListPullReport Fail(int orgCompId, int? logligId, string error) =>
        new(orgCompId, logligId, StartListPullStatus.Error, error, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, DateTime.UtcNow);

    private static StartListPullReport Empty(int orgCompId, int? logligId, string note) =>
        new(orgCompId, logligId, StartListPullStatus.Empty, note, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, DateTime.UtcNow);

    /// <summary>Пишет строку журнала — и при неудаче тоже: «почему вчера ничего не приехало»
    /// иначе не разобрать. Та же роль, что у <c>ImportReconciliation</c> для импорта.</summary>
    private async Task<StartListPullReport> FinishAsync(StartListPullReport report, CancellationToken ct)
    {
        _db.StartListPulls.Add(new StartListPull
        {
            OrgCompId = report.OrgCompId,
            PulledAt = report.PulledAt,
            Events = report.Events,
            Entries = report.Entries,
            Added = report.Added,
            Removed = report.Removed,
            Moved = report.Moved,
            Status = report.Status,
            Error = report.Error,
            SourceHash = report.SourceHash
        });
        await _db.SaveChangesAsync(ct);
        return report;
    }
}
