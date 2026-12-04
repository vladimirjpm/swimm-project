using Microsoft.AspNetCore.Mvc;
using Swimm.API.Http;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;

namespace Swimm.API.Controllers;

/// <summary>
/// Публичные данные страницы спортсмена (docs/plans/athlete-page-plan.md, этапы A2–A4).
/// По эндпоинту на блок-группу, чтобы табы грузились лениво; все они считают своё из ОДНОГО
/// набора заплывов (<see cref="ISwimmerPageRepository.GetSwimsAsync"/>) через
/// <see cref="SwimmerPageBuilder"/> — иначе цифры табов разъедутся.
///
/// Профиль по id (<c>GET /api/swimmers/{id}</c>) остаётся в ResultsController: он старше
/// страницы и его использует попап-карточка.
///
/// Кэш — как у страницы клуба: ETag + Cache-Control, сброс по меткам таблиц — сам, при записи (К4).
/// Id в маршрутах — <c>min(1)</c>: при id ≤ 0 сборка отдавала пустой ответ, не спросив базу, и такая
/// запись без меток данных — ошибка сторожа К5; пловца с таким id нет, это 404.
/// </summary>
[ApiController]
public class SwimmersPublicController : ControllerBase
{
    private readonly ISwimmerPageRepository _swims;
    private readonly IResultRepository _results;
    private readonly ICacheService _cache;

    /// <summary>Строки карточек соревнования — общий запрос с My media (попапы плиток шапки).</summary>
    private readonly ISwimCardsRepository _swimCards;

    /// <summary>
    /// Витринный сезон — общий шов продукта (docs/season-boundary-rule.md). Раньше страница
    /// считала его сама из дат зимних чемпионатов; правило от этого жило в двух местах и
    /// разъехалось с карточками клуба и /season-best.
    /// </summary>
    private readonly IShowcaseSeasonProvider _showcase;

    /// <summary>
    /// Ось возраста справочника рекордов (`RecordAgeAxis` из /Admin/Settings): по ней бейдж
    /// «REC» находит свою ступень. Читается ТЕМ ЖЕ хелпером, что детектор рекордов
    /// соревнования, — вторая копия разбора разъехалась бы с первой.
    /// </summary>
    private readonly ISettingsService _settings;

    private const string CacheControlValue = "public, max-age=60";
    private static readonly TimeSpan PayloadTtl = TimeSpan.FromMinutes(5);

    /// <summary>Значение <c>?season=</c>, означающее «за карьеру».</summary>
    private const string AllSeasons = "all";

    public SwimmersPublicController(
        ISwimmerPageRepository swims, IResultRepository results, ICacheService cache,
        IShowcaseSeasonProvider showcase, ISettingsService settings,
        ISwimCardsRepository swimCards)
    {
        _swims = swims;
        _results = results;
        _cache = cache;
        _showcase = showcase;
        _settings = settings;
        _swimCards = swimCards;
    }

    /// <summary>
    /// Профиль спортсмена: шапка страницы плюс список сезонов для карусели.
    /// Базовые поля те же, что раньше отдавал ResultsController (их читает попап-карточка),
    /// сверху — возраст в сезоне, зачётная группа, программы, рекорды и сезоны.
    /// 404 — пловца нет.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}")]
    public async Task<IActionResult> GetProfile(int id)
    {
        // Резолв ДО кэшируемой загрузки: 404 не должен плодить кэш-записи.
        if (await _results.GetSwimmerProfileAsync(id) is null) return NotFound();

        return await this.CachedJson(_cache, $"http:swimmer:{id}:profile",
            () => BuildProfileAsync(id), PayloadTtl, CacheControlValue);
    }

