using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;

namespace Swimm.Infrastructure.Repositories;

/// <summary>
/// Эталонная реализация админского CRUD (см. <see cref="ICompetitionAdminRepository"/>).
/// Пишет через owner-контекст <see cref="SwimmDbContext"/>; после мутаций сбрасывает публичный кэш.
/// </summary>
public class CompetitionAdminRepository : ICompetitionAdminRepository
{
    private readonly SwimmDbContext _db;
    private readonly ICompetitionRecalculationService? _recalc;

    /// <param name="recalc">
    /// Пересчёт материализованных величин (объединённые места + клубный зачёт) при смене
    /// <c>ShowCombineAllResults</c> или привязки <c>PointRuleClubsId</c>.
    /// Необязателен: null — пересчёт пропускается (тесты).
    /// </param>
    public CompetitionAdminRepository(SwimmDbContext db,
        ICompetitionRecalculationService? recalc = null)
    {
        _db = db;
        _recalc = recalc;
    }

    public async Task<PagedResult<CompetitionRowDto>> GetPagedAsync(string? search, string? categoryKey, int? year, int page, int pageSize, int? orgCompId = null)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 20;

        var heads = FilteredHeads(search, categoryKey, year);

        if (orgCompId is int oc)
        {
            // Сужаем до соревнования с этим OrgCompId (или всего его события) — точный переход
            // с Discovery на нужную строку. OrgCompId у дня события — резолвим к «голове» события.
            var target = await _db.Competitions.AsNoTracking()
                .Where(c => c.OrgCompId == oc)
                .Select(c => new { c.Id, c.EventId })
                .FirstOrDefaultAsync();
            heads = target == null
                ? heads.Where(_ => false)
                : target.EventId is int ev
                    ? heads.Where(c => c.EventId == ev)
                    : heads.Where(c => c.Id == target.Id);
        }

        var total = await heads.CountAsync();

        var headItems = await heads
            .OrderByDescending(c => c.Date)
            .ThenBy(c => c.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ProjectListItem)
            .ToListAsync();

