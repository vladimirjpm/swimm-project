using System.Globalization;
using Swimm.Domain;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;

namespace Swimm.Infrastructure.Repositories;

public partial class ResultRepository : IResultRepository
{
    // Read-only контекст (swimm_ro, SELECT-only роль) — публичный read-путь не имеет
    // привилегий записи на уровне БД.
    private readonly SwimmReadDbContext _db;
    private readonly ICacheService _cache;
    // null допустим: так репозиторий конструируют изолированные тесты, которым рекорды
    // не нужны. В приложении настройка приходит из DI, и ось берётся из /Admin/Settings.
    private readonly ISettingsService? _settings;

    private static readonly TimeSpan StaticHintsTtl  = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DynamicHintsTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ResultsTtl       = TimeSpan.FromMinutes(2);

    public ResultRepository(SwimmReadDbContext db, ICacheService cache, ISettingsService? settings = null)
    {
        _db       = db;
        _cache    = cache;
        _settings = settings;
    }

    public async Task<(List<ResultDto> Items, bool HasMore, int Total)> GetPagedAsync(ResultFilter filter, int page, int pageSize)
    {
        pageSize = Math.Min(pageSize, 500);
        // GetOrCreate: страницу зовут и ВНЕ сборки CachedJson (/api/results), и только своя
        // сборка даёт ей метки её таблиц (К3, docs/plans/cache-tags-plan.md).
        var cached = await _cache.GetOrCreateAsync(ResultsCacheKey(filter, page, pageSize),
            () => LoadPageAsync(filter, page, pageSize), ResultsTtl);
        return (cached.Items, cached.HasMore, cached.Total);
    }

    private async Task<CachedResultsPage> LoadPageAsync(ResultFilter filter, int page, int pageSize)
    {
        var query = await BuildFilteredQueryAsync(filter);
        if (query is null)
            return new CachedResultsPage([], false, 0);

        // Total — отдельный кэш-ключ БЕЗ page/pageSize: листание страниц не пересчитывает COUNT.
        // Вложенная запись: её метки наследует и страница.
        var total = (await _cache.GetOrCreateAsync($"results-total:{FilterCacheKey(filter)}",
            async () => new CachedCount(await query.CountAsync()), ResultsTtl)).Value;

        var items = await query
            .OrderByDescending(r => r.CompetitionDate)
            .ThenBy(r => r.Position)
            // Id — стабильный tie-breaker: (дата, позиция) массово неуникальны (одно место в
            // каждой возрастной группе каждого стиля), и без него OFFSET-пагинация Postgres
            // дублирует строки на стыках страниц и молча теряет другие (замер 2026-07-20 на
            // событии 5: 198 дублей из 1670 строк).
            .ThenBy(r => r.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ResultMapping.ToDto)
            .ToListAsync();

        if (items.Count > 0)
        {
            var rules = new ResultPointRules(await LoadClubRulesAsync(), await HomeCountry.IdAsync(_db.Countries));
            await ApplyClubPointsAsync(items, rules);
            await ApplyAgeBandsAsync(items, rules);
        }
        // Вложенная запись на соревнование: её метки наследует и страница.
        await ApplyRecordMarksAsync(items, filter);

        // hasMore — из total; расхождение возможно только в пределах TTL кэша (2 мин), как и раньше.
        var hasMore = (page - 1) * pageSize + items.Count < total;

        return new CachedResultsPage(items, hasMore, total);
    }

    /// <summary>
    /// Страница результатов в кэше. Record, а не кортеж: у <c>ValueTuple</c> только поля, и
    /// System.Text.Json пишет его как <c>{}</c> — в Redis страница молча стала бы пустой
    /// (docs/plans/cache-tags-plan.md §4-2).
    /// </summary>
    private sealed record CachedResultsPage(List<ResultDto> Items, bool HasMore, int Total);

    /// <summary>COUNT фильтра в кэше. Record, а не <c>int?</c>: GetOrCreate работает со ссылочными значениями.</summary>
    private sealed record CachedCount(int Value);

    /// <summary>
    /// Применяет весь фильтр к запросу результатов (включая разрешение <c>Latest</c> —
    /// потому и async). Возвращает <c>null</c>, если <c>Latest</c> запрошен, а данных нет
    /// (вызывающий отдаёт пустой ответ). Единая точка фильтрации для paged и агрегатов —
    /// чтобы семантика фильтров не разъезжалась между эндпоинтами.
    /// </summary>
    private async Task<IQueryable<Domain.Entities.ResultRecord>?> BuildFilteredQueryAsync(ResultFilter filter)
    {
        var query = _db.Results.AsNoTracking().AsQueryable();

        // "Последнее" соревнование: берём соревнование самого свежего результата;
        // если это день многодневного события — фильтруем по всему событию.
        if (filter.Latest)
        {
            var latest = await _db.Results.AsNoTracking()
                .OrderByDescending(r => r.CompetitionDate)
                .ThenByDescending(r => r.CompetitionId)
                .Select(r => new { r.CompetitionId, r.Competition.EventId })
                .FirstOrDefaultAsync();

            if (latest is null)
                return null;

            if (latest.EventId.HasValue)
                query = query.Where(r => r.Competition.EventId == latest.EventId.Value);
            else
                query = query.Where(r => r.CompetitionId == latest.CompetitionId);
        }

        // Стиль фильтруем по StyleId, а НЕ по Style.Name через JOIN: JOIN мешает планировщику
        // взять композитные индексы (StyleId,Distance,Gender,CompDate) и (CompetitionId,StyleId,
        // Distance,Gender) — на 3М это разница LIMIT 34→4 мс, COUNT 86→4 мс (под конкуренцией
        // именно JOIN-версия давала обрыв p95 ~14с, см. server/loadtest/full-scan-smoke.js).
        // Styles — 8 строк, карта Name→Id кэшируется. Неизвестный стиль → заведомо пустой набор.
        if (!string.IsNullOrWhiteSpace(filter.StyleName))
        {
            // Список (а не один id) сохраняет старую семантику Style.Name==x даже при дублях имени
            // (в реальной БД Name уникален → 1 элемент → Postgres сводит IN(x) к равенству, индекс
            // работает; пустой список → заведомо пустой набор).
            var styleIds = await ResolveStyleIdsAsync(filter.StyleName);
            query = styleIds.Length > 0
                ? query.Where(r => styleIds.Contains(r.StyleId))
                : query.Where(r => false);
        }

        if (!string.IsNullOrWhiteSpace(filter.Distance))
            query = query.Where(r => r.Distance == filter.Distance);

        if (!string.IsNullOrWhiteSpace(filter.Gender))
            query = query.Where(r => r.Gender == filter.Gender);

        if (!string.IsNullOrWhiteSpace(filter.PoolType))
            query = query.Where(r => (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType) == filter.PoolType);

        // Своя страна = ISR или страна не задана (CountryScope): почти все израильские дни без страны.
        query = query.InCountry(CountryScope.KeyOrAll(filter.Country));

        if (filter.DateFrom.HasValue)
            query = query.Where(r => r.CompetitionDate >= filter.DateFrom.Value);

        if (filter.DateTo.HasValue)
            query = query.Where(r => r.CompetitionDate <= filter.DateTo.Value);

        if (filter.EventId.HasValue)
        {
            var eventCompIds = await ResolveEventCompetitionIdsAsync(filter.EventId.Value);
            query = eventCompIds.Length > 0
                ? query.Where(r => eventCompIds.Contains(r.CompetitionId))
                : query.Where(r => false);
        }

        if (filter.CompetitionId.HasValue)
            query = query.Where(r => r.CompetitionId == filter.CompetitionId.Value);

        if (!string.IsNullOrWhiteSpace(filter.Competition))
            query = query.Where(r => r.Competition.Name.StartsWith(filter.Competition));

        if (!string.IsNullOrWhiteSpace(filter.Name))
            query = query.Where(r =>
                r.Swimmer.LastName.StartsWith(filter.Name) ||
                r.Swimmer.FirstName.StartsWith(filter.Name) ||
                r.Swimmer.LastNameEn.StartsWith(filter.Name) ||
                r.Swimmer.FirstNameEn.StartsWith(filter.Name));

        if (!string.IsNullOrWhiteSpace(filter.Club))
            // Клуб — и текущим, и напечатанным названием (Р97): строка протокола показывает
            // прежнее название, сводка клубов соревнования ключуется им же.
            query = query.Where(r => r.Club.Name.StartsWith(filter.Club) || r.Club.NameEn.StartsWith(filter.Club)
                || (r.ClubName != null && (r.ClubName.Name.StartsWith(filter.Club) || r.ClubName.NameEn.StartsWith(filter.Club))));

        if (filter.SwimmerIds is { Count: > 0 })
            query = query.Where(r => filter.SwimmerIds.Contains(r.SwimmerId));

        /* Параметры paged-режима (контракт docs/tasks/phase3-paged-results-contract.md) */

        // Клиентский фильтр Age — годы рождения, не возраст.
        if (filter.BirthYearFrom.HasValue)
            query = query.Where(r => r.Swimmer.BirthYear >= filter.BirthYearFrom.Value);

        if (filter.BirthYearTo.HasValue)
            query = query.Where(r => r.Swimmer.BirthYear <= filter.BirthYearTo.Value);

        if (!string.IsNullOrWhiteSpace(filter.AgeGroup))
            query = query.Where(r => r.AgeGroup == filter.AgeGroup);

        // Семантика мест — зеркало клиентского baseFilteredResults (паритет full/paged):
        // top (KeepUnranked=true) оставляет строки без места (DSQ/DNS), podium — исключает.
        if (filter.PositionMax.HasValue)
        {
            var max = filter.PositionMax.Value;
            query = filter.PositionKeepUnranked
                ? query.Where(r => r.Position == null || r.Position <= max)
                : query.Where(r => r.Position != null && r.Position <= max);
        }

        if (filter.EventDate.HasValue)
            query = query.Where(r => r.CompetitionDate == filter.EventDate.Value);

        return query;
    }