    private async Task<SwimmerProfileDto> BuildProfileAsync(int id)
    {
        // Копия: профиль приходит из кэша, а поля шапки дописываются ниже (§4-3 cache-tags-plan).
        var dto = (await _results.GetSwimmerProfileAsync(id))!.CopyForPage();
        var rows = await _swims.GetSwimsAsync(id);

        var showcase = await _showcase.CurrentStartYearAsync();

        dto.Seasons = SwimmerPageBuilder.Seasons(rows, SeasonMath.CurrentStartYear());
        // Витринный сезон — клиенту для СЕЗОННЫХ РЕЙТИНГОВ (места среди ровесников, SB): пока
        // карусель стоит на новом сезоне, а витрина ещё на прошлом, места берутся за прошлый
        // и подписываются «Season 2025/26» (решение Влада 26.10.2026).
        dto.ShowcaseSeason = showcase;

        // Возраст показываем для сезона, на котором стоит карусель: подпись «12 year (2014)»
        // обязана совпадать с тем, что человек видит в панели.
        var displaySeason = dto.Seasons.FirstOrDefault(s => s.IsDisplayDefault)?.Season ?? showcase;
        dto.AgeInSeason = SeasonMath.AgeInSeason(displaySeason, dto.BirthYear);

        dto.AgeGroup = await _swims.GetLadderGroupAsync(rows.Select(r => r.CompetitionId));
        // История клубов — из строк результатов, а не из карточки (план swimmer-club-change, Ф2).
        dto.ClubHistory = await ClubHistoryAsync(rows);
        // Счётчик и список — из ОДНОГО запроса: разными они рано или поздно разошлись бы,
        // и бейдж «4 records» стоял бы над секцией с тремя строками.
        var held = await _swims.GetRecordsHeldAsync(id);
        dto.Records = SwimmerHeldRecordMapping.ToDtos(held);
        dto.RecordsHeld = dto.Records.Count;
        dto.UnderReviewCount = rows.Count(SwimmerPageBuilder.IsUnderReview);

        // Программы пловца по площадке его заплывов (Competition.WaterKind, едет курсом в
        // PoolType строки): «pool» и/или «open». Чип «open water» в шапке ждал этого поля.
        dto.Programs = rows
            .Select(r => SwimmerPageBuilder.WaterKindOf(r.PoolType))
            .Distinct()
            .OrderBy(k => k == SwimmerPageBuilder.PoolWaterKind ? 0 : 1)
            .ToList();

        return dto;
    }

    /// <summary>
    /// KPI-плитки, шапка панели и список стартов сезона. <c>?season=all</c> — за карьеру
    /// (этим же ответом живёт таб History).
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/summary")]
    public async Task<IActionResult> GetSummary(int id, [FromQuery] string? season = null)
        => await this.CachedJson(_cache,
            $"http:swimmer:{id}:summary:{SeasonKey(season)}",
            () => BuildSummaryAsync(id, season),
            PayloadTtl, CacheControlValue);

    private async Task<SwimmerSummaryDto> BuildSummaryAsync(int id, string? season)
    {
        var rows = await _swims.GetSwimsAsync(id);
        var selected = await ResolveSeasonAsync(rows, season);

        var kinds = await _swims.GetStandingKindsAsync(rows.Select(r => r.CompetitionId));
        return SwimmerPageBuilder.Summary(rows, selected, kinds);
    }

    /// <summary>
    /// Заплывы пловца строками карточки соревнования — формат My media (<see cref="SwimCardDto"/>)
    /// без медиа: попапы плиток шапки (docs/plans/swimmer-hero-kpi-api.md).
    /// <c>?season=</c> разбирается так же, как у <c>/summary</c> (год / <c>all</c> / ничего —
    /// сезон последнего старта). <c>?medals=true</c> — только строки с медалью по единому
    /// правилу (<c>MedalRule</c>): их число равно <c>medals</c> сводки того же сезона.
    /// 404 — пловца нет.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/swims")]
    public async Task<IActionResult> GetSwims(
        int id, [FromQuery] string? season = null, [FromQuery] bool medals = false)
    {
        // Резолв ДО кэшируемой загрузки: 404 не должен плодить кэш-записи.
        if (await _results.GetSwimmerProfileAsync(id) is null) return NotFound();

        return await this.CachedJson(_cache,
            $"http:swimmer:{id}:swims:{SeasonKey(season)}:{(medals ? "medals" : "all")}",
            async () =>
            {
                // Сезон — по тем же строкам и тем же правилом, что у сводки: иначе плитка и
                // попап при «без сезона» могли бы взять разные сезоны.
                var rows = await _swims.GetSwimsAsync(id);
                var selected = await ResolveSeasonAsync(rows, season);
                return new SwimmerSwimsResponseDto
                {
                    SwimmerId = id,
                    Season = selected,
                    MedalsOnly = medals,
                    Swims = await _swimCards.GetSwimmerSwimsAsync(id, selected, medals),
                };
            },
            PayloadTtl, CacheControlValue);
    }