        var rows = await BuildRowsAsync(headItems);
        return new PagedResult<CompetitionRowDto>(rows, total, page, pageSize);
    }

    public async Task<UnifiedCompetitionList> GetUnifiedAsync(
        string? search, string? categoryKey, int? season, string? stage, bool showSynthetic, int? month, int page, int pageSize,
        string? qualityFilter = null, string? kind = null, string? discipline = null,
        string? state = null, DateOnly? today = null, bool unpaged = false,
        bool decorate = true, IReadOnlySet<int>? splitsPendingOrgCompIds = null)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 20;
        var day = today ?? CompetitionRowStateRules.IsraelToday(DateTimeOffset.UtcNow);

        // 1) БД-сторона: все «головы» под фильтрами (без пагинации — мержим и режем в памяти).
        // На admin-масштабе (~1.5k соревнований) это приемлемо; при росте — вынести в БД-пагинацию.
        // Сезон (сен–авг) не фильтруем в SQL: Date лежит текстом, а строки с сайта всё равно
        // фильтруются в памяти — один предикат по SortDate ниже для обеих сторон.
        var heads = FilteredHeads(search, categoryKey, year: null);
        // Тестовая синтетика (SYNTH Meet…) по умолчанию скрыта — её сотни и она забивает список.
        if (!showSynthetic)
            heads = heads.Where(c => !c.Name.StartsWith("SYNTH "));
        var headItems = await heads
            .Select(ProjectListItem)
            .ToListAsync();
        var dbRows = await BuildRowsAsync(headItems);

        // Индекс «id соревнования (одиночного или дня события) → строка списка» — чтобы привязать
        // Discovery-оверлей к нужной строке (день события резолвится к «голове»).
        var rowByCompId = new Dictionary<int, CompetitionRowDto>();
        foreach (var r in dbRows)
            foreach (var id in r.Single != null ? [r.Single.Id] : r.Days.Select(d => d.Id))
                rowByCompId[id] = r;

        // 2) Discovery-сторона: все строки + резолв «discovered → соревнование» (OrgCompId
        // приоритетно, иначе имя+дата через общий матчер). OrgCompId соревнований — для приоритета.
        var discovered = await _db.DiscoveredCompetitions.AsNoTracking().ToListAsync();
        var matches = await new DiscoveryCompetitionMatcher(_db).MatchAsync(discovered);
        var compByOrgCompId = await _db.Competitions.AsNoTracking()
            .Where(c => c.OrgCompId != null)
            .Select(c => new { OrgCompId = c.OrgCompId!.Value, c.Id })
            .ToDictionaryAsync(c => c.OrgCompId, c => c.Id);

        var disciplineByCompId = await _db.Competitions.AsNoTracking()
            .Select(c => new { c.Id, c.Discipline })
            .ToDictionaryAsync(c => c.Id, c => c.Discipline);

        var unified = new List<UnifiedCompetitionRowDto>(dbRows.Count + discovered.Count);
        var overlaidRows = new HashSet<CompetitionRowDto>();

        int? CompIdOf(DiscoveredCompetition d) =>
            compByOrgCompId.TryGetValue(d.OrgCompId, out var byOrg)
                ? byOrg
                : matches.GetValueOrDefault(d.Id)?.CompetitionId;

        // Дубль страницы федерации: тот же LogligId, что у строки, уже лежащей в базе, —
        // затянут вместе с ней (решение Влада 26.11.2026). «В базе» — тем же резолвом, что ниже, но
        // без фильтров списка: близнец, скрытый поиском, всё равно в базе.
        var twinOf = DiscoveryLogligTwinRule.TwinOf(discovered.Select(d => new DiscoveryLogligTwinRule.Row(
            d.Id, d.OrgCompId, d.LogligId, d.DateStart, d.DateEnd,
            InDb: CompIdOf(d) is not null)));

        foreach (var d in discovered)
        {
            var site = new UnifiedSiteInfo
            {
                DiscoveredId = d.Id, OrgCompId = d.OrgCompId, Name = d.Name,
                DateStart = d.DateStart, DateEnd = d.DateEnd, Venue = d.Venue,
                Status = d.Status, Languages = d.Languages, LastError = d.LastError, LogligId = d.LogligId,
                EmptySourceAt = d.EmptySourceAt, EmptySourceBy = d.EmptySourceBy, Discipline = d.Discipline,
                AutoPullVerdict = d.AutoPullVerdict, AutoPullBlockedReason = d.AutoPullBlockedReason,
                AutoPullCheckedAt = d.AutoPullCheckedAt, AutoPullPoolType = d.AutoPullPoolType,
                PreviousDateStart = d.PreviousDateStart, MissingSince = d.MissingSince,
                DiscoveredAt = d.DiscoveredAt,
                TwinOfOrgCompId = twinOf.TryGetValue(d.Id, out var twin) ? twin : null
            };

            // Резолв к соревнованию: OrgCompId штампован → он; иначе матч по имени+дате.
            int? compId = CompIdOf(d);

            if (compId is int cid && rowByCompId.TryGetValue(cid, out var row))
            {
                // Импортировано: вешаем site-оверлей на строку БД (первый выигрывает — для многодневки
                // берём одну репрезентативную discovery-строку; языки/площадка из неё).
                if (overlaidRows.Add(row))
                    unified.Add(new UnifiedCompetitionRowDto
                    {
                        Stage = CompetitionStage.Imported, Db = row, Site = site, SortDate = RowDate(row)
                    });
            }
            else
            {
                // Только на сайте: в БД соревнования нет. Фильтры БД-стороны применяем и здесь:
                // category — исключает (у discovery нет категорий); search — по имени.
                // Сезон — общим предикатом ниже, вместе с БД-строками.
                if (!string.IsNullOrWhiteSpace(categoryKey)) continue;
                if (!string.IsNullOrWhiteSpace(search) &&
                    d.Name.IndexOf(search.Trim(), StringComparison.OrdinalIgnoreCase) < 0 &&
                    SearchNumber(search) != d.OrgCompId) continue;

                unified.Add(new UnifiedCompetitionRowDto
                {
                    Stage = d.Status == "ignored" ? CompetitionStage.Ignored : CompetitionStage.OnSite,
                    Site = site, SortDate = d.DateStart
                });
            }
        }

        // Строки БД без discovery-оверлея → «только в БД» (PDF-импорт без OrgCompId).
        foreach (var row in dbRows.Where(r => !overlaidRows.Contains(r)))
            unified.Add(new UnifiedCompetitionRowDto
            {
                Stage = CompetitionStage.DbOnly, Db = row, SortDate = RowDate(row)
            });

        // 2b) Вид спорта строки + фильтр. Признак ХРАНИТСЯ (Competition.Discipline /
        // DiscoveredCompetition.Discipline), здесь только читаем: по названию на лету не
        // фильтруем сознательно — правило разъехалось бы по вьюхам, а промах распознавания
        // нельзя было бы поправить на одной строке.
        foreach (var u in unified)
        {
            var compId = u.Db?.Single?.Id ?? (u.Db?.Days.Count > 0 ? u.Db.Days[0].Id : (int?)null);
            u.Discipline = compId is int id2 && disciplineByCompId.TryGetValue(id2, out var dsc)
                ? dsc
                : u.Site?.Discipline ?? Disciplines.Swimming;
        }

        // Пусто → только плавание: артистическое (~6% входящих) в список не идёт, но и не
        // теряется — «all» показывает всё, счётчик скрытых уходит наверх.
        var hiddenByDiscipline = 0;
        if (!string.Equals(discipline, "all", StringComparison.OrdinalIgnoreCase))
        {
            var wanted = Disciplines.IsValid(discipline) ? discipline! : Disciplines.Swimming;
            var before = unified.Count;
            unified = unified.Where(u => u.Discipline == wanted).ToList();
            hiddenByDiscipline = before - unified.Count;
        }

        // 2b-bis) Открытые находки Health по старту (соревнование, его строки и эстафеты, событие) —
        // одним запросом на весь список: значок строки и фильтр «С ошибками». Находки по пловцу,
        // клубу, стране не входят. Служебным вызовам (decorate: false — пачки) не нужно.
        var problems = qualityFilter == CompetitionProblemRules.Filter;
        if (decorate || problems)
        {
            var health = await LoadHealthCountsAsync();
            if (health.Count > 0)
                foreach (var u in unified)
                {
                    var keys = OwnersOf(u);
                    if (keys.Any(health.Contains))
                        u.Health = CompetitionProblemRules.Merge(keys.SelectMany(k => health[k]));
                }
        }

        // 2b-ter) Когда строку затянули — чип «✓ затянуто ДД.ММ» (решение Влада 26.11.2026).
        // Одним запросом по журналу импортов; у события — самый свежий день.
        if (decorate)
        {
            var imported = await _db.ImportHistory.AsNoTracking()
                .GroupBy(h => h.CompetitionId)
                .Select(g => new { CompetitionId = g.Key, At = g.Max(h => h.ImportDate) })
                .ToDictionaryAsync(x => x.CompetitionId, x => x.At);
            foreach (var u in unified.Where(u => u.Db != null))
            {
                var ids = u.Db!.Single != null ? [u.Db.Single.Id] : u.Db.Days.Select(d => d.Id);
                u.LastImportedAt = ids.Select(id => imported.TryGetValue(id, out var at) ? at : (DateTime?)null).Max();
            }
        }

        // 2c) Признак «чемпионат Израиля» — по названию любой стороны строки (у входящих других
        // признаков нет). Считаем всегда: он и фильтр «Тип», и иконка 🏆 в списке.
        foreach (var u in unified)
            u.IsChampionship = IsChampionshipRow(u);
        if (string.Equals(kind, "champ", StringComparison.OrdinalIgnoreCase))
            unified = unified.Where(u => u.IsChampionship).ToList();

        // 3) Фильтр по стадии (если задан).
        if (!string.IsNullOrWhiteSpace(stage) && Enum.TryParse<CompetitionStage>(stage, ignoreCase: true, out var st))
            unified = unified.Where(u => u.Stage == st).ToList();

        // 3b) T3b deep-link: доп. фильтр «здоровье данных» (те же предикаты, что DashboardStatusService).
        // Многодневное событие свёрнуто в одну строку — «нет OrgCompId»/«нет результатов» проверяем
        // по любому дню/сумме дней события, а не только по «голове».
        unified = qualityFilter switch
        {
            "discovery-error" => unified.Where(u => u.Site is { } s && DiscoveryErrorRule.NeedsAttention(
                s.LastError, s.EmptySourceAt, s.EmptySourceBy, s.DateStart, DateTime.UtcNow)).ToList(),
            "no-org-comp-id" => unified.Where(u => u.Db != null && (
                u.Db.Single != null ? u.Db.Single.OrgCompId == null : u.Db.Days.Any(d => d.OrgCompId == null))).ToList(),
            "no-results" => unified.Where(u => u.Db != null && (
                u.Db.Single != null ? u.Db.Single.ResultCount == 0 : u.Db.TotalResultCount == 0)).ToList(),
            // results-auto (П5): «ждут тебя» — незатянутые строки, которые задача не взяла; «взяла бы
            // сама» — с любой стадией: после ручного затягивания строка остаётся видна для сверки.
            // П6: «импорт не удался» — тоже «ждёт тебя»; «затянула сама» и «не сошлось» — рядом с «взяла бы».
            AutoPullFilters.Blocked => unified.Where(u => u.Db == null
                && u.Site?.AutoPullVerdict is ResultsAutoVerdicts.Blocked or ResultsAutoVerdicts.ImportFailed).ToList(),
            AutoPullFilters.WouldTake => unified.Where(u => u.Site?.AutoPullVerdict
                is ResultsAutoVerdicts.WouldTake or ResultsAutoVerdicts.Imported or ResultsAutoVerdicts.ImportMismatch).ToList(),
            _ => unified
        };

        // 3c) Рабочее состояние каждой строки (хэндофф «вариант E», раздел 2) — до всех счётчиков.
        foreach (var u in unified)
            u.Status = CompetitionRowStateRules.Evaluate(StateInput(u), day);

        // 3d) «С ошибками» (?filter=problems): правило — CompetitionProblemRules, после состояний
        // (Р115 читается из них). Промежуточные — по журналу доклеек у всех строк базы.
        IReadOnlyDictionary<int, SplitAttachNote>? splitNotes = null;
        if (problems)
        {
            splitNotes = await new SplitAttachJournal(_db).GetLatestForAllAsync();
            ApplySplitsRetry(unified, splitNotes, splitsPendingOrgCompIds);
            unified = unified.Where(CompetitionProblemRules.HasProblem).ToList();
        }

        // 4) Счётчики по сезонам — ДО фильтра по сезону, иначе на чипах остался бы один сезон.
        // ОДИН источник — состояния строк: «затянуто» и «тянуть нечего» старого счётчика — это
        // разбивка «закрыто» (CompetitionStateCounts.ClosedNothingToPull), а не отдельный подсчёт:
        // иначе затянутая строка с отметкой «неполные» была бы на чипе и «затянуто», и «долг»,
        // и сумма не сходилась бы со «всего».
        var seasonCounts = unified
            .Where(u => u.SortDate.Year > 1)
            .GroupBy(u => SeasonOf(u.SortDate))
            .OrderByDescending(g => g.Key)
            .Select(g => SeasonCountDto.FromStates(g.Key, CompetitionStateCounts.Of(g.Select(u => u.Status))))
            .ToList();

        // 4b) Фильтр по сезону (сен–авг) — один предикат на обе стороны, по дате строки.
        if (season is int s)
            unified = unified.Where(u => u.SortDate.Year > 1 && SeasonOf(u.SortDate) == s).ToList();

        // 4c) Счётчики по месяцам (под текущими фильтрами вкл. сезон, но ДО фильтра по месяцу).
        var monthStates = Enumerable.Repeat(CompetitionStateCounts.Zero, 12).ToArray();
        foreach (var u in unified)
            if (u.SortDate.Year > 1) // непарсибельные даты (MinValue) не считаем
                monthStates[u.SortDate.Month - 1] = monthStates[u.SortDate.Month - 1].Add(u.Status!);
        var monthCounts = monthStates.Select(m => m.Total).ToArray();
        var monthImported = monthStates.Select(m => m.ClosedInDb).ToArray();
        var monthNothingToPull = monthStates.Select(m => m.ClosedNothingToPull).ToArray();


        // 5) Фильтр по месяцу (если задан) + единый date-desc порядок + пагинация в памяти.
        if (month is >= 1 and <= 12)
            unified = unified.Where(u => u.SortDate.Year > 1 && u.SortDate.Month == month).ToList();

        // 5b) Числа переключателя состояний — под всеми фильтрами, кроме самого ?state=.
        var listStates = CompetitionStateCounts.Of(unified.Select(u => u.Status));
        if (CompetitionStateFilters.Parse(state) is { } bucket)
            unified = unified.Where(u => u.Status!.Bucket == bucket).ToList();

        unified = unified.OrderByDescending(u => u.SortDate).ToList();
        var total = unified.Count;
        if (unpaged)
        {
            page = 1;
            pageSize = Math.Max(total, 1);
        }
        var pageItems = unified.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        await AttachStartListBadgesAsync(pageItems);
        IReadOnlyList<TruncatedCheckDto> truncated = [];
        if (decorate)
        {
            // Журнал доклеек — ОДИН запрос: при фильтре уже прочитан для всех, иначе — для строк
            // страницы. Его же страница берёт для подписи шага 9 (UnifiedCompetitionList.SplitNotes).
            if (splitNotes == null)
            {
                var ids = pageItems.SelectMany(CompIdsOf).Distinct().ToList();
                splitNotes = ids.Count == 0 ? new Dictionary<int, SplitAttachNote>() : await new SplitAttachJournal(_db).GetLatestAsync(ids);
                ApplySplitsRetry(pageItems, splitNotes, splitsPendingOrgCompIds);
            }
            await AttachHealthFindingsAsync(pageItems);
            if (problems) truncated = await LoadTruncatedChecksAsync();
        }
        return new UnifiedCompetitionList(
            new PagedResult<UnifiedCompetitionRowDto>(pageItems, total, page, pageSize), monthCounts,
            hiddenByDiscipline, monthImported, seasonCounts, monthNothingToPull, monthStates, listStates)
        {
            SplitNotes = splitNotes,
            TruncatedChecks = truncated,
        };
    }

    /// <summary>Id соревнований строки: одиночное — своё, событие — всех дней; строка «Входящих» — пусто.</summary>
    private static IReadOnlyList<int> CompIdsOf(UnifiedCompetitionRowDto u) =>
        u.Db == null ? [] : u.Db.Single != null ? [u.Db.Single.Id] : u.Db.Days.Select(d => d.Id).ToList();

    /// <summary>
    /// «Владельцы» находок строки: каждое соревнование (день) и, у события, само событие —
    /// находка <c>CompetitionEvent</c> (EntityId = EventId) относится к строке события.
    /// </summary>
    private static IReadOnlyList<HealthOwner> OwnersOf(UnifiedCompetitionRowDto u)
    {
        var owners = CompIdsOf(u).Select(id => new HealthOwner(false, id)).ToList();
        if (u.Db?.EventId is int ev) owners.Add(new HealthOwner(true, ev));
        return owners;
    }

    /// <summary>Кому принадлежит находка: соревнованию (день) или событию.</summary>
    private readonly record struct HealthOwner(bool IsEvent, int Id);

    /// <summary>Строка находки, приведённая к «владельцу» — общая форма веток UNION ALL.</summary>
    private sealed class HealthRow
    {
        public int Owner { get; init; }
        public bool IsEvent { get; init; }
        public int FindingId { get; init; }
        public string CheckId { get; init; } = "";
        public int Severity { get; init; }
        public string Message { get; init; } = "";
        public string? Link { get; init; }
    }

    // EntityType находок, которые относятся к старту (список с причинами — docs/admin-pages/competitions.md,
    // «Проблемы старта»). Swimmer, Club, Country, Check — не про старт и не считаются.
    private const string HealthEntityCompetition = "Competition";
    private const string HealthEntityResult = "Result";
    private const string HealthEntityRelay = "Relay";
    private const string HealthEntityEvent = "CompetitionEvent";

    /// <summary>
    /// Открытые находки (Warning/Error) по старту — четыре ветки одним UNION ALL:
    /// <c>Competition</c> (EntityId = Id соревнования), <c>Result</c> (Results.Id → CompetitionId, по
    /// PK), <c>Relay</c> (Relays.Id → строка эстафеты Results.RelayId → CompetitionId, по индексу
    /// IX_Results_RelayId), <c>CompetitionEvent</c> (EntityId = EventId — к строке события).
    /// <paramref name="compIds"/>/<paramref name="eventIds"/> — сузить до строк страницы; null — все.
    /// </summary>
    private IQueryable<HealthRow> OpenHealthRows(List<int>? compIds = null, List<int>? eventIds = null)
    {
        var open = _db.DataCheckFindings.AsNoTracking()
            .Where(f => f.Resolution == null && f.EntityId != null
                        && f.Severity >= CompetitionProblemRules.WarningSeverity);

        var direct = open.Where(f => f.EntityType == HealthEntityCompetition);
        if (compIds != null) direct = direct.Where(f => compIds.Contains(f.EntityId!.Value));
        var q = direct.Select(f => new HealthRow
        {
            Owner = f.EntityId!.Value, IsEvent = false, FindingId = f.Id, CheckId = f.CheckId,
            Severity = f.Severity, Message = f.Message, Link = f.Link,
        });

        var viaResult =
            from f in open.Where(f => f.EntityType == HealthEntityResult)
            join r in _db.Results on (long)f.EntityId!.Value equals r.Id
            select new { f, r.CompetitionId };
        var viaRelay =
            from f in open.Where(f => f.EntityType == HealthEntityRelay)
            join r in _db.Results on f.EntityId equals r.RelayId
            select new { f, r.CompetitionId };
        foreach (var branch in new[] { viaResult, viaRelay })
        {
            var b = compIds == null ? branch : branch.Where(x => compIds.Contains(x.CompetitionId));
            q = q.Concat(b.Select(x => new HealthRow
            {
                Owner = x.CompetitionId, IsEvent = false, FindingId = x.f.Id, CheckId = x.f.CheckId,
                Severity = x.f.Severity, Message = x.f.Message, Link = x.f.Link,
            }));
        }

        var ev = open.Where(f => f.EntityType == HealthEntityEvent);
        if (compIds != null)
        {
            var evIds = eventIds ?? [];
            ev = ev.Where(f => evIds.Contains(f.EntityId!.Value));
        }
        return q.Concat(ev.Select(f => new HealthRow
        {
            Owner = f.EntityId!.Value, IsEvent = true, FindingId = f.Id, CheckId = f.CheckId,
            Severity = f.Severity, Message = f.Message, Link = f.Link,
        }));
    }

    /// <summary>
    /// Открытые находки по «владельцам» (соревнование / событие) в разбивке по проверке и severity —
    /// один запрос на весь список. Вход каждой ветки — частичный индекс открытых находок; Results
    /// достаётся по ключу (PK или IX_Results_RelayId), целиком не читается: цена растёт с числом
    /// открытых находок, а не строк результатов (план — docs/admin-pages/competitions.md).
    /// </summary>
    private async Task<ILookup<HealthOwner, CompetitionHealthCount>> LoadHealthCountsAsync()
    {
        var rows = await OpenHealthRows()
            .GroupBy(x => new { x.IsEvent, x.Owner, x.CheckId, x.Severity })
            .Select(g => new { g.Key.IsEvent, g.Key.Owner, g.Key.CheckId, g.Key.Severity, Count = g.Count() })
            .ToListAsync();
        return rows.ToLookup(r => new HealthOwner(r.IsEvent, r.Owner),
            r => new CompetitionHealthCount(r.CheckId, r.Severity, r.Count));
    }

    /// <summary>
    /// Тексты открытых находок для блока «Что не так» — только строкам страницы, одним запросом.
    /// На строку — первые <see cref="CompetitionHealthFinding.PerRowLimit"/> (ошибки первыми).
    /// </summary>
    private async Task AttachHealthFindingsAsync(IReadOnlyList<UnifiedCompetitionRowDto> rows)
    {
        var withHealth = rows.Where(r => r.Health.Count > 0).ToList();
        if (withHealth.Count == 0) return;
        var ids = withHealth.SelectMany(CompIdsOf).Distinct().ToList();
        var events = withHealth.Select(r => r.Db?.EventId).OfType<int>().Distinct().ToList();

        var found = (await OpenHealthRows(ids, events).ToListAsync())
            .ToLookup(x => new HealthOwner(x.IsEvent, x.Owner));
        foreach (var row in withHealth)
            row.HealthFindings = OwnersOf(row)
                .SelectMany(k => found[k])
                .DistinctBy(x => x.FindingId)
                .OrderByDescending(x => x.Severity).ThenBy(x => x.CheckId, StringComparer.Ordinal).ThenBy(x => x.FindingId)
                .Take(CompetitionHealthFinding.PerRowLimit)
                .Select(x => new CompetitionHealthFinding(x.FindingId, x.CheckId, x.Severity, x.Message, x.Link))
                .ToList();
    }

    /// <summary>
    /// «Промежуточные не доклеились» у строки — хоть одному дню нужен повтор по
    /// <see cref="SplitAutoAttachRules.DayNeedsRetry"/> (с учётом доклейки, идущей прямо сейчас:
    /// compID дня в очереди импорта). То же правило, что у шага 9 чек-листа.
    /// </summary>
    private static void ApplySplitsRetry(IEnumerable<UnifiedCompetitionRowDto> rows,
        IReadOnlyDictionary<int, SplitAttachNote> notes, IReadOnlySet<int>? pendingOrgCompIds)
    {
        if (notes.Count == 0) return;
        foreach (var row in rows)
        {
            if (row.Db == null) continue;
            var days = row.Db.Single != null ? [row.Db.Single] : row.Db.Days;
            row.SplitsNeedRetry = days.Any(d => SplitAutoAttachRules.DayNeedsRetry(
                notes.GetValueOrDefault(d.Id),
                (d.OrgCompId ?? row.Site?.OrgCompId) is int oc && pendingOrgCompIds?.Contains(oc) == true));
        }
    }

    /// <summary>
    /// Проверки, записавшие не все находки (<c>Sys_DataCheckStates.Shown &lt; Total</c>, срез в 50),
    /// у которых находки бывают про старт, — строка над списком при фильтре «С ошибками»: значок
    /// и фильтр видят только записанное.
    /// </summary>
    private async Task<IReadOnlyList<TruncatedCheckDto>> LoadTruncatedChecksAsync()
    {
        var types = new[] { HealthEntityCompetition, HealthEntityResult, HealthEntityRelay, HealthEntityEvent };
        return await _db.DataCheckStates.AsNoTracking()
            .Where(s => !s.Failed && s.Shown < s.Total && s.Severity >= CompetitionProblemRules.WarningSeverity
                        && _db.DataCheckFindings.Any(f => f.CheckId == s.CheckId && types.Contains(f.EntityType)))
            .OrderBy(s => s.CheckId)
            .Select(s => new TruncatedCheckDto(s.CheckId, s.Shown, s.Total))
            .ToListAsync();
    }

    /// <summary>
    /// Бейдж «стартовый протокол затянут» (решение Влада 18.10.2026) — только строкам текущей
    /// страницы и одним запросом на всю страницу: журнал по OrgCompId, правило — в
    /// <see cref="StartListBadgeRules"/>. Колонку «заявок N» раньше пропустили именно из-за
    /// цены построчного запроса (docs/admin-pages/competitions.md) — здесь его нет.
    /// </summary>
    private async Task AttachStartListBadgesAsync(IReadOnlyList<UnifiedCompetitionRowDto> rows)
    {
        var orgIds = rows.Where(r => r.Site != null).Select(r => r.Site!.OrgCompId).Distinct().ToList();
        if (orgIds.Count == 0) return;

        var pulls = await _db.StartListPulls.AsNoTracking()
            .Where(p => orgIds.Contains(p.OrgCompId))
            .Select(p => new
            {
                p.OrgCompId,
                Fact = new StartListPullFact(p.PulledAt, p.Status, p.Events, p.Entries, p.Added, p.Removed, p.Moved),
            })
            .ToListAsync();
        var byOrg = pulls.ToLookup(p => p.OrgCompId, p => p.Fact);

        var now = DateTime.UtcNow;
        foreach (var site in rows.Select(r => r.Site).OfType<UnifiedSiteInfo>())
        {
            site.StartList = StartListBadgeRules.Evaluate(byOrg[site.OrgCompId], site.DateStart, now);
            site.NoLogligIframeFinal = site.NoLogligIframe
                && NoLogligIframeRules.IsFinal(site.DateStart, site.DateEnd, now);
        }

        // Разминка по дням (шаг 3 чек-листа панели) — тем же одним запросом на страницу. Ключ таблицы —
        // (OrgCompId, день), строка на день одна; но после переноса старта остаются дни по старым
        // датам — считаем только дни внутри нынешних дат старта, иначе шаг 3 «сделан» раньше времени.
        var warmUps = (await _db.CompetitionWarmUps.AsNoTracking()
                .Where(w => orgIds.Contains(w.OrgCompId))
                .Select(w => new { w.OrgCompId, w.Date })
                .ToListAsync())
            .ToLookup(w => w.OrgCompId, w => w.Date.Date);
        foreach (var site in rows.Select(r => r.Site).OfType<UnifiedSiteInfo>())
        {
            var from = site.DateStart.Date;
            var to = site.DateEnd < site.DateStart ? from : site.DateEnd.Date;
            site.WarmUpDays = warmUps[site.OrgCompId].Where(d => d >= from && d <= to).Distinct().Count();
        }

        // Шаг «§ Регламент» (09.12.2026): сохранённый разбор по compID — тем же одним запросом на страницу.
        var regulations = await _db.CompetitionMeetInfos.AsNoTracking()
            .Where(m => orgIds.Contains(m.OrgCompId) && m.RegulationAnalysisJson != null)
            .ToListAsync();
        var regByOrg = regulations.ToDictionary(m => m.OrgCompId);
        foreach (var site in rows.Select(r => r.Site).OfType<UnifiedSiteInfo>())
            if (regByOrg.TryGetValue(site.OrgCompId, out var info)
                && Swimm.Infrastructure.Services.RegulationStore.ToDto(info) is { Analysis: { } a } dto)
                site.Regulation = RegulationSources.Caption(a, dto.Source, info.RegulationFileName, dto.CheckedAt);
    }

    /// <summary>
    /// Вход правила состояний из строки списка.
    ///
    /// Даты: у строки базы — свои (одиночное — дата, событие — первый и последний день), у
    /// строки «Входящих» — с сайта. Если есть обе стороны, берётся ОБЪЕДИНЕНИЕ диапазонов:
    /// многодневку тянут по дням (путь Б в docs/pull-to-prod.md), и в базе лежат только уже
    /// затянутые дни — по ним одним последний день «прошёл» бы на второй день старта.
    /// Даты «Входящих» лежат полночью без пояса — это уже местные календарные дни.
    ///
    /// «Не опубликованы» — ошибка забора при пустом loglig-id (детали читались, iframe нет):
    /// так её ставят и суточный забор, и забор стартового протокола. Пустой loglig-id БЕЗ
    /// ошибки сюда не входит: детали просто ещё не загружались.
    ///
    /// «Помечено вручную» — строка «Входящих» со статусом imported, которой в базе нет
    /// (кнопка «✓ имп.»): её закрыл человек.
    /// </summary>
    private static CompetitionRowStateInput StateInput(UnifiedCompetitionRowDto u)
    {
        DateOnly? first = null, last = null;
        void Extend(DateOnly? from, DateOnly? to)
        {
            if (from is not { Year: > 1 } f) return;
            var t = to is { Year: > 1 } tt && tt >= f ? tt : f;
            first = first is { } a && a < f ? a : f;
            last = last is { } b && b > t ? b : t;
        }

        if (u.Db != null)
        {
            var dates = (u.Db.Single != null ? [u.Db.Single.Date] : u.Db.Days.Select(d => d.Date))
                .Select(ParseDbDate).OfType<DateOnly>().ToList();
            if (dates.Count > 0) Extend(dates.Min(), dates.Max());
        }
        if (u.Site != null)
            Extend(DateOnly.FromDateTime(u.Site.DateStart), DateOnly.FromDateTime(u.Site.DateEnd));

        var partial = u.Db != null && (u.Db.Single != null
            ? u.Db.Single.PartialResults != null
            : u.Db.PartialDayCount > 0);

        // Дней в базе против дней по сайту (решение Влада 23.11.2026): у одиночного — один,
        // у события — разных дат его дней. Диапазон сайта — только Site (не объединение).
        var dbDays = u.Db == null ? 0
            : u.Db.Single != null ? 1
            : u.Db.Days.Select(d => d.Date).Where(d => !string.IsNullOrEmpty(d)).Distinct().Count();
        int? siteDays = u.Site is { } st && st.DateEnd.Date >= st.DateStart.Date
            ? (st.DateEnd.Date - st.DateStart.Date).Days + 1
            : null;
        var missingDaysAccepted = u.Db != null && (u.Db.Single != null
            ? u.Db.Single.MissingDaysAccepted
            : u.Db.Days.Any(d => d.MissingDaysAccepted));

        return new CompetitionRowStateInput(
            u.Stage, first, last,
            AutoPullVerdict: u.Site?.AutoPullVerdict,
            NoProtocolMark: u.Site?.EmptySourceAt != null,
            ResultsNotPublished: u.Site is { LastError: not null, LogligId: null },
            PartialResults: partial,
            MarkedImported: u.Db == null && string.Equals(u.Site?.Status, "imported", StringComparison.OrdinalIgnoreCase),
            // MissingSince лежит в UTC — день пропажи считаем по Израилю, как и «сегодня».
            MissingSinceDay: u.Site?.MissingSince is { } gone
                ? DateOnly.FromDateTime(IsraelTime.ToLocal(gone))
                : null,
            DbDayCount: dbDays,
            SiteDayCount: siteDays,
            MissingDaysAccepted: missingDaysAccepted,
            TwinInDb: u.Db == null && u.Site?.TwinOfOrgCompId != null,
            NoProtocolByParse: u.Site?.EmptySourceIsParse == true);
    }

    private static DateOnly? ParseDbDate(string? s) =>
        DateOnly.TryParseExact(s, "dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>
    /// Чемпионат = чемпионат ИЗРАИЛЯ по названию. Правило живёт в Application
    /// (<see cref="CompetitionNameRules.IsChampionship"/>) — его же зовёт календарь главной для
    /// будущих стартов из «Входящих»; здесь — прежняя точка входа для админки и пакетного забора.
    /// </summary>
    public static bool IsChampionship(string? name) => CompetitionNameRules.IsChampionship(name);

    /// <summary>
    /// Чемпионат ли соревнование с учётом регламента. Регламент сам по себе — СЛАБАЯ улика:
    /// обычный турнир сплошь и рядом упоминает чемпионат как цель подготовки («תהווה להתכונן
    /// לאליפות ישראל» у «מילניום 2025») или как образец («קבוצות הגיל זהות לקבוצות הגיל
    /// באליפות ישראל» у «ליגה מס 1 צעירים»). Оба уехали в БД с ложной галкой.
    ///
    /// Формулировки отклоняет <c>RegulationAnalyzer</c>, но гоняться за ними бесконечно:
    /// федерация напишет по-третьему. Поэтому структурная страховка — ПОДТВЕРЖДЕНИЕ ИМЕНЕМ:
    /// регламент ставит галку, только если в названии есть слово «чемпионат». Одного слова
    /// достаточно (без «ישראל»): «אליפות חורף ארנה גילאי 10-11» — возрастной чемпионат
    /// страны, его полное имя на сайте федерации теряет «ישראל», и регламент тут как раз
    /// уместная вторая улика.
    ///
    /// ⚠ Цена правила: настоящий чемпионат, названный вовсе без слова «אליפות», галку сам
    /// не получит — её ставит админ, цитата регламента у него перед глазами.
    /// </summary>
    public static bool IsChampionship(string? name, bool regulationSaysChampionship) =>
        IsChampionship(name)
        || (regulationSaysChampionship && MentionsChampionshipWord(name));

    /// <summary>
    /// Качать ли промежуточные (эстафеты + личные) для строки discovery. Имени мало: у
    /// возрастного чемпионата «אליפות חורף ארנה גילאי 11-10 מחוז צפון» нет «ישראל», и
    /// бэкфилл 19.09.2026 прошёл его без доклейки (discovery 201/202). Поэтому вторая улика —
    /// галка <c>Competition.IsChampionship</c>, если соревнование уже в базе: по OrgCompId
    /// или через склейку <c>CompetitionSources</c>. Галка — решение админа, она сильнее имени.
    /// </summary>
    public static async Task<bool> ShouldFetchSplitsAsync(
        SwimmDbContext db, string? name, int? orgCompId, CancellationToken ct = default)
    {
        if (IsChampionship(name)) return true;
        if (orgCompId is not int id) return false;
        return await db.Competitions.AnyAsync(c => c.OrgCompId == id && c.IsChampionship, ct)
            || await db.CompetitionSources.AnyAsync(
                s => s.OrgCompId == id && s.Competition!.IsChampionship, ct);
    }

    /// <summary>Есть ли в названии слово «чемпионат» — на иврите или по-английски.</summary>
    public static bool MentionsChampionshipWord(string? name) =>
        !string.IsNullOrEmpty(name)
        && (name.Contains("אליפות", StringComparison.Ordinal)
            || name.Contains("championship", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Чемпионат ли строка объединённого списка. Если соревнование есть в БД — источник истины
    /// ФЛАГ <c>Competition.IsChampionship</c> (галка на Edit), эвристика по названию для таких
    /// строк не применяется: снятая руками галка не должна возвращаться сама.
    /// Эвристика остаётся только для строк «только на сайте» — их в БД ещё нет, флага негде взять.
    /// </summary>
    private static bool IsChampionshipRow(UnifiedCompetitionRowDto u) =>
        u.Db != null
            // У одиночной строки флаги живут в Single (на самом CompetitionRowDto они
            // заполняются только для «головы» многодневного события).
            ? u.Db.Single?.IsChampionship ?? u.Db.IsChampionship
            : IsChampionship(u.Site?.Name);

    /// <summary>
    /// Сезон плавания по дате: сентябрь–август, называется годом окончания (окт-2024 → 2025).
    /// Совпадает с cYear на isr.org.il (проверено на списке cYear=2025: окт-2024 … авг-2025).
    /// ⚠ Это нумерация ФЕДЕРАЦИИ — на 1 больше публичной (год начала), которой пользуются
    /// страницы спортсмена и клуба. Обе живут в <see cref="SeasonMath"/>, смешивать нельзя.
    /// </summary>
    public static int SeasonOf(DateTime date) => SeasonMath.FederationYearOf(date);

    /// <summary>Дата строки для сортировки: одиночное — своя дата, событие — дата первого дня.
    /// Date хранится текстом «дд/ММ/гггг»; непарсибельное → MinValue (уедет вниз списка).</summary>
    private static DateTime RowDate(CompetitionRowDto row)
    {
        var s = row.Single?.Date ?? (row.Days.Count > 0 ? row.Days[0].Date : null);
        return DateTime.TryParseExact(s, "dd/MM/yyyy",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var dt) ? dt : DateTime.MinValue;
    }

    /// <summary>
    /// Поиск — целое положительное число? Тогда он ищет ещё и по номеру (compID федерации или Id
    /// соревнования в базе), а не только подстрокой в названии.
    /// </summary>
    private static int? SearchNumber(string? search) =>
        int.TryParse(search?.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;

    /// <summary>
    /// «Головы» списка = одиночные соревнования ИЛИ многодневные события (свёрнуты в одну строку),
    /// с фильтрами поиск/категория/сезон. «Голова» события — день с минимальным DayNumber
    /// (min, а не ==1, чтобы событие не пропало, если день 1 удалили). Общий шов для
    /// <see cref="GetPagedAsync"/> и <see cref="GetUnifiedAsync"/>.
    /// </summary>
    private IQueryable<Competition> FilteredHeads(string? search, string? categoryKey, int? year)
    {
        var heads = _db.Competitions.AsNoTracking().Where(c =>
            c.EventId == null ||
            c.DayNumber == _db.Competitions.Where(x => x.EventId == c.EventId).Min(x => x.DayNumber));

        if (!string.IsNullOrWhiteSpace(search))
        {
            // Экранируем LIKE-метасимволы (\ % _), иначе поиск по литералу «100%» или «a_b»
            // трактует их как wildcard'ы и матчит лишнее / не находит нужное.
            var s = search.Trim()
                .Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            // По имени/подзаголовку головы. У события имя общее на всех днях — поиск по названию
            // события работает; по подзаголовку конкретного дня внутри события — нет (приемлемо).
            //
            // Число — ещё и номер: compID федерации или Id соревнования в базе, у события — любого
            // его дня (решение Влада 22.11.2026). На список по номеру ведут находки /Admin/Health
            // (`?q=<Id соревнования>`) — раньше поиск понимал только имя, и они открывали пустой
            // список. Имя тоже остаётся: «2026» должно находить старты по году в названии.
            if (SearchNumber(search) is int n)
                heads = heads.Where(c =>
                    EF.Functions.ILike(c.Name, $"%{s}%", "\\") ||
                    (c.SubName != null && EF.Functions.ILike(c.SubName, $"%{s}%", "\\")) ||
                    c.Id == n || c.OrgCompId == n ||
                    (c.EventId != null && _db.Competitions.Any(x =>
                        x.EventId == c.EventId && (x.Id == n || x.OrgCompId == n))));
            else
                heads = heads.Where(c =>
                    EF.Functions.ILike(c.Name, $"%{s}%", "\\") ||
                    (c.SubName != null && EF.Functions.ILike(c.SubName, $"%{s}%", "\\")));
        }

        if (!string.IsNullOrWhiteSpace(categoryKey))
        {
            // Категория может быть проставлена не на самой голове, а на другом дне того же события
            // (обычно одинаково на всех днях, но подстраховываемся) — матчим по всей группе дней.
            var compIdsWithCategory = _db.CategoryCompetitions
                .Where(cc => cc.Category.Key == categoryKey)
                .Select(cc => cc.CompetitionId);
            heads = heads.Where(c =>
                compIdsWithCategory.Contains(c.Id) ||
                (c.EventId != null && _db.Competitions.Any(x =>
                    x.EventId == c.EventId && compIdsWithCategory.Contains(x.Id))));
        }

        if (year is int y)
        {
            // Date хранится текстом «дд/ММ/гггг» — год всегда последние 4 символа.
            var yearStr = y.ToString();
            heads = heads.Where(c =>
                c.Date.EndsWith(yearStr) ||
                (c.EventId != null && _db.Competitions.Any(x =>
                    x.EventId == c.EventId && x.Date.EndsWith(yearStr))));
        }

        return heads;
    }

    /// <summary>
    /// Достраивает проектированные «головы» до строк списка: подтягивает дни событий и категории
    /// (по одному запросу на набор), сворачивает события ≥2 дней. Общий шов для пагинированного
    /// и объединённого списков.
    /// </summary>
    private async Task<List<CompetitionRowDto>> BuildRowsAsync(IReadOnlyList<CompetitionListItemDto> headItems)
    {
        // Дни событий, попавших в набор, — одним запросом.
        var eventIds = headItems.Where(h => h.EventId != null).Select(h => h.EventId!.Value).ToList();
        var daysByEvent = new Dictionary<int, List<CompetitionListItemDto>>();
        if (eventIds.Count > 0)
        {
            var days = await _db.Competitions.AsNoTracking()
                .Where(c => c.EventId != null && eventIds.Contains(c.EventId!.Value))
                .OrderBy(c => c.DayNumber)
                .Select(ProjectListItem)
                .ToListAsync();
            daysByEvent = days
                .GroupBy(d => d.EventId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());
        }

        var rows = headItems.Select(h =>
        {
            // Событие показываем свёрнутым только если реально ≥2 дней (иначе — обычная строка).
            if (h.EventId is int evId && daysByEvent.TryGetValue(evId, out var days) && days.Count >= 2)
            {
                return new CompetitionRowDto
                {
                    EventId = evId,
                    EventName = h.EventName ?? h.Name,
                    Days = days,
                    DayCount = days.Count,
                    TotalResultCount = days.Sum(d => d.ResultCount),
                    SuspectCount = days.Sum(d => d.SuspectCount),
                    PartialDayCount = days.Count(d => d.PartialResults != null),
                    // Событие проверено, только если проверены ВСЕ дни; показываем самый
                    // старый прогон — по нему видно, не устарела ли проверка.
                    QualityScannedAt = days.All(d => d.QualityScannedAt != null)
                        ? days.Min(d => d.QualityScannedAt)
                        : null,
                    DateRange = FormatDateRange(days),
                    PoolType = days[0].PoolType,
                    Country = days[0].Country,
                    // Флаг на шапке — только если он у всех дней (обычно так и есть).
                    IsMasters = days.All(d => d.IsMasters),
                    IsAward = days.All(d => d.IsAward),
                    // Чемпионат — если хоть один день помечен: регламент у события один.
                    IsChampionship = days.Any(d => d.IsChampionship),
                    ShowCombineAllResults = days.All(d => d.ShowCombineAllResults),
                    // «Не ведётся» у события = у ВСЕХ его дней: один день с зачётом делает
                    // событие зачётным, иначе флаг соврал бы про остальные.
                    ClubPointsDisabled = days.All(d => d.ClubPointsDisabled),
                };
            }
            return new CompetitionRowDto { Single = h };
        }).ToList();

        // Категории для всех соревнований в наборе (одиночные + дни) — одним запросом (бейджи в списке).
        var allItems = rows.SelectMany(r => r.Single != null ? new[] { r.Single } : r.Days.ToArray()).ToList();
        var itemIds = allItems.Select(i => i.Id).ToList();
        if (itemIds.Count > 0)
        {
            var cats = await _db.CategoryCompetitions.AsNoTracking()
                .Where(cc => itemIds.Contains(cc.CompetitionId))
                .Join(_db.Categories, cc => cc.CategoryId, cat => cat.Id,
                    (cc, cat) => new { cc.CompetitionId, cat.Key, cat.Name, cat.Badge, cat.DisplayOrder })
                .OrderBy(x => x.DisplayOrder)
                .ToListAsync();
            var byComp = cats
                .GroupBy(x => x.CompetitionId)
                .ToDictionary(g => g.Key, g => g.Select(x => new CategoryTagDto { Key = x.Key, Name = x.Name, Badge = x.Badge }).ToList());
            foreach (var it in allItems)
                if (byComp.TryGetValue(it.Id, out var list)) it.Categories = list;
        }

        // У шапки события — категории, общие для всех дней (обычно одинаковые).
        foreach (var r in rows.Where(r => r.IsEvent && r.Days.Count > 0))
        {
            r.Categories = r.Days[0].Categories
                .Where(c => r.Days.All(d => d.Categories.Any(x => x.Key == c.Key)))
                .ToList();
        }

        return rows;
    }

    public async Task<IReadOnlyList<CategoryTagDto>> GetAllCategoriesAsync() =>
        await _db.Categories.AsNoTracking()
            .OrderBy(c => c.DisplayOrder)
            .Select(c => new CategoryTagDto { Key = c.Key, Name = c.Name, Badge = c.Badge })
            .ToListAsync();

    public async Task<IReadOnlyList<int>> GetAvailableSeasonsAsync()
    {
        // Обе стороны объединённого списка: справочник (Date текстом «дд/ММ/гггг») и строки с сайта.
        var dates = await _db.Competitions.AsNoTracking()
            .Where(c => c.Date.Length == 10)
            .Select(c => c.Date)
            .Distinct()
            .ToListAsync();
        var seasons = dates
            .Select(d => DateTime.TryParseExact(d, "dd/MM/yyyy",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var dt) ? (DateTime?)dt : null)
            .Where(dt => dt.HasValue)
            .Select(dt => SeasonOf(dt!.Value))
            .ToList();

        var siteDates = await _db.DiscoveredCompetitions.AsNoTracking()
            .Select(d => d.DateStart)
            .Distinct()
            .ToListAsync();
        seasons.AddRange(siteDates.Select(SeasonOf));

        return seasons.Distinct().OrderByDescending(s => s).ToList();
    }

    public async Task<IReadOnlyList<int>> GetAvailableYearsAsync()
    {
        // Date хранится текстом «дд/ММ/гггг» (длина 10) — год всегда последние 4 символа.
        var years = await _db.Competitions.AsNoTracking()
            .Where(c => c.Date.Length == 10)
            .Select(c => c.Date.Substring(6, 4))
            .Distinct()
            .ToListAsync();
        return years
            .Where(y => int.TryParse(y, out _))
            .Select(int.Parse)
            .OrderByDescending(y => y)
            .ToList();
    }

    /// <summary>Проекция Competition → строка списка. Общая для «голов» и для дней события.</summary>
    private Expression<Func<Competition, CompetitionListItemDto>> ProjectListItem => c => new CompetitionListItemDto
    {
        Id = c.Id,
        Name = c.Name,
        SubName = c.SubName,
        Date = c.Date,
        PoolType = (c.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : c.PoolType),
        Country = c.Country != null ? c.Country.CountryCode : "",
        OrgCompId = c.OrgCompId,
        IsMasters = c.IsMasters,
        IsAward = c.IsAward,
        IsChampionship = c.IsChampionship,
        HasSplits = c.HasSplits,
        LogligHasSplits = c.LogligHasSplits,
        LogligSplitsProbedAt = c.LogligSplitsProbedAt,
        ShowCombineAllResults = c.ShowCombineAllResults,
        ClubPointsDisabled = c.ClubPointsDisabled,
        PointRuleClubsId = c.PointRuleClubsId,
        PointRuleSwimmersId = c.PointRuleSwimmersId,
        EventId = c.EventId,
        EventName = c.Event != null ? c.Event.Name : null,
        DayNumber = c.DayNumber,
        ResultCount = _db.Results.Count(r => r.CompetitionId == c.Id),
        ResultUrlCount = c.OrgCompId != null
            ? _db.CompetitionResultUrls.Count(u => u.OrgCompId == c.OrgCompId)
            : 0,
        QualityScannedAt = c.QualityScannedAt,
        SuspectCount = _db.Results.Count(r => r.CompetitionId == c.Id && r.SuspectReason != null),
        // Видна, пока стоит и не принята как есть (PartialResultsState.IsShownFor — тот же предикат).
        PartialResults = c.PartialResultsAcceptedAt == null ? c.PartialResults : null,
        MissingDaysAccepted = c.PartialResults == null && c.PartialResultsAcceptedAt != null,
        Loglig2053SkippedAt = c.Loglig2053SkippedAt
    };

    /// <summary>«дд/ММ/гггг – дд/ММ/гггг» по дням события (или один день, если даты совпали).</summary>
    private static string FormatDateRange(IReadOnlyList<CompetitionListItemDto> days)
    {
        var first = days[0].Date;
        var last = days[^1].Date;
        return string.IsNullOrEmpty(last) || last == first ? first : $"{first} – {last}";
    }

    public async Task<CompetitionEditDto?> GetByIdAsync(int id)
    {
        var c = await _db.Competitions
            .AsNoTracking()
            .Include(x => x.Event)
            .Include(x => x.Country)
            .FirstOrDefaultAsync(x => x.Id == id);

        if (c == null) return null;

        var dto = new CompetitionEditDto
        {
            Id = c.Id,
            Name = c.Name,
            SubName = c.SubName,
            Date = c.Date,
            PoolType = (c.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : c.PoolType),
            Country = c.Country != null ? c.Country.CountryCode : "",
            OrgCompId = c.OrgCompId,
            IsMasters = c.IsMasters,
            IsAward = c.IsAward,
            IsChampionship = c.IsChampionship,
            HasSplits = c.HasSplits,
            LogligHasSplits = c.LogligHasSplits,
            ShowCombineAllResults = c.ShowCombineAllResults,
            EventId = c.EventId,
            EventName = c.Event?.Name,
            DayNumber = c.DayNumber,
            StandingKindOverride = c.StandingKindOverride,
            PointRuleClubsId = c.PointRuleClubsId,
            PointRuleSwimmersId = c.PointRuleSwimmersId,
            ClubPointsDisabled = c.ClubPointsDisabled,
            PartialResults = c.PartialResults,
            PartialResultsAt = c.PartialResultsAt,
            PartialResultsAcceptedAt = c.PartialResultsAcceptedAt,
            EventDayCount = c.EventId == null
                ? 1
                : await _db.Competitions.CountAsync(x => x.EventId == c.EventId),
            ResultCount = await _db.Results.CountAsync(r => r.CompetitionId == c.Id),
            CategoryKeys = await _db.CategoryCompetitions
                .AsNoTracking()
                .Where(cc => cc.CompetitionId == c.Id)
                .Join(_db.Categories, cc => cc.CategoryId, cat => cat.Id, (cc, cat) => cat.Key)
                .ToListAsync()
        };

        var days = await LoadSiteDaysAsync(c);
        dto.DbDayCount = days.DbDays;
        dto.SiteDayCount = days.SiteDays;
        dto.MissingDaysAcceptedAt = days.AcceptedAt;

        if (c.OrgCompId != null)
        {
            dto.ResultUrls = await _db.CompetitionResultUrls
                .AsNoTracking()
                .Where(u => u.OrgCompId == c.OrgCompId)
                .OrderBy(u => u.Culture)
                .Select(u => new CompetitionResultUrlDto
                {
                    Id = u.Id,
                    OrgCompId = u.OrgCompId,
                    Culture = u.Culture,
                    Url = u.Url
                })
                .ToListAsync();
        }

        return dto;
    }

    public async Task<CompetitionSaveResult> CreateAsync(CompetitionInputDto input)
    {
        var error = await ValidateAsync(input, excludeId: null);
        if (error != null) return CompetitionSaveResult.Fail(error);

        var comp = new Competition();
        Apply(comp, input);
        await ApplyCountryAsync(comp, input.Country);
        _db.Competitions.Add(comp);
        var save = await SaveAsync(comp);
        if (save.Success) await SyncCategoriesAsync(comp.Id, input.CategoryKeys);
        return save;
    }

    public async Task<CompetitionSaveResult> UpdateAsync(int id, CompetitionInputDto input)
    {
        var comp = await _db.Competitions.FindAsync(id);
        if (comp == null) return CompetitionSaveResult.Fail($"Соревнование #{id} не найдено");

        var error = await ValidateAsync(input, excludeId: id);
        if (error != null) return CompetitionSaveResult.Fail(error);

        // Смена/очистка OrgCompId, к которому привязаны URL результатов, порвёт FK
        // (CompetitionResultUrls.OrgCompId → Competitions.OrgCompId, только ON DELETE CASCADE,
        // без ON UPDATE). Блокируем с понятным текстом вместо DbUpdateException/500.
        if (comp.OrgCompId != input.OrgCompId && comp.OrgCompId is int oldOrg)
        {
            var urlCount = await _db.CompetitionResultUrls.CountAsync(u => u.OrgCompId == oldOrg);
            if (urlCount > 0)
                return CompetitionSaveResult.Fail(
                    $"К текущему OrgCompId={oldOrg} привязано URL результатов: {urlCount}. " +
                    "Удалите их перед сменой или очисткой OrgCompId.");
        }

        // Объединённые места считаются только у соревнований с этим флагом. Включили задним
        // числом — строки остались с пустым CombinedPlace, и тоггл на клиенте показал бы
        // пустую таблицу; выключили — значения обязаны обнулиться, иначе останутся от
        // прошлой жизни (docs/points-rules-per-competition-plan.md §3.4).
        var combineChanged = comp.ShowCombineAllResults != input.ShowCombineAllResults;
        // Клубный зачёт материализован (ClubCompetitionStandings) и считается по привязанному
        // правилу — смена привязки обязана его пересчитать, иначе витрина остаётся на очках
        // старого правила (Маккаби-2026 #1565: импорт посчитал по автоподбору, привязка
        // правила из quick-edit зачёт не тронула).
        var clubRuleChanged = comp.PointRuleClubsId != input.PointRuleClubsId;

        Apply(comp, input);
        await ApplyCountryAsync(comp, input.Country);
        var save = await SaveAsync(comp);
        if (save.Success) await SyncCategoriesAsync(comp.Id, input.CategoryKeys);

        if (save.Success && (combineChanged || clubRuleChanged) && _recalc is not null)
        {
            // Соревнование уже сохранено — сбой пересчёта не должен отменять правку формы.
            // Аварийный прогон: `dotnet run -- --recalc-combined` (места) и
            // `dotnet run -- --rebuild-club-standings` (клубный зачёт).
            try { await _recalc.RecalculateCompetitionAsync(comp.Id); }
            catch (Exception) { /* лог не нужен: аварийный прогон закрывает случай */ }
        }

        return save;
    }

    /// <summary>SaveChanges + инвалидация кэша с перехватом гонки уникальности (проверка
    /// в <see cref="ValidateAsync"/> не атомарна с записью — параллельный сабмит мог вставить дубль).</summary>
    private async Task<CompetitionSaveResult> SaveAsync(Competition comp)
    {
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            return CompetitionSaveResult.Fail(
                "Не удалось сохранить: нарушено ограничение уникальности " +
                "(название+дата+бассейн или OrgCompId уже заняты).");
        }
        return CompetitionSaveResult.Ok(comp.Id);
    }

    public async Task<CompetitionSaveResult> AddResultUrlAsync(int orgCompId, string culture, string url)
    {
        culture = culture.Trim();
        url = url.Trim();

        if (string.IsNullOrEmpty(culture)) return CompetitionSaveResult.Fail("Culture обязателен");
        if (string.IsNullOrEmpty(url)) return CompetitionSaveResult.Fail("URL обязателен");

        // OrgCompId должен существовать у какого-то соревнования — иначе URL «висит» без связи.
        if (!await _db.Competitions.AnyAsync(c => c.OrgCompId == orgCompId))
            return CompetitionSaveResult.Fail($"Нет соревнования с OrgCompId={orgCompId}");

        if (await _db.CompetitionResultUrls.AnyAsync(u => u.OrgCompId == orgCompId && u.Culture == culture))
            return CompetitionSaveResult.Fail($"URL для culture «{culture}» уже есть");

        _db.CompetitionResultUrls.Add(new CompetitionResultUrl
        {
            OrgCompId = orgCompId,
            Culture = culture,
            Url = url
        });
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Гонка с параллельным добавлением того же (OrgCompId, Culture) — есть UNIQUE-индекс.
            return CompetitionSaveResult.Fail($"URL для culture «{culture}» уже есть");
        }
        return CompetitionSaveResult.Ok(orgCompId);
    }

    public async Task<bool> RemoveResultUrlAsync(int urlId, int orgCompId)
    {
        // Привязка к orgCompId — чтобы со страницы одного соревнования нельзя было удалить
        // URL другого по подделанному urlId.
        var entity = await _db.CompetitionResultUrls
            .FirstOrDefaultAsync(u => u.Id == urlId && u.OrgCompId == orgCompId);
        if (entity == null) return false;

        _db.CompetitionResultUrls.Remove(entity);
        await _db.SaveChangesAsync();
        return true;
    }

    // ── helpers ────────────────────────────────────────────────────────────────

    private static void Apply(Competition comp, CompetitionInputDto input)
    {
        comp.Name = input.Name.Trim();
        comp.SubName = string.IsNullOrWhiteSpace(input.SubName) ? null : input.SubName.Trim();
        comp.Date = (input.Date ?? "").Trim();
        // Форма возит КУРС одним токеном (25m | 50m | openwater) — раскладываем в два поля сущности.
        (comp.WaterKind, comp.PoolType) = WaterKinds.Split(input.PoolType);
        comp.OrgCompId = input.OrgCompId;
        // IsMasters — производный от членства в категории Masters (галочки в форме нет).
        comp.IsMasters = input.CategoryKeys.Contains(Category.MastersKey);
        comp.IsAward = input.IsAward;
        comp.IsChampionship = input.IsChampionship;
        comp.HasSplits = input.HasSplits;
        // Ответ «есть ли на loglig промежуточные» (этап 2а) правится рукой: пишет и время ответа.
        if (comp.LogligHasSplits != input.LogligHasSplits)
        {
            comp.LogligHasSplits = input.LogligHasSplits;
            comp.LogligSplitsProbedAt = input.LogligHasSplits is null ? null : DateTime.UtcNow;
            if (input.LogligHasSplits is null) comp.LogligSplitsProbeTries = 0;
        }
        comp.ShowCombineAllResults = input.ShowCombineAllResults;
        // Пустая строка из формы = «Авто» (null), иначе мусор поехал бы в БД.
        comp.StandingKindOverride = string.IsNullOrWhiteSpace(input.StandingKindOverride)
            ? null
            : input.StandingKindOverride.Trim();
        comp.PointRuleClubsId = input.PointRuleClubsId;
        comp.PointRuleSwimmersId = input.PointRuleSwimmersId;
        comp.ClubPointsDisabled = input.ClubPointsDisabled;
    }

    /// <summary>
    /// Страна соревнования из ввода: alpha-3 код (ISR…) → FK на Countries, find-or-create
    /// (как в импорте JsonImportService и HubGroupCrudCore.ApplyCountryAsync). Пустой код —
    /// снимает страну (CountryId = null).
    /// </summary>
    private async Task ApplyCountryAsync(Competition comp, string? countryCode)
    {
        // Нормализация ДО поиска — общая с импортом и группами (CountryCodes.Normalize):
        // alpha-2 в справочнике заводит вторую запись той же страны, docs/data-integrity.md §14.
        var code = CountryCodes.Normalize(countryCode);
        if (code.Length == 0)
        {
            comp.CountryId = null;
            return;
        }

        var country = await _db.Countries.FirstOrDefaultAsync(c => c.CountryCode == code);
        if (country == null)
        {
            country = new Country { CountryCode = code, CountryName = code };
            _db.Countries.Add(country);
            await _db.SaveChangesAsync();
        }
        comp.CountryId = country.Id;
    }

    /// <summary>Приводит членство соревнования в категориях к заданному набору ключей (add/remove).</summary>
    private async Task SyncCategoriesAsync(int competitionId, IReadOnlyCollection<string> keys)
    {
        var wantedIds = await _db.Categories.AsNoTracking()
            .Where(c => keys.Contains(c.Key))
            .Select(c => c.Id)
            .ToListAsync();

        var existing = await _db.CategoryCompetitions
            .Where(cc => cc.CompetitionId == competitionId)
            .ToListAsync();

        var existingIds = existing.Select(cc => cc.CategoryId).ToHashSet();
        var toRemove = existing.Where(cc => !wantedIds.Contains(cc.CategoryId)).ToList();
        var toAdd = wantedIds.Where(catId => !existingIds.Contains(catId)).ToList();

        if (toRemove.Count == 0 && toAdd.Count == 0) return;

        if (toRemove.Count > 0)
            _db.CategoryCompetitions.RemoveRange(toRemove);

        foreach (var catId in toAdd)
        {
            var nextOrder = (await _db.CategoryCompetitions
                .Where(cc => cc.CategoryId == catId)
                .MaxAsync(cc => (int?)cc.DisplayOrder) ?? 0) + 1;
            _db.CategoryCompetitions.Add(new CategoryCompetition
            {
                CategoryId = catId,
                CompetitionId = competitionId,
                DisplayOrder = nextOrder
            });
        }

        await _db.SaveChangesAsync();
    }

    /// <summary>Проверка уникальности до записи (дружелюбный текст вместо DbUpdateException).</summary>
    private async Task<string?> ValidateAsync(CompetitionInputDto input, int? excludeId)
    {
        if (string.IsNullOrWhiteSpace(input.Name))
            return "Название обязательно";

        var name = input.Name.Trim();
        // Пустое текстовое поле формы биндится в null (не ""), поэтому Date/PoolType/Country
        // (не обязательные, без required-проверки) нормализуем через ?? "" перед Trim().
        var date = (input.Date ?? "").Trim();
        // input.PoolType — КУРС: длина бассейна или «openwater». Пустая длина у бассейна не
        // проходит (её же отбил бы CHECK WK1, но текстом СУБД, а не человеческим).
        var course = (input.PoolType ?? "").Trim();

        if (!WaterKinds.IsValidCourse(course))
            return $"Выберите бассейн ({string.Join(" / ", PoolTypes.All)}) или площадку «Открытая вода»";
        var (_, pool) = WaterKinds.Split(course);

        // UNIQUE (Name, Date, PoolType)
        var dupKey = await _db.Competitions.AnyAsync(c =>
            c.Id != excludeId &&
            c.Name == name && c.Date == date && c.PoolType == pool);
        if (dupKey)
            return $"Соревнование с таким названием, датой и бассейном уже есть ({name} / {date} / {WaterKinds.AdminLabel(course)})";

        // UNIQUE OrgCompId (nullable — null не конфликтует)
        if (input.OrgCompId is int org)
        {
            var dupOrg = await _db.Competitions.AnyAsync(c => c.Id != excludeId && c.OrgCompId == org);
            if (dupOrg)
                return $"OrgCompId={org} уже занят другим соревнованием";
        }

        return await ValidateRuleIdsAsync(input.PointRuleClubsId, input.PointRuleSwimmersId);
    }

    /// <summary>Правила должны существовать: FK RESTRICT иначе даст DbUpdateException/500.</summary>
    private async Task<string?> ValidateRuleIdsAsync(int? clubsRuleId, int? swimmersRuleId)
    {
        if (clubsRuleId is int cid && !await _db.PointRulesClubs.AnyAsync(r => r.Id == cid))
            return $"Правило клубных очков #{cid} не найдено";

        if (swimmersRuleId is int sid && !await _db.PointRulesSwimmers.AnyAsync(r => r.Id == sid))
            return $"Правило High Point #{sid} не найдено";

        return null;
    }

    // ── Привязка правил очков (Э4) ─────────────────────────────────────────────

    public async Task<IReadOnlyList<CompetitionRuleRowDto>> GetForRuleAssignmentAsync(
        int? year, string scope, bool onlyUnassigned)
    {
        // Дни, а не свёрнутые события: правило хранится у каждого дня отдельно, и в выборке
        // «без привязки» один непривязанный день события не должен прятаться за головой.
        var q = _db.Competitions.AsNoTracking().Where(c => !c.Name.StartsWith("SYNTH "));

        if (year is int y)
            q = q.Where(c => c.Date.EndsWith(y.ToString()));

        q = scope switch
        {
            "masters" => q.Where(c => c.IsMasters),
            "non-masters" => q.Where(c => !c.IsMasters),
            _ => q
        };

        if (onlyUnassigned)
            q = q.Where(c => c.PointRuleClubsId == null && c.PointRuleSwimmersId == null);

        var rows = await q
            .OrderByDescending(c => c.Date.Substring(6, 4))
            .ThenByDescending(c => c.Date.Substring(3, 2))
            .ThenByDescending(c => c.Date.Substring(0, 2))
            .ThenBy(c => c.Id)
            .Select(c => new CompetitionRuleRowDto
            {
                Id = c.Id,
                Name = c.Name,
                SubName = c.SubName,
                Date = c.Date,
                IsMasters = c.IsMasters,
                ClubsRuleVersion = c.PointRuleClubs != null ? c.PointRuleClubs.Version : null,
                SwimmersRuleVersion = c.PointRuleSwimmers != null ? c.PointRuleSwimmers.Version : null
            })
            .ToListAsync();

        return rows;
    }

    public async Task<CompetitionSaveResult> AssignRulesAsync(CompetitionRuleAssignmentDto assignment)
    {
        if (!assignment.SetClubs && !assignment.SetSwimmers)
            return CompetitionSaveResult.Fail("Не выбрано ни одно правило для простановки");

        var ids = assignment.CompetitionIds.Distinct().ToList();
        if (ids.Count == 0)
            return CompetitionSaveResult.Fail("Не выбрано ни одного соревнования");

        var error = await ValidateRuleIdsAsync(
            assignment.SetClubs ? assignment.ClubsRuleId : null,
            assignment.SetSwimmers ? assignment.SwimmersRuleId : null);
        if (error != null) return CompetitionSaveResult.Fail(error);

        var comps = await _db.Competitions.Where(c => ids.Contains(c.Id)).ToListAsync();
        var clubRuleChanged = new List<Competition>();
        foreach (var comp in comps)
        {
            if (assignment.SetClubs && comp.PointRuleClubsId != assignment.ClubsRuleId)
            {
                comp.PointRuleClubsId = assignment.ClubsRuleId;
                clubRuleChanged.Add(comp);
            }
            if (assignment.SetSwimmers) comp.PointRuleSwimmersId = assignment.SwimmersRuleId;
        }

        await _db.SaveChangesAsync();

        // Клубный зачёт материализован — смена привязки без пересчёта оставила бы очки
        // старого правила. Зачётная единица — событие целиком, поэтому пересчёт по разу
        // на событие, а не на каждый день. Очки пловцов не материализованы — им не нужно.
        if (clubRuleChanged.Count > 0 && _recalc is not null)
        {
            foreach (var unitId in clubRuleChanged
                .GroupBy(c => c.EventId ?? -c.Id)
                .Select(g => g.First().Id))
            {
                // Привязка уже сохранена — сбой пересчёта не должен отменять операцию.
                // Аварийный прогон: `dotnet run -- --rebuild-club-standings`.
                try { await _recalc.RecalculateCompetitionAsync(unitId); }
                catch (Exception) { /* лог не нужен: аварийный прогон закрывает случай */ }
            }
        }

        // Id в результате нет — это массовая операция; число изменённых строк отдаём через Id.
        return CompetitionSaveResult.Ok(comps.Count);
    }

    public async Task<CompetitionSaveResult> QuickUpdateAsync(CompetitionQuickEditDto input)
    {
        var target = await _db.Competitions.AsNoTracking()
            .Where(c => c.Id == input.CompetitionId)
            .Select(c => new { c.Id, c.EventId })
            .FirstOrDefaultAsync();
        if (target == null)
            return CompetitionSaveResult.Fail($"Соревнование #{input.CompetitionId} не найдено");

        // Регламент у многодневного события один → правим все дни, а не только «голову».
        var dayIds = target.EventId is int ev
            ? await GetEventDayIdsAsync(ev)
            : [target.Id];

        var changed = 0;
        foreach (var id in dayIds)
        {
            // Идём через полноценный UpdateAsync: он тянет за собой валидацию уникальности,
            // синк категорий, пересчёт объединённых мест при смене Combine и сброс кэша.
            // Имя/дата/страна/OrgCompId у дней разные — забираем текущие значения дня.
            var current = await GetByIdAsync(id);
            if (current == null) continue;

            var result = await UpdateAsync(id, new CompetitionInputDto
            {
                Name = current.Name,
                SubName = current.SubName,
                Date = current.Date,
                Country = current.Country,
                OrgCompId = current.OrgCompId,
                PoolType = input.PoolType,
                IsAward = input.IsAward,
                IsChampionship = input.IsChampionship,
                // Промежуточные — факт данных дня, а не регламента события: быстрая правка их не трогает.
                HasSplits = current.HasSplits,
                LogligHasSplits = current.LogligHasSplits,
                ShowCombineAllResults = input.ShowCombineAllResults,
                CategoryKeys = input.CategoryKeys,
                PointRuleClubsId = input.PointRuleClubsId,
                PointRuleSwimmersId = input.PointRuleSwimmersId,
                ClubPointsDisabled = input.ClubPointsDisabled,
                // Быстрая правка этого поля не показывает — значит обязана его СОХРАНИТЬ: раньше
                // ручная роль зачёта (в т.ч. единственный тогда признак моря) молча обнулялась
                // первой же правкой из списка.
                StandingKindOverride = current.StandingKindOverride
            });
            // Первая же ошибка — наружу: молча применить «половину дней» хуже, чем сказать.
            if (!result.Success) return result;
            changed++;
        }

        return CompetitionSaveResult.Ok(changed);
    }

    public async Task<IReadOnlyList<int>> GetEventDayIdsAsync(int eventId) =>
        await _db.Competitions.AsNoTracking()
            .Where(c => c.EventId == eventId)
            .OrderBy(c => c.DayNumber)
            .Select(c => c.Id)
            .ToListAsync();

    public async Task<CompetitionSaveResult> SetPartialResultsAcceptedAsync(int id, bool accepted)
    {
        var comp = await _db.Competitions.FindAsync(id);
        if (comp == null) return CompetitionSaveResult.Fail($"Соревнование #{id} не найдено");
        if (comp.PartialResults == null)
            return await SetMissingDaysAcceptedAsync(comp, accepted);

        var state = PartialResultsState.Of(comp);
        var next = accepted ? PartialResultsRule.Accept(state, DateTime.UtcNow) : PartialResultsRule.Unaccept(state);
        next.WriteTo(comp);
        // Сохранение через трекер: перехватчик сам сбросит кэш витрины (строка Competitions) —
        // чип «Partial results» пропадёт/вернётся без ручного сброса.
        return await SaveAsync(comp);
    }

    /// <summary>
    /// «Затянуто меньше дней, чем по сайту — принять как есть» (решение Влада 23.11.2026), без
    /// миграции: принятие — <c>PartialResultsAcceptedAt</c> у дня при пустой отметке. Все прочие
    /// читатели смотрят AcceptedAt только вместе с отметкой (витрина, «Требует внимания», частичный
    /// индекс), поэтому для них ничего не меняется. Вернуть — снять принятие у всех дней события.
    /// </summary>
    private async Task<CompetitionSaveResult> SetMissingDaysAcceptedAsync(Competition comp, bool accepted)
    {
        var days = await LoadSiteDaysAsync(comp);
        if (accepted)
        {
            if (!CompetitionRowStateRules.ShortOfSiteDays(days.DbDays, days.SiteDays))
                return CompetitionSaveResult.Fail("Отметки «результаты неполные» нет и дней в базе не меньше, чем по сайту, — принимать нечего.");
            comp.PartialResultsAcceptedAt = DateTime.UtcNow;
            return await SaveAsync(comp);
        }

        List<Competition> accepted0 = comp.EventId is int eid
            ? await _db.Competitions.Where(x => x.EventId == eid && x.PartialResults == null && x.PartialResultsAcceptedAt != null).ToListAsync()
            : comp.PartialResultsAcceptedAt != null ? [comp] : [];
        foreach (var d in accepted0) d.PartialResultsAcceptedAt = null;
        await _db.SaveChangesAsync();
        return CompetitionSaveResult.Ok(comp.Id);
    }

    /// <summary>
    /// Дни соревнования против диапазона сайта: разных дат в базе (у дня события — у всего события),
    /// дней по сайту (строка «Входящих» по OrgCompId любого дня; null — не найдена) и когда принято
    /// «затянуто меньше дней» (AcceptedAt при пустой отметке у любого дня).
    /// </summary>
    private async Task<(int DbDays, int? SiteDays, DateTime? AcceptedAt)> LoadSiteDaysAsync(Competition c)
    {
        var days = c.EventId is int eid
            ? await _db.Competitions.AsNoTracking().Where(x => x.EventId == eid)
                .Select(x => new { x.Date, x.OrgCompId, x.PartialResults, x.PartialResultsAcceptedAt }).ToListAsync()
            : [new { c.Date, c.OrgCompId, c.PartialResults, c.PartialResultsAcceptedAt }];
        var dbDays = days.Select(d => d.Date).Where(d => !string.IsNullOrEmpty(d)).Distinct().Count();
        var orgs = days.Where(d => d.OrgCompId != null).Select(d => d.OrgCompId!.Value).Distinct().ToList();
        var site = orgs.Count == 0 ? null : await _db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => orgs.Contains(d.OrgCompId)).OrderBy(d => d.Id)
            .Select(d => new { d.DateStart, d.DateEnd }).FirstOrDefaultAsync();
        int? siteDays = site != null && site.DateEnd.Date >= site.DateStart.Date
            ? (site.DateEnd.Date - site.DateStart.Date).Days + 1 : null;
        var acceptedAt = days.Where(d => d.PartialResults == null).Max(d => d.PartialResultsAcceptedAt);
        return (dbDays, siteDays, acceptedAt);
    }
}