    /// <summary>Name→Id(ы) стиля из кэша (Styles — крошечный справочник, TTL 10 мин); пусто — нет
    /// такого. Матч точный, как раньше сравнение <c>Style.Name == filter.StyleName</c>. Возвращает
    /// список на случай неуникальных имён (в проде Name уникален — обычно 1 элемент).</summary>
    private async Task<int[]> ResolveStyleIdsAsync(string styleName)
    {
        var map = await _cache.GetOrCreateAsync("styles:name-to-ids", async () =>
            (await _db.Styles.AsNoTracking().Select(s => new { s.Name, s.Id }).ToListAsync())
                .GroupBy(s => s.Name)
                .ToDictionary(g => g.Key, g => g.Select(s => s.Id).ToArray()),
            TimeSpan.FromMinutes(10));
        return map.TryGetValue(styleName, out var ids) ? ids : [];
    }

    /// <summary>EventId → его CompetitionId(ы) из кэша (TTL 10 мин). Пусто — событие без
    /// соревнований или несуществующий id. Резолвим в Id, чтобы фильтр по Results шёл по
    /// композитному индексу (CompetitionId,...), а не через JOIN на Competition.EventId —
    /// последнее на большом объёме заставляет планировщик сканировать всю таблицу.</summary>
    private async Task<int[]> ResolveEventCompetitionIdsAsync(int eventId)
    {
        return await _cache.GetOrCreateAsync($"event-competitions:{eventId}", () =>
            _db.Competitions.AsNoTracking()
                .Where(c => c.EventId == eventId)
                .Select(c => c.Id)
                .ToArrayAsync(),
            TimeSpan.FromMinutes(10));
    }

    // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц сама
    // (К3, docs/plans/cache-tags-plan.md). Обзор соревнования зовёт её же — метки наследует.
    public Task<IReadOnlyList<ClubSummaryDto>> GetClubSummaryAsync(ResultFilter filter) =>
        _cache.GetOrCreateAsync($"club-summary:{FilterCacheKey(filter)}",
            () => LoadClubSummaryAsync(filter), ResultsTtl);

    private async Task<IReadOnlyList<ClubSummaryDto>> LoadClubSummaryAsync(ResultFilter filter)
    {
        var query = await BuildFilteredQueryAsync(filter);
        if (query is null)
            return [];

        // Минимальная проекция для агрегации в памяти (клубов и заплывов в одном источнике мало).
        // Псевдоклубы (страна/сборная вместо клуба, Maccabiah) в клубный зачёт не входят.
        // Страна соревнования для подбора правила очков: не задана — своя (HomeCountry).
        var homeCountryId = await HomeCountry.IdAsync(_db.Countries);
        var rows = await query
            .Where(r => !r.Club.IsPseudo)
            .Select(r => new ClubSummaryRow
            {
                Id = r.Id,
                CompetitionId = r.CompetitionId,
                ClubId = r.ClubId,
                // Как напечатано (Р97): зачёт соревнования — экран протокола.
                ClubName = r.ClubName != null ? r.ClubName.Name : r.Club.Name,
                ClubNameEn = r.ClubName != null ? r.ClubName.NameEn : r.Club.NameEn,
                ClubNow = r.ClubName != null ? r.Club.Name : null,
                RelayTeamName = r.Relay != null ? r.Relay.TeamName : null,
                SwimmerId = r.SwimmerId,
                // Место prelim-заплыва — ранжир сессии, не награда: медали и клубные очки
                // дают за финал (у бугрим протокол печатает места и в предварительных).
                // Общий финал «כללי» (Round=final-open) тоже не зачётный: единица зачёта —
                // возрастная ступень, там пловец очки и получает (Р43).
                Position = r.HeatType == "prelim" || r.HeatType == "extra" || r.Round == ResultRounds.FinalOpen
                    ? null : r.Position,
                CombinedPlace = r.CombinedPlace,
                ShowCombine = r.Competition.ShowCombineAllResults,
                TimeFail = r.TimeFail,
                SeriesPoints = r.SeriesPoints,
                IsRelay = r.RelayId != null,
                RelayId = r.RelayId,
                EventCategory = r.EventCategory,
                BirthYear = r.Swimmer.BirthYear,
                IsMasters = r.Competition.IsMasters,
                RuleId = r.Competition.PointRuleClubsId,
                CountryId = r.Competition.CountryId ?? homeCountryId,
                CompetitionDate = r.CompetitionDate
            })
            .ToListAsync();

        // Правила очков грузим целиком (их единицы), применяем в памяти — как в сезонном зачёте.
        var rules = await LoadClubRulesAsync();
        // Контекстные очки — по ВСЕМ строкам выборки, до среза по возрасту: правило «по заплыву
        // целиком» платит по всему заплыву, и категория его очки не пересчитывает.
        var contextPoints = await LoadContextClubPointsAsync(rules, rows, homeCountryId);

        // Срез по возрастной категории (?ageBand=): строки отбираются ДО подсчёта, места и очки
        // строк те же, что в общем зачёте, — сумма категорий равна общему зачёту.
        if (!string.IsNullOrWhiteSpace(filter.AgeBand))
            rows = await FilterRowsByAgeBandAsync(rows, rules, filter.AgeBand.Trim());

        var summary = BuildClubSummary(rows, rules, contextPoints, filter.Combined);
        await ApplyFormerClubNamesAsync(summary);
        return summary;
    }