    /// <summary>
    /// Официальные рекорды, где пловец записан держателем, — список, который в профиле
    /// сворачивается в число <c>recordsHeld</c>. Тот же запрос и тот же маппинг
    /// (<see cref="SwimmerHeldRecordMapping"/>), поэтому длина списка равна счётчику.
    /// ⚠ Связь по ИМЕНИ держателя: у справочника нет SwimmerId (см. <c>HeldRecordRow</c>).
    /// 404 — пловца нет.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/records")]
    public async Task<IActionResult> GetRecords(int id)
    {
        if (await _results.GetSwimmerProfileAsync(id) is null) return NotFound();

        return await this.CachedJson(_cache,
            $"http:swimmer:{id}:records",
            async () => SwimmerHeldRecordMapping.ToDtos(await _swims.GetRecordsHeldAsync(id)),
            PayloadTtl, CacheControlValue);
    }

    /// <summary>
    /// Таб Results: одна дистанция — одна строка, лучшее время за сезон.
    /// <c>?season=all</c> — лучшее за карьеру.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/best-times")]
    public async Task<IActionResult> GetBestTimes(int id, [FromQuery] string? season = null)
        => await this.CachedJson(_cache,
            $"http:swimmer:{id}:best-times:{season ?? "default"}",
            async () =>
            {
                var rows = await _swims.GetSwimsAsync(id);
                var profile = await _results.GetSwimmerProfileAsync(id);
                var selected = await ResolveSeasonAsync(rows, season);
                return SwimmerPageBuilder.BestTimes(rows, selected, profile?.BirthYear ?? 0);
            },
            PayloadTtl, CacheControlValue);

    /// <summary>
    /// Вид «Under review» таба Results: все заплывы карьеры, помеченные как ошибка протокола.
    /// Сезона нет сознательно — таких строк единицы, и собраны они ради того, чтобы их
    /// заметили, а не чтобы листать по сезонам. Число в профиле (<c>underReviewCount</c>)
    /// считается тем же правилом.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/under-review")]
    public async Task<IActionResult> GetUnderReview(int id)
        => await this.CachedJson(_cache,
            $"http:swimmer:{id}:under-review",
            async () =>
            {
                var rows = await _swims.GetSwimsAsync(id);
                var profile = await _results.GetSwimmerProfileAsync(id);
                return SwimmerPageBuilder.UnderReview(rows, profile?.BirthYear ?? 0);
            },
            PayloadTtl, CacheControlValue);

    /// <summary>
    /// Таб Records &amp; PB: личные рекорды карьеры в выбранном бассейне плюс дельты до
    /// лучшего времени клуба и до рекорда страны своего возраста.
    /// <paramref name="poolType"/> — «25m»/«50m»; без него оба бассейна.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/personal-bests")]
    public async Task<IActionResult> GetPersonalBests(int id, [FromQuery] string? poolType = null)
        => await this.CachedJson(_cache,
            $"http:swimmer:{id}:personal-bests:{poolType ?? "any"}",
            () => BuildPersonalBestsAsync(id, poolType),
            PayloadTtl, CacheControlValue);

    private async Task<List<SwimmerPersonalBestDto>> BuildPersonalBestsAsync(int id, string? poolType)
    {
        var rows = await _swims.GetSwimsAsync(id);
        var profile = await _results.GetSwimmerProfileAsync(id);
        if (profile is null || rows.Count == 0) return [];

        // Возраст берём тот же, что подписан в шапке: обе дельты отвечают на вопрос «сколько
        // мне осталось до эталона МОЕЙ ступени», а не «до ступени того года, когда я плыл».
        var displaySeason = await DefaultSeasonAsync(rows) ?? SeasonMath.CurrentStartYear();
        var age = SeasonMath.AgeInSeason(displaySeason, profile.BirthYear);

        // ОБЕ дельты считаются по ОДНОЙ и той же ступени (решение Влада 2026-08-27):
        // раньше клубная брала минимум по всему клубу любого возраста, и две цифры рядом
        // меряли разное, выглядя одинаково. Нет года рождения — нет ни одной из них.
        // Клуб — СТРОКИ личного рекорда, а не карточки (план swimmer-club-change, Ф3): рекорд,
        // поставленный за прежний клуб, меряется лучшими временами того клуба. Ключ — id клуба
        // в строке; склеенный клуб меряется своим приёмником, у псевдоклуба (сборная) дельты нет.
        var clubBest = new Dictionary<int, IReadOnlyDictionary<string, int>>();
        if (age is int clubAge)
        {
            var clubIds = SwimmerClubHistory.ClubIdsOf(rows);
            var clubs = await _swims.GetClubRefsAsync(clubIds);
            foreach (var rowClubId in clubIds)
            {
                if (SwimmerClubHistory.Resolve(rowClubId, clubs) is { } club)
                    clubBest[rowClubId] = await _swims.GetClubBestMsAsync(club.Id, clubAge);
            }
        }

        // Ступени справочника — ПО ЗАПЛЫВАМ, как в сравнении: мастерский старт меряется
        // полосой «45-49», обычный взрослый — открытым рекордом страны, ребёнок — своей
        // возрастной ступенью. Один запрос «age/{возраст}» оставлял всех взрослых без дельты.
        var axis = RecordAgeAxisSetting.From(_settings);
        var records = await RecordStepsAsync(rows, profile, axis);

        return SwimmerPageBuilder.PersonalBests(
            rows, poolType, clubBest, records, profile?.BirthYear ?? 0, axis);
    }

    /// <summary>
    /// Фильтр «Season best» таба Results: где пловец стоит среди сверстников (тот же год
    /// рождения, тот же пол) по лучшим временам сезона. Строки результатов НЕ дублируются —
    /// клиент склеивает ответ с <c>/best-times</c> того же сезона по <c>disciplineKey</c>.
    /// <c>?season=all</c> — мест нет: сравнение живёт внутри одного сезона.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/season-ranks")]
    public async Task<IActionResult> GetSeasonRanks(int id, [FromQuery] string? season = null)
        => await this.CachedJson(_cache,
            $"http:swimmer:{id}:season-ranks:{season ?? "default"}",
            () => BuildSeasonRanksAsync(id, season),
            PayloadTtl, CacheControlValue);

    private async Task<SwimmerSeasonRankDto> BuildSeasonRanksAsync(int id, string? season)
    {
        var rows = await _swims.GetSwimsAsync(id);
        var profile = await _results.GetSwimmerProfileAsync(id);
        // Без явного сезона — витринный: это рейтинг, а не список (см. RanksDefaultSeasonAsync).
        var selected = season is null ? await RanksDefaultSeasonAsync(rows) : await ResolveSeasonAsync(rows, season);

        // Когорта тянется только под конкретный сезон: за карьеру сравнивать не с чем, а
        // выборка недешёвая (её ключ — сезон + год рождения, общий на всех сверстников).
        var cohort = selected is int year && profile is not null
            ? await PeersAsync(rows, year, profile.BirthYear)
            : [];

        var dto = SwimmerPageBuilder.SeasonRanks(
            rows, selected, profile?.BirthYear ?? 0, profile?.Gender, cohort);

        // Пока новый сезон не открыт витриной, панель Season best обязана сказать это вслух:
        // у пловца в сентябре ещё нет заплывов, и пустая панель иначе читается как поломка.
        dto.SeasonNotice = await _showcase.PendingNoticeAsync();
        return dto;
    }