    /// <summary>
    /// Строка клубного зачёта: минимальная проекция. Класс с init-свойствами, а не анонимный тип:
    /// её же Overview собирает в памяти из своих общих строк (ResultRepository.OverviewData.cs).
    /// </summary>
    private sealed class ClubSummaryRow
    {
        public long Id { get; init; }
        public int CompetitionId { get; init; }
        public int ClubId { get; init; }
        public string? ClubName { get; init; }
        public string? ClubNameEn { get; init; }
        public string? ClubNow { get; init; }
        public string? RelayTeamName { get; init; }
        public int SwimmerId { get; init; }
        /// <summary>Протокольное место без незачётных раундов (prelim/extra/final-open).</summary>
        public int? Position { get; init; }
        public int? CombinedPlace { get; init; }
        public bool ShowCombine { get; init; }
        public bool TimeFail { get; init; }
        /// <summary>Очки пловца, напечатанные в протоколе, — зачёт без правила (PointRulesClubsScoring).</summary>
        public decimal? SeriesPoints { get; init; }
        public bool IsRelay { get; init; }
        /// <summary>Эстафета строки — по её ногам считается возрастная категория (старший).</summary>
        public int? RelayId { get; init; }
        /// <summary>Категория из протокола — возрастная группа у зачёта «сумма очков пловцов».</summary>
        public string? EventCategory { get; init; }
        /// <summary>Год рождения владельца строки; 0 — неизвестен.</summary>
        public int BirthYear { get; init; }
        public bool IsMasters { get; init; }
        public int? RuleId { get; init; }
        /// <summary>Действующая страна соревнования (не задана — своя) — для подбора правила очков.</summary>
        public int? CountryId { get; init; }
        public DateTime CompetitionDate { get; init; }
    }

    private Task<List<PointRuleClubs>> LoadClubRulesAsync() =>
        _db.PointRulesClubs.AsNoTracking()
            .Include(r => r.Entries)
            .ToListAsync();

    /// <summary>
    /// Правило «по заплыву целиком» (схема Красного моря): очки зависят от всех участников
    /// заплыва, а не от отфильтрованной выборки, — их считает ContextClubPoints по
    /// соревнованию целиком. Объединённых мест у такого правила нет: зачёт по протоколу.
    /// Результат — по Id строки, поэтому один на любые подвыборки тех же соревнований (по полу).
    /// </summary>
    private Task<IReadOnlyDictionary<long, int>> LoadContextClubPointsAsync(
        IReadOnlyCollection<PointRuleClubs> rules, IEnumerable<ClubSummaryRow> rows, int? homeCountryId) =>
        ContextClubPoints.LoadAsync(_db.Results, rules,
            ContextClubPoints.CompetitionsNeedingContext(rules, rows
                .Select(r => (r.CompetitionId, r.RuleId, r.IsMasters, DateOnly.FromDateTime(r.CompetitionDate), r.CountryId))
                .Distinct()), homeCountryId);

    /// <summary>Клубный зачёт по строкам — без обращений к базе (кроме прежних названий, их отдельно).</summary>
    private static List<ClubSummaryDto> BuildClubSummary(
        IReadOnlyCollection<ClubSummaryRow> rows, IReadOnlyCollection<PointRuleClubs> rules,
        IReadOnlyDictionary<long, int> contextPoints, bool combined)
    {
        // Агрегация и ранжирование — в общем ClubStandingCalculator (Application/Mapping):
        // тот же алгоритм считает материализованный зачёт страницы клуба. Здесь остаётся
        // только то, что зависит от Infrastructure: правило очков и выбор места.
        var scoring = ScoreClubRows(rows, rules, contextPoints, combined).Select(x => x.Scoring).ToList();
        return SummarizeClubRows(rows, scoring);
    }

    /// <summary>
    /// Очки и место каждой строки зачёта (строки без клуба пропускаются). Отдельно от сборки,
    /// чтобы список возрастных категорий с очками (overview, кнопки таба Clubs) брал ровно те
    /// же очки, что и зачёт.
    /// </summary>
    private static List<(ClubSummaryRow Row, ClubScoringRow Scoring)> ScoreClubRows(
        IReadOnlyCollection<ClubSummaryRow> rows, IReadOnlyCollection<PointRuleClubs> rules,
        IReadOnlyDictionary<long, int> contextPoints, bool combined)
    {
        var scoring = new List<(ClubSummaryRow, ClubScoringRow)>(rows.Count);
        foreach (var r in rows)
        {
            // Ключ клуба — как в клиентском getClubsSummary: club → relay_team_name → club_en.
            var club = FirstNonEmpty(r.ClubName, r.RelayTeamName, r.ClubNameEn);
            if (club is null) continue;

            // Правило: привязка соревнования важнее подбора по дате (см. CompetitionRuleResolver).
            // Эстафетный множитель берётся из правила (был хардкод *2).
            // TimeFail (DSQ/незачтённое время) очков НЕ приносит — как в сезонном зачёте групп
            // и как считаются медали. Раньше здесь стояло timeFail: false ради паритета с
            // клиентским getPoints, и один и тот же заплыв давал клубу очки на странице
            // соревнования, но не давал в сезонном зачёте (план §7.6).
            var rule = CompetitionRuleResolver.Resolve(
                rules, r.RuleId, r.IsMasters, DateOnly.FromDateTime(r.CompetitionDate), r.CountryId);

            // Соревнование объявлено объединённым → зачёт идёт по объединённому месту
            // дисциплины (по всему событию), а не по месту внутри своего заплыва/дня.
            // Раньше здесь всегда стояло протокольное Position, из-за чего Overview
            // на combine-all соревнованиях показывал очки не той системы (план Э2).
            var contextual = PointRulesClubsScoring.NeedsContext(rule);
            var place = contextual ? r.Position : EffectivePlace(combined && r.ShowCombine, r.Position, r.CombinedPlace);
            var points = contextual
                ? contextPoints.GetValueOrDefault(r.Id)
                : PointRulesClubsScoring.RelayPointsFor(rule, place, r.TimeFail, r.IsRelay, r.SeriesPoints);

            scoring.Add((r, new ClubScoringRow(
                ClubId: r.ClubId, ClubKey: club, SwimmerId: r.SwimmerId,
                Place: place, IsRelay: r.IsRelay, Points: points,
                MedalScore: PointRulesClubsScoring.MedalScoreFor(rule, place, r.TimeFail))));
        }

        return scoring;
    }

    private static List<ClubSummaryDto> SummarizeClubRows(
        IReadOnlyCollection<ClubSummaryRow> rows, List<ClubScoringRow> scoring)
    {
        var summary = ClubStandingCalculator.Build(scoring)
            .Select(c => new ClubSummaryDto
            {
                Club = c.ClubKey,
                ClubId = c.ClubId,
                Points = c.Points,
                SwimmerCount = c.SwimmerCount,
                SuccessfulCount = c.ScoringSwims,
                Gold = c.Gold,
                Silver = c.Silver,
                Bronze = c.Bronze
            })
            .ToList();

        // Текущее название у строки, напечатанной под прежним (Р97): «now: …» в зачёте и подпись
        // фильтра клуба. Ключ — то же имя, что у ClubStandingCalculator (club → команда → EN).
        var nowByKey = rows
            .Where(r => r.ClubNow != null)
            .GroupBy(r => FirstNonEmpty(r.ClubName, r.RelayTeamName, r.ClubNameEn) ?? "")
            .ToDictionary(g => g.Key, g => g.First().ClubNow);
        foreach (var s in summary)
            if (nowByKey.TryGetValue(s.Club, out var now) && now != s.Club) s.ClubNow = now;

        return summary;
    }