    /// <summary>
    /// Season bests пловца по всем сезонам не новее витринного — «SB за всё время» первой
    /// плитки шапки и блок Season bests её попапа при ∞ (docs/swimmer-achievements-tile.md,
    /// контракт — docs/plans/swimmer-hero-kpi-api.md §4). Каждый сезон считается тем же
    /// расчётом, что <c>/season-ranks</c>; круги сверстников — из кэшей когорт
    /// (<see cref="PeersAsync"/>, ключ — сезон + год рождения, общий на всех ровесников).
    /// 404 — пловца нет.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/season-best-titles")]
    public async Task<IActionResult> GetSeasonBestTitles(int id)
    {
        if (await _results.GetSwimmerProfileAsync(id) is null) return NotFound();

        return await this.CachedJson(_cache,
            $"http:swimmer:{id}:season-best-titles",
            () => BuildSeasonBestTitlesAsync(id),
            PayloadTtl, CacheControlValue);
    }

    private async Task<SwimmerSeasonBestTitlesDto> BuildSeasonBestTitlesAsync(int id)
    {
        var rows = await _swims.GetSwimsAsync(id);
        // Профиль — ВНУТРИ сборки: ответ наследует метки его записи кэша.
        var profile = await _results.GetSwimmerProfileAsync(id);
        var showcase = await _showcase.CurrentStartYearAsync();

        var cohorts = new Dictionary<int, IReadOnlyList<PeerSeasonBest>>();
        // Без года рождения мест нет ни в одном сезоне (как у /season-ranks) — когорты не тянем.
        if (profile is { BirthYear: > 0 })
        {
            var seasons = rows.Select(SeasonAggregator.SeasonOf).Where(s => s <= showcase).Distinct();
            foreach (var season in seasons)
                cohorts[season] = await PeersAsync(rows, season, profile.BirthYear);
        }

        return SwimmerPageBuilder.SeasonBestTitles(
            id, rows, profile?.BirthYear ?? 0, profile?.Gender, showcase, cohorts);
    }

    /// <summary>
    /// Круги сравнения пловца за сезон: ровесники на обычных стартах плюс — если пловец
    /// плавал мастерс в этом сезоне — мастерские группы протокола. Какой круг брать для
    /// строки, решает сам заплыв (<c>SwimmerPageBuilder.RankAmongPeers</c>); мастерская
    /// выборка не тянется тем, у кого мастерских стартов нет.
    /// </summary>
    private async Task<IReadOnlyList<PeerSeasonBest>> PeersAsync(
        IReadOnlyList<SeasonSwimRow> rows, int seasonStartYear, int birthYear)
    {
        var cohort = await _swims.GetAgeCohortSeasonBestsAsync(seasonStartYear, birthYear);
        var swamMasters = rows.Any(r => r.IsMasters && SeasonAggregator.SeasonOf(r) == seasonStartYear);
        if (!swamMasters) return cohort;

        var masters = await _swims.GetMastersSeasonBestsAsync(seasonStartYear);
        return [.. cohort, .. masters];
    }

    /// <summary>
    /// Таб Progress: история всех заплывов одной дисциплины по возрастанию даты.
    /// <paramref name="disciplineKey"/> — ключ из <c>/best-times</c>: связка
    /// стиль × дистанция × бассейн × пол, а не «eventId» — событий-дисциплин в модели нет.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/progress")]
    public async Task<IActionResult> GetProgress(int id, [FromQuery] string? disciplineKey = null)
    {
        if (string.IsNullOrWhiteSpace(disciplineKey))
            return BadRequest(new { error = "disciplineKey is required" });

        return await this.CachedJson(_cache,
            $"http:swimmer:{id}:progress:{disciplineKey}",
            async () =>
            {
                var rows = await _swims.GetSwimsAsync(id);
                var profile = await _results.GetSwimmerProfileAsync(id);
                return SwimmerPageBuilder.Progress(rows, disciplineKey, profile?.BirthYear ?? 0);
            },
            PayloadTtl, CacheControlValue);
    }

    /// <summary>
    /// Какой сезон считать выбранным: явный <c>?season=2025</c>, <c>all</c> — карьера,
    /// ничего — ВИТРИННЫЙ сезон (до зимних чемпионатов это прошлый, см.
    /// docs/season-boundary-rule.md). Мусор в параметре трактуем как умолчание, а не как 400:
    /// это витрина, а не форма.
    /// </summary>
    /// <summary>
    /// Поиск пловца для селектора таба H2H. Публичный: пловцы и их результаты и так
    /// открыты, ничего сверх того, что уже отдаёт страница, здесь нет.
    /// </summary>
    [HttpGet("/api/swimmers/search")]
    public async Task<IActionResult> Search([FromQuery] string? q = null, [FromQuery] int limit = 12)
    {
        var query = (q ?? string.Empty).Trim();
        // Пустой и односимвольный запрос — не ошибка, а «ещё не набрали»: селектор просит
        // подсказки на каждой букве, и 400 в консоли на каждый первый символ бесполезен.
        if (query.Length < 2) return Ok(Array.Empty<SwimmerSearchHitDto>());

        return Ok(await _swims.SearchSwimmersAsync(query, limit));
    }

    /// <summary>
    /// Таб H2H: лучшие времена хозяина страницы и выбранного соперника бок о бок за один
    /// период — сезон карусели либо <c>?season=all</c> (карьера).
    ///
    /// Соперник приходит как <c>h2h_b</c> — тем же именем, что в адресе страницы
    /// (<c>/h2h?h2h_a=&amp;h2h_b=</c>) и таба (<c>?tab=h2h&amp;h2h_b=</c>): на одну сущность
    /// одно имя во всём h2h (решение Влада 03.09.2026). Левая сторона здесь в пути, поэтому
    /// <c>h2h_a</c> эндпоинту не нужен. Прежнее <c>rivalId</c> принимаем на чтение — по нему
    /// уже ходят открытые вкладки.
    ///
    /// 404 — соперника нет; соперник = <paramref name="id"/> отклоняем: сравнение с самим
    /// собой не значит ничего.
    /// </summary>
    [HttpGet("/api/swimmers/{id:int:min(1)}/compare")]
    public async Task<IActionResult> GetCompare(
        int id,
        [FromQuery(Name = "h2h_b")] int? h2hB = null,
        [FromQuery] int? rivalId = null,
        [FromQuery] string? season = null)
    {
        var rivalSwimmerId = h2hB ?? rivalId ?? 0;
        if (rivalSwimmerId <= 0 || rivalSwimmerId == id) return BadRequest(new { error = "h2h_b" });

        // Резолв ДО кэшируемой загрузки: 404 не должен плодить кэш-записи.
        if (await _results.GetSwimmerProfileAsync(rivalSwimmerId) is null) return NotFound();

        return await this.CachedJson(_cache,
            $"http:swimmer:{id}:compare:{rivalSwimmerId}:{season ?? "default"}",
            async () =>
            {
                // Обе выборки идут через тот же кэшированный шов, что и остальные табы:
                // страница соперника, открытая следом, читает уже готовые заплывы.
                var mineRows = await _swims.GetSwimsAsync(id);
                var rivalRows = await _swims.GetSwimsAsync(rivalSwimmerId);
                var mineProfile = await _results.GetSwimmerProfileAsync(id);
                // Профиль соперника — ВНУТРИ сборки: так ответ наследует метки его записи кэша.
                // Прочитанный до сборки, он в ответ попадал, а его метки — нет.
                var rivalProfile = await _results.GetSwimmerProfileAsync(rivalSwimmerId);

                // Сезон приземляется на заплывы ХОЗЯИНА страницы: карусель сверху — его,
                // и таб обязан показывать тот же период, что остальные табы страницы.
                var selected = await ResolveSeasonAsync(mineRows, season);

                // Места среди сверстников живут внутри сезона: в режиме ∞ считаем их за
                // ВИТРИННЫЙ сезон (как фильтр «Season best» страницы пловца), а подпись
                // ответа говорит, за какой именно.
                var sbSeason = selected ?? await _showcase.CurrentStartYearAsync();
                var axis = RecordAgeAxisSetting.From(_settings);

                var mine = await CompareSideAsync(mineRows, mineProfile, selected, sbSeason, axis);
                var rival = await CompareSideAsync(rivalRows, rivalProfile, selected, sbSeason, axis);
                return SwimmerPageBuilder.Compare(mine, rival, selected, sbSeason, axis);
            },
            PayloadTtl, CacheControlValue);
    }