    /// <summary>
    /// Прежние названия (Н7): поиск в фильтре клуба находит клуб и по старому названию —
    /// протокол 2024/25 напечатан под «הפועל …», а строка фильтра уже под текущим именем.
    /// Один запрос на все переданные зачёты (Overview отдаёт три: общий, ♂, ♀).
    /// </summary>
    private async Task ApplyFormerClubNamesAsync(params IReadOnlyList<ClubSummaryDto>[] summaries)
    {
        var clubIds = summaries.SelectMany(s => s).Select(s => s.ClubId).Where(id => id > 0).Distinct().ToList();
        if (clubIds.Count == 0) return;

        var former = (await _db.ClubNames.AsNoTracking()
                .Where(n => clubIds.Contains(n.ClubId) && n.Kind == ClubNameKinds.Former)
                .Select(n => new { n.ClubId, n.Name, n.NameEn })
                .ToListAsync())
            .GroupBy(n => n.ClubId)
            .ToDictionary(g => g.Key, g => g
                .SelectMany(n => new[] { n.Name, n.NameEn })
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct()
                .ToList());
        foreach (var s in summaries.SelectMany(s => s))
            if (former.TryGetValue(s.ClubId, out var names)) s.FormerNames = names;
    }

    /// <summary>
    /// Место, по которому идёт зачёт. Объединённое место дисциплины по всему событию берётся,
    /// когда включён тоггл «Combine All Results» И соревнование это поддерживает; иначе —
    /// протокольное. Overview обязан следовать за тогглом, иначе его цифры расходятся с
    /// таблицей результатов на том же экране.
    /// Фоллбек на протокольное, если объединённое ещё не рассчитано: приблизительный зачёт
    /// лучше внезапно обнулившегося (пересчёт — dotnet run -- --recalc-combined).
    /// </summary>
    private static int? EffectivePlace(bool showCombineAllResults, int? position, int? combinedPlace)
        => showCombineAllResults ? combinedPlace ?? position : position;

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        return null;
    }

    public async Task<ResultDto?> GetByIdAsync(long id)
    {
        return await _db.Results.AsNoTracking()
            .Where(r => r.Id == id)
            .Select(ResultMapping.ToDto)
            .FirstOrDefaultAsync();
    }

    public async Task<string[]> GetFilterHintsAsync(string field, string? q, int limit)
    {
        limit = Math.Min(limit, 50);
        var prefix = (q ?? "").Trim();
        var key = $"hints:{field}:{prefix}";

        var ttl = field is "style" or "distance" ? StaticHintsTtl : DynamicHintsTtl;

        // GetOrCreate: метки своих таблиц запись получает сама (К3). Пустую выдачу не кэшируем,
        // как и раньше, — фабрика отдаёт null, и в кэш он не ложится.
        return await _cache.GetOrCreateAsync<string[]?>(key, LoadAsync, ttl) ?? [];

        async Task<string[]?> LoadAsync()
        {
            var hints = field switch
            {
                "style" => await _db.Styles
                    .OrderBy(s => s.Name)
                    .Select(s => s.Name)
                    .ToArrayAsync(),

                "distance" => await _db.Results
                    .Select(r => r.Distance)
                    .Distinct()
                    .OrderBy(d => d.Length)
                    .ThenBy(d => d)
                    .ToArrayAsync(),

                "club" => await _db.Clubs
                    .Where(c => c.MergedIntoId == null)   // склеенные в подсказки фильтра не идут
                    // …а прежнее название клуба (ClubNames, план swimmer-club-change §5, Н7) подсказывает
                    // его ТЕКУЩЕЕ имя: ищут «הפועל עירוני הוד השרון» — находят Aluma.
                    .Where(c => prefix.Length == 0 || c.Name.StartsWith(prefix) || c.NameEn.StartsWith(prefix)
                        || _db.ClubNames.Any(n => n.ClubId == c.Id && (n.Name.StartsWith(prefix) || n.NameEn.StartsWith(prefix))))
                    .Select(c => c.Name)
                    .Where(n => n.Length > 0)
                    .Distinct()
                    .OrderBy(n => n)
                    .Take(limit)
                    .ToArrayAsync(),

                "competition" => await _db.Competitions
                    .Where(c => prefix.Length == 0 || c.Name.StartsWith(prefix))
                    .Select(c => c.Name)
                    .Where(n => n.Length > 0)
                    .Distinct()
                    .OrderBy(n => n)
                    .Take(limit)
                    .ToArrayAsync(),

                "name" when prefix.Length > 0 => await _db.Swimmers
                    .Where(s => s.LastName.StartsWith(prefix))
                    .Select(s => s.LastName)
                    .Union(_db.Swimmers.Where(s => s.FirstName.StartsWith(prefix)).Select(s => s.FirstName))
                    .Where(n => n.Length > 0)
                    .OrderBy(n => n)
                    .Take(limit)
                    .ToArrayAsync(),

                _ => []
            };

            return hints.Length > 0 ? hints : null;
        }
    }

    private static string FilterCacheKey(ResultFilter f) =>
        $"{f.StyleName}:{f.Distance}:{f.Gender}:{f.PoolType}:{f.Country}" +
        $":{f.DateFrom:yyyyMMdd}:{f.DateTo:yyyyMMdd}:{f.Competition}:{f.EventId}:{f.CompetitionId}:{f.Latest}:{f.Name}:{f.Club}" +
        $":{f.BirthYearFrom}:{f.BirthYearTo}:{f.AgeGroup}:{f.PositionMax}:{f.PositionKeepUnranked}:{f.EventDate:yyyyMMdd}" +
        $":{(f.SwimmerIds is { Count: > 0 } ids ? string.Join(",", ids.OrderBy(x => x)) : "")}" +
        // Combined меняет сами цифры агрегатов — без него включённый и выключенный тоггл
        // делили бы один кэш и отдавали одинаковый ответ. AgeBand — срез клубного зачёта.
        $":{f.Combined}:{f.AgeBand}";

    private static string ResultsCacheKey(ResultFilter f, int page, int pageSize) =>
        $"results:{FilterCacheKey(f)}:{page}:{pageSize}";

    public Task<IReadOnlyList<CompetitionSourceDto>> GetSourcesAsync(string? country = null)
    {
        // Нормализация как в GetStandardsAsync (RecordRepository): trim + upper, пусто — без фильтра.
        var countryKey = CountryScope.KeyOrAll(country);
        // GetOrCreate: метки своих таблиц запись получает сама (К3).
        return _cache.GetOrCreateAsync($"competition-sources:{countryKey ?? "all"}",
            () => LoadSourcesAsync(countryKey), TimeSpan.FromMinutes(5));
    }

    private async Task<IReadOnlyList<CompetitionSourceDto>> LoadSourcesAsync(string? countryKey)
    {
        // Многодневные события — сворачиваем в одну запись, агрегируя по дням.
        // Флаги по дням: masters/award — у ЛЮБОГО дня; show_combine — у ВСЕХ дней
        // (как !Any(!combine), чтобы EF надёжно транслировал в SQL). Пустые события пропускаем.
        var events = await _db.CompetitionEvents
            .AsNoTracking()
            .Where(e => _db.Competitions.Any(c => c.EventId == e.Id))
            .Select(e => new
            {
                e.Id,
                e.Name,
                e.StartDate,
                e.EndDate,
                DayCount = _db.Competitions.Count(c => c.EventId == e.Id),
                PoolType = _db.Competitions.Where(c => c.EventId == e.Id).Select(c => (c.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : c.PoolType)).FirstOrDefault(),
                IsMasters = _db.Competitions.Any(c => c.EventId == e.Id && c.IsMasters),
                IsAward = _db.Competitions.Any(c => c.EventId == e.Id && c.IsAward),
                // Чемпионат — если помечен хотя бы один день события.
                IsChampionship = _db.Competitions.Any(c => c.EventId == e.Id && c.IsChampionship),
                ShowCombine = !_db.Competitions.Any(c => c.EventId == e.Id && !c.ShowCombineAllResults),
                ResultCount = _db.Results.Count(r => r.Competition.EventId == e.Id),
                DayDates = _db.Competitions.Where(c => c.EventId == e.Id).Select(c => c.Date).ToList(),
                Days = _db.Competitions.Where(c => c.EventId == e.Id)
                    .Select(c => new { c.Id, c.DayNumber, c.Date }).ToList(),
                // Страны всех дней (alpha-3 коды) — фильтр по country применяем ниже, в памяти (Any).
                DayCountries = _db.Competitions.Where(c => c.EventId == e.Id)
                    .Select(c => c.Country != null ? c.Country.CountryCode : "").ToList()
            })
            .ToListAsync();

        // Однодневные соревнования (без события).
        var singles = await _db.Competitions
            .AsNoTracking()
            .Where(c => c.EventId == null)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.Date,
                PoolType = (c.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : c.PoolType),
                c.IsMasters,
                c.IsAward,
                c.IsChampionship,
                c.ShowCombineAllResults,
                Country = c.Country != null ? c.Country.CountryCode : "",
                ResultCount = _db.Results.Count(r => r.CompetitionId == c.Id)
            })
            .ToListAsync();

        // «Результаты неполные» (Р114): только видимые отметки (стоит и не принята как есть) —
        // обычно их единицы, поэтому отдельным запросом, а не подзапросом в каждую строку.
        var partialDays = await _db.Competitions.AsNoTracking()
            .WherePartialShown()
            .Select(c => new { c.Id, c.EventId, c.DayNumber, c.PartialResultsEn })
            .ToListAsync();
        var partialByCompetition = partialDays.ToDictionary(p => p.Id, p => p.PartialResultsEn);
        var partialByEvent = partialDays.Where(p => p.EventId != null)
            .GroupBy(p => p.EventId!.Value)
            .ToDictionary(g => g.Key, g => PartialResultsRule.CombineDays(g.Select(p => (p.DayNumber, p.PartialResultsEn))));

        // Значок серии турнира (docs/plans/series-emblem-plan.md) — плитка шапки соревнования
        // показывает его вместо значка сезона (переключатель CompetitionTile). Проекция без байтов
        // картинки: только то, из чего собирается публичный адрес. Событию — значок серии первого
        // дня (по Id), у которого он есть.
        var emblemRows = await _db.Competitions.AsNoTracking()
            .Where(c => c.SeriesPart != null && c.SeriesPart.Series.Emblem != null)
            .Select(c => new { c.Id, c.EventId, EmblemId = c.SeriesPart!.Series.EmblemId!.Value, c.SeriesPart.Series.Emblem!.Sha256 })
            .ToListAsync();
        var emblemByCompetition = emblemRows.ToDictionary(r => r.Id, r => SeriesEmblemDto.PublicUrl(r.EmblemId, r.Sha256));
        var emblemByEvent = emblemRows.Where(r => r.EventId != null)
            .GroupBy(r => r.EventId!.Value)
            .ToDictionary(g => g.Key, g => { var r = g.OrderBy(x => x.Id).First(); return SeriesEmblemDto.PublicUrl(r.EmblemId, r.Sha256); });

        // Категория для селектора — из РЕАЛЬНОГО членства (CategoryCompetitions, те же
        // чекбоксы, что в админке), а не эвристики по возрасту: соревнование может быть
        // в нескольких категориях сразу, поэтому приоритет от младшей ступени к старшей:
        // masters > kids-team (Kids) > youth-team (Young) > junior-results (Juniors) >
        // main (Adults/בוגרים).
        var categoryKeysByCompetition = await _db.CategoryCompetitions.AsNoTracking()
            .Select(cc => new { cc.CompetitionId, cc.Category.Key })
            .ToListAsync();

        var categoryKeysMap = categoryKeysByCompetition
            .GroupBy(cc => cc.CompetitionId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToHashSet());

        // День → событие, чтобы агрегировать членство по всем дням события.
        var dayToEvent = await _db.Competitions.AsNoTracking()
            .Where(c => c.EventId != null)
            .Select(c => new { c.Id, EventId = c.EventId!.Value })
            .ToListAsync();

        var categoryKeysByEvent = dayToEvent
            .Where(d => categoryKeysMap.ContainsKey(d.Id))
            .GroupBy(d => d.EventId)
            .ToDictionary(
                g => g.Key,
                g => g.SelectMany(d => categoryKeysMap[d.Id]).ToHashSet());

        // null — соревнование ни в одной из канонических категорий (кастомные вроде
        // result-maccabiah или вовсе без категории): клиент покажет его в «All» и в табах
        // кастомных категорий по списку Categories, но НЕ в Junior. Раньше здесь был
        // фоллбек «всё прочее = junior», из-за которого в Junior падала вся синтетика.
        // Ключи табов соответствуют ступеням (2026-07-31): kids8_11 = «Kids» (8–11),
        // young11_14 = «Young» (11–14), juniors = «Juniors» (נוער), adults = «Adults» (בוגרים).
        // Старые ключи (young8_11, junior) уводятся алиасами в results-categories.ts.
        // Лестница приоритетов вынесена в общее место (CompetitionCategories.Canonical):
        // тем же ключом плитку соревнования собирает My media.
        static string? CategoryFor(bool isMasters, HashSet<string>? keys) =>
            CompetitionCategories.Canonical(isMasters, keys);

        // Полное членство (сырые Category.Key) — для табов кастомных категорий на клиенте.
        static IReadOnlyList<string> CategoriesFor(HashSet<string>? keys) =>
            keys is null ? [] : keys.OrderBy(k => k, StringComparer.Ordinal).ToList();

        var today = DateOnly.FromDateTime(DateTime.Now);
        static string StatusFor(DateOnly? start, DateOnly? end, DateOnly today)
        {
            if (start is null) return "done";
            if (start.Value > today) return "upcoming";
            return (end ?? start.Value) >= today ? "live" : "done";
        }

        static string Fmt(DateOnly? d) => d?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "";

        // Дни события по возрастанию даты (строки dd/MM/yyyy сортируем через парсинг).
        static List<string> SortDayDates(IEnumerable<string> dates) => dates
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct()
            .OrderBy(d => DateOnly.TryParseExact(d, "dd/MM/yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed) ? parsed : DateOnly.MinValue)
            .ToList();

        var items = new List<(DateOnly Sort, CompetitionSourceDto Dto)>(events.Count + singles.Count);

        // Фильтр по стране — в памяти, после сборки списков (маленький датасет, не усложняем EF).
        // Событие проходит фильтр, если country совпадает хотя бы у ОДНОГО дня (Any).
        var filteredEvents = countryKey is null
            ? events
            : events.Where(e => e.DayCountries.Any(c => CountryScope.Matches(countryKey, c))).ToList();
        var filteredSingles = countryKey is null
            ? singles
            : singles.Where(c => CountryScope.Matches(countryKey, c.Country)).ToList();

        foreach (var e in filteredEvents)
        {
            items.Add((e.StartDate ?? DateOnly.MinValue, new CompetitionSourceDto
            {
                Kind = "event",
                Id = e.Id,
                Name = e.Name,
                Date = Fmt(e.StartDate),
                DateEnd = e.EndDate != e.StartDate ? Fmt(e.EndDate) : null,
                PoolType = e.PoolType ?? "",
                // Одна страна у всех дней — она; дни разных стран — пусто (своя).
                Country = e.DayCountries.Distinct().Count() == 1 ? e.DayCountries[0] : "",
                IsMasters = e.IsMasters,
                IsAward = e.IsAward,
                IsChampionship = e.IsChampionship,
                EmblemUrl = emblemByEvent.GetValueOrDefault(e.Id),
                ShowCombineAllResults = e.ShowCombine,
                Category = CategoryFor(e.IsMasters, categoryKeysByEvent.GetValueOrDefault(e.Id)),
                Categories = CategoriesFor(categoryKeysByEvent.GetValueOrDefault(e.Id)),
                Status = StatusFor(e.StartDate, e.EndDate, today),
                DayCount = e.DayCount,
                ResultCount = e.ResultCount,
                DayDates = SortDayDates(e.DayDates),
                // Порядок дней — общий с sitemap (CompetitionDays): дата, DayNumber, Id.
                DayIds = CompetitionDays.OrderedIds(e.Days.Select(d => new CompetitionDays.Day(d.Id, d.DayNumber, d.Date))),
                PartialResults = partialByEvent.GetValueOrDefault(e.Id)
            }));
        }

        foreach (var c in filteredSingles)
        {
            DateOnly.TryParseExact(c.Date, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d);
            items.Add((d, new CompetitionSourceDto
            {
                Kind = "competition",
                Id = c.Id,
                Name = c.Name,
                Date = c.Date,
                PoolType = c.PoolType,
                Country = c.Country,
                IsMasters = c.IsMasters,
                IsAward = c.IsAward,
                IsChampionship = c.IsChampionship,
                EmblemUrl = emblemByCompetition.GetValueOrDefault(c.Id),
                ShowCombineAllResults = c.ShowCombineAllResults,
                Category = CategoryFor(c.IsMasters, categoryKeysMap.GetValueOrDefault(c.Id)),
                Categories = CategoriesFor(categoryKeysMap.GetValueOrDefault(c.Id)),
                Status = StatusFor(d == default ? null : d, null, today),
                DayCount = 1,
                ResultCount = c.ResultCount,
                DayDates = string.IsNullOrWhiteSpace(c.Date) ? [] : [c.Date],
                DayIds = [c.Id],
                PartialResults = partialByCompetition.GetValueOrDefault(c.Id)
            }));
        }

        var ordered = items
            .OrderByDescending(x => x.Sort)
            .ThenBy(x => x.Dto.Name)
            .Select(x => x.Dto)
            .ToList();

        return ordered;
    }

    public async Task<AthleteCareerDto?> GetAthleteCareerAsync(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return null;

        var key = $"athlete-career:{name.ToLowerInvariant()}";
        // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц
        // сама (К3). «Не найдено» (null) в кэш не ложится — как и раньше.
        return await _cache.GetOrCreateAsync<AthleteCareerDto?>(key, LoadAsync, TimeSpan.FromMinutes(5));

        async Task<AthleteCareerDto?> LoadAsync()
        {
            // Клиент передаёт полное имя ("First Last"); матчим оба порядка + EN-вариант.
            var rows = await ProjectCareerRows(_db.Results.AsNoTracking()
                .Where(r => r.RelayId == null && (
                    r.Swimmer.FirstName + " " + r.Swimmer.LastName == name ||
                    r.Swimmer.LastName + " " + r.Swimmer.FirstName == name ||
                    r.Swimmer.FirstNameEn + " " + r.Swimmer.LastNameEn == name ||
                    r.Swimmer.LastNameEn + " " + r.Swimmer.FirstNameEn == name)));

            // Эстафеты: в БД одна строка Result на команду, привязана к ОДНОМУ "первому" пловцу
            // (SwimmerId), остальные участники — только строкой Relay.SwimmersName ("Имя Фамилия, …").
            // Поэтому медаль за эстафету не находится обычным матчем по Swimmer — ищем спортсмена
            // в SwimmersName у ЛЮБОЙ эстафеты (не только "своей" по SwimmerId).
            // Грубая SQL-фильтрация по вхождению имени, точная проверка — посегментно в C#.
            var nameTokens = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var relayCandidates = nameTokens.Length == 0
                ? []
                : (await _db.Results.AsNoTracking()
                    .Where(r => r.RelayId != null)
                    .Select(r => new
                    {
                        r.CompetitionId,
                        EventId = (int?)r.Competition.EventId,
                        Position = r.HeatType == "prelim" || r.HeatType == "extra" ? null : r.Position,
                        r.Relay!.SwimmersName,
                        StyleName = r.Style.Name,
                        r.Distance,
                        CompetitionName = r.Competition.Name,
                        DateRaw = r.Competition.Date,
                        IsAward = r.Competition.IsAward
                    })
                    .ToListAsync())
                    // Грубый фильтр по вхождению имени — на клиенте (EF InMemory-провайдер в тестах
                    // не транслирует Any() с захваченным массивом внутри Where; на Postgres было бы
                    // эффективнее фильтровать в SQL, но датасет эстафет некрупный — не критично).
                    .Where(r => nameTokens.Any(t => r.SwimmersName != null && r.SwimmersName.Contains(t)))
                    .ToList();

            static bool SegmentMatchesName(string segment, string name)
            {
                segment = segment.Trim();
                if (segment == name) return true;
                var parts = segment.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length == 2 && $"{parts[1]} {parts[0]}" == name;
            }

            var relayMedals = relayCandidates
                .Where(r => (r.SwimmersName ?? "").Split(',').Any(seg => SegmentMatchesName(seg, name)))
                .Select(r => new CareerRelayRow(
                    r.CompetitionId, r.EventId, r.Position, r.StyleName, r.Distance,
                    r.CompetitionName, r.DateRaw, r.IsAward))
                .ToList();

            if (rows.Count == 0 && relayMedals.Count == 0) return null;

            return await BuildCareerAsync(rows, relayMedals);
        }
    }

    /// <summary>
    /// Карьера по ИДЕНТИЧНОСТИ пловца (этап A1 страницы спортсмена). Именной вариант выше
    /// оставлен алиасом для попапа-карточки, но правда здесь: имена не уникальны и совпадают
    /// у разных людей, а страница адресуется по id.
    ///
    /// Эстафеты берутся из <c>RelayMembers</c> (структурная связь), а не разбором строки
    /// <c>Relay.SwimmersName</c>: в именном варианте это единственный доступный способ, здесь —
    /// лишний источник ошибок (обрезанные фамилии, тёзки, см. docs/relays.md).
    /// </summary>
    public async Task<AthleteCareerDto?> GetAthleteCareerByIdAsync(int swimmerId)
    {
        if (swimmerId <= 0) return null;

        var key = $"athlete-career-id:{swimmerId}";
        // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц
        // сама (К3). «Не найдено» (null) в кэш не ложится — как и раньше.
        return await _cache.GetOrCreateAsync<AthleteCareerDto?>(key, LoadAsync, TimeSpan.FromMinutes(5));

        async Task<AthleteCareerDto?> LoadAsync()
        {
            var rows = await ProjectCareerRows(_db.Results.AsNoTracking()
                .Where(r => r.SwimmerId == swimmerId && r.RelayId == null));

            var relayIds = await _db.RelayMembers.AsNoTracking()
                .Where(m => m.SwimmerId == swimmerId)
                .Select(m => m.RelayId)
                .Distinct()
                .ToListAsync();

            // Строка эстафеты, привязанная к самому пловцу как к «первой ноге», может не иметь
            // записи в RelayMembers у старых импортов — берём и её, дальше дедуп по CompetitionId.
            var relayMedals = (await _db.Results.AsNoTracking()
                .Where(r => r.RelayId != null
                            && (relayIds.Contains(r.RelayId!.Value) || r.SwimmerId == swimmerId))
                .Select(r => new
                {
                    r.Id,
                    r.CompetitionId,
                    EventId = (int?)r.Competition.EventId,
                    Position = r.HeatType == "prelim" || r.HeatType == "extra" ? null : r.Position,
                    StyleName = r.Style.Name,
                    r.Distance,
                    CompetitionName = r.Competition.Name,
                    DateRaw = r.Competition.Date,
                    IsAward = r.Competition.IsAward
                })
                .ToListAsync())
                .GroupBy(r => r.Id)
                .Select(g => g.First())
                .Select(r => new CareerRelayRow(
                    r.CompetitionId, r.EventId, r.Position, r.StyleName, r.Distance,
                    r.CompetitionName, r.DateRaw, r.IsAward))
                .ToList();

            if (rows.Count == 0 && relayMedals.Count == 0) return null;

            return await BuildCareerAsync(rows, relayMedals);
        }
    }

    /// <summary>Личный заплыв карьеры — общая форма для именного и id-пути.</summary>
    private sealed record CareerSwimRow(
        int CompetitionId, int? EventId, DateTime CompetitionDate, int? Position,
        int InternationalPoints, int? TimeMillisecond, string TimeOriginal, bool TimeFail,
        string? SuspectReason, string StyleName, string Distance, string Pool,
        string CompetitionName, string DateRaw, string Gender, string EventStyleAge,
        string AgeGroup, bool IsMasters, bool IsAward, string? HeatType = null,
        string? Round = null);

    /// <summary>Эстафета карьеры: из неё берутся только медали и факт участия в соревновании.</summary>
    private sealed record CareerRelayRow(
        int CompetitionId, int? EventId, int? Position, string StyleName, string Distance,
        string CompetitionName, string DateRaw, bool IsAward);

    private static async Task<List<CareerSwimRow>> ProjectCareerRows(IQueryable<ResultRecord> q) =>
        await q.Select(r => new CareerSwimRow(
                r.CompetitionId,
                r.Competition.EventId,
                r.CompetitionDate,
                r.Position,
                r.IsParaPoints ? 0 : r.InternationalPoints,  // пара-очки — не FINA (Р67)
                r.TimeMillisecond,
                r.TimeOriginal,
                r.TimeFail,
                r.SuspectReason,
                r.Style.Name,
                r.Distance,
                (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType),
                r.Competition.Name,
                r.Competition.Date,
                r.Gender,
                r.EventStyleAge,
                r.AgeGroup,
                r.Competition.IsMasters,
                r.Competition.IsAward,
                r.HeatType,
                r.Round))
            .ToListAsync();

    /// <summary>
    /// Сборка карьерного DTO — одна на оба пути поиска. Разъехаться этим двум расчётам нельзя:
    /// карточка-попап и страница показывали бы разные цифры про одного человека.
    /// </summary>
    private async Task<AthleteCareerDto> BuildCareerAsync(
        List<CareerSwimRow> rows, List<CareerRelayRow> relayMedals)
    {
        // Лучшее время на (стиль × дистанция) — только валидные времена.
        var bestByStyle = rows
            .Where(r => r.TimeMillisecond != null && !r.TimeFail)
            .GroupBy(r => new { r.StyleName, r.Distance })
            .Select(g => g.OrderBy(r => r.TimeMillisecond).First())
            .OrderByDescending(r => r.InternationalPoints)
            .Select(r => new CareerBestDto
            {
                Stroke = r.StyleName,
                Distance = r.Distance,
                Time = r.TimeOriginal,
                SuspectReason = r.SuspectReason,
                Points = r.InternationalPoints,
                Pool = r.Pool,
                Competition = r.CompetitionName,
                Date = r.DateRaw,
                Position = r.Position,
                Gender = r.Gender,
                EventStyleAge = r.EventStyleAge,
                AgeGroup = r.AgeGroup,
                IsMasters = r.IsMasters,
                IsAward = r.IsAward
            })
            .ToList();

        // ⚠ Медаль засчитывается ТОЛЬКО там, где её вручали (Competition.IsAward). На лигах
        // мест призёров нет, и таблица результатов там медаль не рисует — карточка не должна
        // считать иначе (найдено 2026-08-13 при сверке страницы спортсмена: первое место на
        // «ליגה רבתי 3» шло в золото карьеры, хотя медали на этом старте не вручались).
        // Prelim-заплывы в медали не идут: их место — ранжир сессии (у эстафет prelim-места
        // обнулены ещё в проекции).
        // Медаль возрастной ступени одна, даже когда ступень разыграна дважды за день
        // (утренний зачёт возрастов + вечерний финал первенства) — см. RoundMedalCollapser.
        var awardedRows = RoundMedalCollapser.Collapse(
            rows.Where(r => r.IsAward && HeatTypes.GivesOfficialPlace(r.HeatType)),
            r => $"{r.CompetitionId}|{r.StyleName}|{r.Distance}|{r.EventStyleAge}",
            r => r.Round,
            r => r.Position);
        var awardedRelays = relayMedals.Where(r => r.IsAward).ToList();

        // Разбивка медалей по конкретным заплывам — для тултипа "за что" на карточке.
        var medals = awardedRows
            .Where(r => r.Position is 1 or 2 or 3)
            .Select(r => new MedalDetailDto
            {
                Position = r.Position!.Value,
                Note = $"{r.StyleName} {r.Distance}м",
                Competition = r.CompetitionName,
                Date = r.DateRaw
            })
            .Concat(awardedRelays
                .Where(r => r.Position is 1 or 2 or 3)
                .Select(r => new MedalDetailDto
                {
                    Position = r.Position!.Value,
                    Note = $"{r.StyleName} {r.Distance}м · relay",
                    Competition = r.CompetitionName,
                    Date = r.DateRaw
                }))
            .OrderBy(m => m.Position)
            .ToList();

        var dto = new AthleteCareerDto
        {
            // Ключ дедупликации: у многодневных событий все дни делят один EventId — считаем
            // событие как одно "соревнование" карьеры, а не по числу дней.
            Competitions = rows.Select(r => r.EventId != null ? $"e{r.EventId}" : $"c{r.CompetitionId}")
                .Concat(relayMedals.Select(r => r.EventId != null ? $"e{r.EventId}" : $"c{r.CompetitionId}"))
                .Distinct()
                .Count(),
            Races = rows.Count,
            Since = rows.Count > 0 ? rows.Min(r => r.CompetitionDate).Year : DateTime.Now.Year,
            TotalPoints = rows.Sum(r => r.InternationalPoints),
            // Медали за эстафету (relayMedals) считаются к общему итогу — командная награда
            // так же личная, как индивидуальная (see [[athlete-alltime-card]]).
            Gold = awardedRows.Count(r => r.Position == 1) + awardedRelays.Count(r => r.Position == 1),
            Silver = awardedRows.Count(r => r.Position == 2) + awardedRelays.Count(r => r.Position == 2),
            Bronze = awardedRows.Count(r => r.Position == 3) + awardedRelays.Count(r => r.Position == 3),
            BestByStyle = bestByStyle,
            Medals = medals
        };

        return dto;
    }

    public async Task<SwimmerProfileDto?> GetSwimmerProfileAsync(int id)
    {
        if (id <= 0) return null;

        var key = $"swimmer-profile:{id}";
        // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц
        // сама (К3, docs/plans/cache-tags-plan.md) — от кого бы её ни позвали.
        return await _cache.GetOrCreateAsync(key, LoadAsync, TimeSpan.FromMinutes(5));

        async Task<SwimmerProfileDto?> LoadAsync()
        {
            // Пловец группы (Р71) публичного профиля не имеет: для страницы пловца, сравнения и
            // всех публичных вкладок его нет — 404, как у несуществующего id.
            var s = await _db.Swimmers.AsNoTracking()
                .Where(x => x.Id == id && x.PrivateHubGroupId == null)
                .Select(x => new
                {
                    x.Id,
                    x.FirstName, x.LastName,
                    x.FirstNameEn, x.LastNameEn,
                    x.BirthYear, x.Gender, x.Origin, x.AvatarUrl,
                    x.ClubId,
                    ClubName = x.Club != null ? x.Club.Name : null,
                    CountryCode = x.Country != null ? x.Country.CountryCode : null,
                    CountryName = x.Country != null ? x.Country.CountryName : null,
                })
                .FirstOrDefaultAsync();
            if (s is null) return null;

            // FullName для карьерного запроса и заголовка: приоритет RU, иначе EN.
            var ru = $"{s.FirstName} {s.LastName}".Trim();
            var en = $"{s.FirstNameEn} {s.LastNameEn}".Trim();
            var fullName = ru.Length > 0 ? ru : en;

            var dto = new SwimmerProfileDto
            {
                Id = s.Id,
                FullName = fullName,
                FirstName = s.FirstName,
                LastName = s.LastName,
                FirstNameEn = s.FirstNameEn,
                LastNameEn = s.LastNameEn,
                BirthYear = s.BirthYear,
                Gender = s.Gender,
                ClubId = s.ClubId,
                ClubName = s.ClubName,
                CountryCode = s.CountryCode,
                CountryName = s.CountryName,
                AvatarUrl = s.AvatarUrl,
                Origin = s.Origin,
            };

            return dto;
        }
    }

    /// <summary>
    /// Э6: проставляет клубные очки строкам страницы. Считает СЕРВЕР, а не клиент — клиент не
    /// видит привязку соревнования к правилу и подбирал его по дате, из-за чего на manual-правиле
    /// расходился с зачётом (docs/competition-overview-cards.md, раздел Top clubs).
    ///
    /// Правил единицы — грузим целиком и применяем в памяти, как в GetClubSummaryAsync;
    /// шкала правила это JOIN на Entries, тянуть его в SQL-проекцию каждой строки незачем.
    /// Даты берём из DTO (строка dd/MM/yyyy) — того же источника, что видит клиент.
    /// </summary>
    private async Task ApplyClubPointsAsync(List<ResultDto> items, ResultPointRules pointRules)
    {
        if (items.Count == 0) return;

        var (rules, homeCountryId) = pointRules;

        // Правило «по заплыву целиком» (схема Красного моря): на странице протокола видна лишь
        // часть заплыва, поэтому очки таких соревнований считаются по ним целиком.
        // Id соревнования в DTO нет — берём по строкам, и только когда такое правило вообще есть.
        IReadOnlyDictionary<long, int> contextPoints = new Dictionary<long, int>();
        IReadOnlyDictionary<long, DivisionPoints> divisionPoints = new Dictionary<long, DivisionPoints>();
        if (rules.Any(PointRulesClubsScoring.NeedsContext))
        {
            var ids = items.Select(i => i.Id).ToList();
            var competitions = await _db.Results.AsNoTracking()
                .Where(r => ids.Contains(r.Id))
                .Select(r => new { r.CompetitionId, r.Competition.PointRuleClubsId, r.Competition.IsMasters, r.CompetitionDate, r.Competition.CountryId })
                .Distinct()
                .ToListAsync();
            // Схема «юниоры + взрослые» отдаёт и разбивку по зачётам — та же загрузка.
            (contextPoints, divisionPoints) = await ContextClubPoints.LoadWithDivisionsAsync(_db.Results, rules,
                ContextClubPoints.CompetitionsNeedingContext(rules, competitions
                    .Select(c => (c.CompetitionId, c.PointRuleClubsId, c.IsMasters, DateOnly.FromDateTime(c.CompetitionDate),
                        HomeCountry.Effective(c.CountryId, homeCountryId)))), homeCountryId);
        }

        foreach (var item in items)
        {
            var rule = pointRules.For(item);

            if (PointRulesClubsScoring.NeedsContext(rule))
            {
                item.ClubPoints = contextPoints.GetValueOrDefault(item.Id);
                item.CombinedClubPoints = item.CombinedPlace is null ? null : item.ClubPoints;
                // Два зачёта (И-72): разбор клуба на табе Clubs показывает очки выбранного зачёта.
                if (divisionPoints.TryGetValue(item.Id, out var division))
                {
                    item.ClubPointsYouth = division.Youth;
                    item.ClubPointsAdult = division.Adult;
                }
                continue;
            }

            // Место prelim-заплыва очков не приносит (ранжир сессии, не награда); само
            // Position в DTO остаётся — клиент показывает место в заплыве как в протоколе.
            item.ClubPoints = PointRulesClubsScoring.RelayPointsFor(
                rule, HeatTypes.GivesOfficialPlace(item.HeatType) ? item.Position : null,
                item.TimeFail, item.IsRelay, item.SeriesPoints);

            // Объединённые очки есть только там, где есть объединённое место: тоггл на клиенте
            // переключает поле, а не запускает пересчёт.
            item.CombinedClubPoints = item.CombinedPlace is null
                ? null
                : PointRulesClubsScoring.RelayPointsFor(
                    rule, item.CombinedPlace, item.TimeFail, item.IsRelay);
        }
    }

    /// <summary>
    /// Правила очков и своя страна — одни на страницу результатов: по ним считаются и очки
    /// строки, и её возрастная категория. Страна соревнования не задана — своя (HomeCountry).
    /// </summary>
    private sealed record ResultPointRules(List<PointRuleClubs> Rules, int? HomeCountryId)
    {
        public PointRuleClubs? For(ResultDto item) => CompetitionRuleResolver.Resolve(
            Rules, item.PointRuleClubsId, item.IsMasters, ParseCompetitionDate(item.Date),
            HomeCountry.Effective(item.CompetitionCountryId, HomeCountryId));
    }

    /// <summary>Дата соревнования из DTO (dd/MM/yyyy). Неразобранная — сегодня: правило по дате
    /// не подберётся «из прошлого», а привязка по Id всё равно важнее.</summary>
    private static DateOnly ParseCompetitionDate(string? date) =>
        DateOnly.TryParseExact(date, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : DateOnly.FromDateTime(DateTime.UtcNow);
}