    /// <summary>
    /// Вход одной стороны сравнения: заплывы, профиль, СВОЯ когорта сверстников и СВОЙ срез
    /// справочника рекордов. Своя у каждого, потому что год рождения и возрастная ступень у
    /// соперника другие — общий срез выдал бы ему чужие бейджи.
    ///
    /// Когорта тянется только под конкретный сезон (за карьеру сравнивать не с чем) и
    /// кэшируется НА ГРУППУ, а не на пловца, поэтому вторая сторона обычно достаётся даром.
    /// </summary>
    private async Task<SwimmerPageBuilder.SwimmerCompareInput> CompareSideAsync(
        IReadOnlyList<SeasonSwimRow> rows, SwimmerProfileDto? profile, int? season,
        int? seasonBestSeason, RecordAgeAxis axis)
    {
        // Когорта нужна под сезон, за который считаются места: в режиме ∞ это витринный.
        var cohort = seasonBestSeason is int year && profile is { BirthYear: > 0 }
            ? await PeersAsync(rows, year, profile.BirthYear)
            : [];

        var records = await RecordStepsAsync(SwimmerPageBuilder.InSeason(rows, season), profile, axis);

        // Что пловец ДЕРЖИТ — отдельный вопрос от «бьёт ли показанное время рекорд»:
        // рекордный заплыв может быть поставлен до периода импорта, и счётчики шапки
        // обязаны его учитывать (тот же список, что в плитке достижений профиля).
        var held = profile is null ? [] : await _swims.GetRecordsHeldAsync(profile.Id);

        // История клубов: по ней сторона при выбранном сезоне показывает клуб того сезона (Ф3),
        // и она же открывается окном у значка «несколько клубов».
        var clubHistory = await ClubHistoryAsync(rows);

        return new SwimmerPageBuilder.SwimmerCompareInput(rows, profile, cohort, records, held, clubHistory);
    }

    /// <summary>История клубов пловца по его заплывам (<see cref="SwimmerClubHistory"/>).</summary>
    private async Task<List<SwimmerClubSeasonDto>> ClubHistoryAsync(IReadOnlyList<SeasonSwimRow> rows)
    {
        var clubs = await _swims.GetClubRefsAsync(SwimmerClubHistory.ClubIdsOf(rows));
        return SwimmerClubHistory.Build(rows, clubs);
    }

    /// <summary>
    /// Срезы справочника рекордов для набора заплывов: ступени собираются ПО ЗАПЛЫВАМ
    /// (<see cref="SwimmerPageBuilder.RecordStepsOf"/>), а не по возрасту пловца, потому что
    /// мастерский старт меряется полосой возраста, обычный взрослый — открытым рекордом
    /// страны, а ребёнок — своей возрастной ступенью.
    ///
    /// Один и тот же набор нужен и личникам, и сравнению — отсюда общий метод: две копии
    /// правил разъехались бы, и «Δ Israel» на одной странице спорила бы с бейджем на другой.
    /// </summary>
    private async Task<IReadOnlyDictionary<
        SwimmerPageBuilder.RecordStep, IReadOnlyDictionary<string, NationalAgeRecordRow>>> RecordStepsAsync(
        IReadOnlyList<SeasonSwimRow> rows, SwimmerProfileDto? profile, RecordAgeAxis axis)
    {
        var records = new Dictionary<
            SwimmerPageBuilder.RecordStep, IReadOnlyDictionary<string, NationalAgeRecordRow>>();
        if (profile is null) return records;

        var steps = rows
            .Where(SeasonAggregator.IsCountable)
            .SelectMany(r => SwimmerPageBuilder.RecordStepsOf(r, profile.BirthYear, axis))
            .Distinct();

        foreach (var step in steps)
        {
            records[step] = await _swims.GetNationalRecordsAsync(
                profile.CountryCode, profile.Gender, step.Category, step.AgeKey);
        }

        return records;
    }

    private async Task<int?> ResolveSeasonAsync(IReadOnlyList<SeasonSwimRow> rows, string? season)
    {
        var (all, year) = ParseSeason(season);
        if (all) return null;
        if (year is int explicitYear) return explicitYear;

        return await DefaultSeasonAsync(rows);
    }

    /// <summary>
    /// Разбор <c>?season=</c> — один на ключ кэша и на выбор сезона: <c>all</c> в любом регистре,
    /// год без знака и пробелов в разумных пределах, остальное — умолчание. Сырой параметр в
    /// ключе плодил записи на каждое написание (<c>ALL</c>, <c>02025</c>, <c>abc1</c>).
    /// </summary>
    private static (bool All, int? Year) ParseSeason(string? season)
    {
        if (string.Equals(season?.Trim(), AllSeasons, StringComparison.OrdinalIgnoreCase)) return (true, null);
        if (int.TryParse(season?.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var year)
            && year is >= 1900 and <= 2200)
            return (false, year);
        return (false, null);
    }

    /// <summary>Сезон в ключе кэша — уже разобранный: год, <c>all</c> или <c>default</c>.</summary>
    private static string SeasonKey(string? season) => ParseSeason(season) switch
    {
        (true, _) => AllSeasons,
        (_, int year) => year.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => "default",
    };

    /// <summary>
    /// Сезон по умолчанию для СПИСКОВ (сводка, лучшие времена, возраст в шапке) — сезон
    /// последнего старта, тот же, на котором открывается карусель (решение Влада 26.10.2026).
    /// </summary>
    private Task<int?> DefaultSeasonAsync(IReadOnlyList<SeasonSwimRow> rows)
    {
        if (rows.Count == 0) return Task.FromResult<int?>(null);
        var seasons = SwimmerPageBuilder.Seasons(rows, SeasonMath.CurrentStartYear());
        return Task.FromResult(seasons.FirstOrDefault(s => s.IsDisplayDefault)?.Season);
    }

    /// <summary>
    /// Сезон по умолчанию для СЕЗОННЫХ РЕЙТИНГОВ (места среди ровесников) — витринный, приземлённый
    /// на сезоны, где пловец плавал: до зимнего чемпионата первый старт нового сезона за «лучший
    /// в сезоне» не выдаём (docs/season-boundary-rule.md). Нет заплывов в витринном — ближайший
    /// сезон СТАРШЕ него, иначе самый свежий.
    /// </summary>
    private async Task<int?> RanksDefaultSeasonAsync(IReadOnlyList<SeasonSwimRow> rows)
    {
        if (rows.Count == 0) return null;
        var showcase = await _showcase.CurrentStartYearAsync();
        var seasons = rows.Select(SeasonAggregator.SeasonOf).Distinct().OrderByDescending(s => s).ToList();
        return seasons.Contains(showcase) ? showcase
            : seasons.FirstOrDefault(s => s < showcase) is int older and > 0 ? older
            : seasons[0];
    }
}
