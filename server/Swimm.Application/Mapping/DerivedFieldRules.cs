using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Реестр НАШИХ выводов в ответах читающего API — то, что ступень 2 «без наших выводов» защиты от выкачки
/// (З3б, <c>docs/plans/api-scrape-protection-plan.md</c>) отдаёт пустым. Единственное место: контроллеры о ступени
/// не знают, урезает готовый ответ <c>Swimm.API/Hosting/DerivedFieldStripper</c>.
/// <para><b>Деление — ровно правило Р76</b> (<c>docs/data-integrity.md</c>): напечатанное в протоколе остаётся всегда —
/// время, место, медаль, очки протокола (FINA и клубные), имена, клуб, год, заплыв, дорожка, промежуточные. Наше —
/// уровень, BEST/PB/SB, рекорды и их марки, Best swim, High Point, рейтинги и места среди сверстников, H2H, «рекорды
/// клуба» — уходит.</para>
/// <para><b>Почему маршрут + путь, а не имя поля.</b> Имена пересекаются: <c>rank</c> — наш у рангов сезона и место
/// клуба в протокольном зачёте у клуба; <c>place</c> — наше в списке Season best и протокольное в карточке заплыва;
/// <c>points</c> — очки протокола почти везде. Поэтому правило называет конкретный ответ и путь в нём.</para>
/// <para><b>Почему нейтральное значение, а не удаление.</b> Клиент типизирует многие поля обязательными
/// (<c>is_pb</c>, <c>high_point_awards</c>, <c>rows</c>) и обращается к ним без проверки. Пустой массив, <c>0</c>,
/// <c>false</c> или <c>null</c> страница переживает как «нет данных»; отсутствующее поле — нет.</para>
/// <para><b>Уровень</b> считает клиент из таблицы нормативов (<c>/api/normative-standards</c>), бейдж SB у строки
/// протокола — из <c>/api/season-best/table</c>: эти ответы пустеют целиком, иначе урезание строк ничего не дало бы.
/// Справочник рекордов (<c>/api/records</c>) — данные федерации, не наши: остаётся; уходит только наш флаг
/// <c>pending_update</c> («Update pending», 07.12.2026).</para>
/// Тест <c>DerivedFieldRulesTests</c> сверяет каждый путь с полями DTO: опечатка или переименование поля — красный тест.
/// </summary>
public static class DerivedFieldRules
{
    /// <summary>Чем заменяется значение.</summary>
    public enum Neutral
    {
        /// <summary>Пусто того же вида: массив → <c>[]</c>, объект → <c>{}</c>, число → <c>0</c>, логическое → <c>false</c>, строка → <c>""</c>.</summary>
        Empty,
        /// <summary><c>null</c> — для необязательных полей («нет рекорда», «нет Best swim»).</summary>
        Null,
    }

    /// <summary>
    /// Правило: в ответе маршрута <paramref name="Route"/> значение по пути <paramref name="Path"/> заменить на
    /// <paramref name="Neutral"/>.
    /// </summary>
    /// <param name="Route">Шаблон пути запроса: сегменты <c>{…}</c> — любое значение; регистр не важен, строка запроса не смотрится.</param>
    /// <param name="Path">Путь в JSON через точку: <c>$</c> — весь ответ, <c>x[]</c> — каждый элемент массива <c>x</c>,
    /// <c>[]</c> первым сегментом — каждый элемент ответа-массива. Имена — как в JSON (<c>JsonPropertyName</c>).</param>
    /// <param name="Root">Тип ответа — по нему тест проверяет путь.</param>
    /// <param name="What">Что это за вывод — для доки и страницы админки.</param>
    public sealed record Rule(string Route, string Path, Neutral Neutral, Type Root, string What);

    private const string ResultRow = "марка строки протокола";

    /// <summary>Наши выводы в строке протокола (<see cref="ResultDto"/>) — одинаковы во всех ответах, где строка есть.</summary>
    private static readonly (string Field, string What)[] ResultRowFields =
    [
        ("record", ResultRow + ": рекорд, установленный заплывом"),
        ("is_best_result", ResultRow + ": BEST — лучший заплыв пловца за событие"),
        ("best_time_ms", ResultRow + ": лучшее время пловца за событие"),
        ("combined_place", ResultRow + ": место в объединённом зачёте Combine All Results (наш сравнительный вид)"),
        ("combined_club_points", ResultRow + ": клубные очки по объединённому месту"),
    ];

    private static IEnumerable<Rule> ResultRows(string route, string prefix, Type root) =>
        ResultRowFields.Select(f => new Rule(route, prefix + f.Field, Neutral.Null, root, f.What));

    /// <summary>Несколько полей одного ответа, все — <see cref="Neutral.Empty"/>: объект остаётся, числа в нём — нули.</summary>
    private static IEnumerable<Rule> Each(string route, Type root, string what, params string[] paths) =>
        paths.Select(p => new Rule(route, p, Neutral.Empty, root, what));

    /// <summary>Все правила. Порядок не важен: пути одного ответа не вложены друг в друга.</summary>
    public static IReadOnlyList<Rule> All { get; } =
    [
        // ---- Входы клиентских выводов: уровень и бейдж SB ----
        new("/api/normative-standards", "$", Neutral.Empty, typeof(IReadOnlyList<NormativeStandardDto>),
            "нормативы — из них клиент считает уровень пловца"),
        new("/api/season-best/table", "data", Neutral.Empty, typeof(SeasonBestTableDto),
            "лучшие времена сезона — из них клиент ставит бейдж SB строке протокола"),

        // ---- Строки протокола ----
        .. ResultRows("/api/results", "data[].", typeof(ResultsPageDto)),
        .. ResultRows("/api/results/{id}", "", typeof(ResultDto)),
        .. ResultRows("/api/hub-groups/{slug}/results", "data[].", typeof(ResultsPageDto)),

        // ---- Обзор соревнования ----
        new("/api/competition-overview", "best_swim", Neutral.Null, typeof(CompetitionOverviewDto), "Best swim"),
        new("/api/competition-overview", "best_swim_male", Neutral.Null, typeof(CompetitionOverviewDto), "Best swim, юноши"),
        new("/api/competition-overview", "best_swim_female", Neutral.Null, typeof(CompetitionOverviewDto), "Best swim, девушки"),
        new("/api/competition-overview", "high_point_awards", Neutral.Empty, typeof(CompetitionOverviewDto), "High Point"),
        new("/api/competition-overview", "records", Neutral.Empty, typeof(CompetitionOverviewDto), "New records — рекорды, найденные нашим детектором"),

        // ---- Пловец ----
        new("/api/swimmers/{id}", "recordsHeld", Neutral.Empty, typeof(SwimmerProfileDto), "сколько рекордов держит (сопоставление справочника по имени)"),
        new("/api/swimmers/{id}", "records", Neutral.Empty, typeof(SwimmerProfileDto), "рекорды, которые держит"),
        new("/api/swimmers/{id}/summary", "personalBests", Neutral.Empty, typeof(SwimmerSummaryDto), "число PB за сезон"),
        new("/api/swimmers/{id}/swims", "swims[].is_pb", Neutral.Empty, typeof(SwimmerSwimsResponseDto), "PB у заплыва"),
        new("/api/swimmers/{id}/swims", "swims[].is_sb", Neutral.Empty, typeof(SwimmerSwimsResponseDto), "SB у заплыва"),
        new("/api/swimmers/{id}/best-times", "$", Neutral.Empty, typeof(IReadOnlyList<SwimmerBestTimeDto>), "лучшие времена сезона по дисциплинам (SB)"),
        new("/api/swimmers/{id}/personal-bests", "$", Neutral.Empty, typeof(IReadOnlyList<SwimmerPersonalBestDto>), "PB и отрыв от рекордов клуба и страны"),
        new("/api/swimmers/{id}/records", "$", Neutral.Empty, typeof(IReadOnlyList<SwimmerHeldRecordDto>), "рекорды, которые держит"),
        new("/api/swimmers/{id}/progress", "points[].isPb", Neutral.Empty, typeof(SwimmerProgressDto), "PB на графике прогресса"),
        new("/api/swimmers/{id}/season-ranks", "rows", Neutral.Empty, typeof(SwimmerSeasonRankDto), "места среди сверстников"),
        new("/api/swimmers/{id}/season-best-titles", "total", Neutral.Empty, typeof(SwimmerSeasonBestTitlesDto), "число титулов «лучший в стране»"),
        new("/api/swimmers/{id}/season-best-titles", "seasons", Neutral.Empty, typeof(SwimmerSeasonBestTitlesDto), "титулы «лучший в стране» по сезонам"),
        new("/api/swimmers/{id}/compare", "rows", Neutral.Empty, typeof(SwimmerCompareDto), "H2H: дисциплины с разницей и марками"),
        new("/api/swimmers/{id}/compare", "sharedCount", Neutral.Empty, typeof(SwimmerCompareDto), "H2H: общих дисциплин"),
        new("/api/swimmers/{id}/compare", "mineFaster", Neutral.Empty, typeof(SwimmerCompareDto), "H2H: счёт"),
        new("/api/swimmers/{id}/compare", "rivalFaster", Neutral.Empty, typeof(SwimmerCompareDto), "H2H: счёт"),
        new("/api/swimmers/{id}/compare", "ties", Neutral.Empty, typeof(SwimmerCompareDto), "H2H: счёт"),
        new("/api/swimmers/{id}/compare", "mine.seasonBests", Neutral.Empty, typeof(SwimmerCompareDto), "H2H: число SB"),
        new("/api/swimmers/{id}/compare", "rival.seasonBests", Neutral.Empty, typeof(SwimmerCompareDto), "H2H: число SB"),
        .. Each("/api/swimmers/{id}/compare", typeof(SwimmerCompareDto), "H2H: число рекордов",
            "mine.records.national", "mine.records.age", "mine.records.masters",
            "rival.records.national", "rival.records.age", "rival.records.masters"),
        new("/api/athletes/career", "bestByStyle", Neutral.Empty, typeof(AthleteCareerDto), "лучшие времена карьеры (PB)"),

        // ---- Клуб ----
        new("/api/clubs/{id}/overview", "kpi.records", Neutral.Empty, typeof(ClubOverviewDto), "число рекордов клуба"),
        new("/api/clubs/{id}/overview", "kpi.season_bests", Neutral.Empty, typeof(ClubOverviewDto), "число SB клуба"),
        new("/api/clubs/{id}/overview", "top_swimmers", Neutral.Empty, typeof(ClubOverviewDto), "рейтинг пловцов клуба"),
        new("/api/clubs/{id}/season-best", "data", Neutral.Empty, typeof(ClubSeasonBestDto), "лучшие времена клуба за сезон"),
        new("/api/clubs/{id}/season-best", "total", Neutral.Empty, typeof(ClubSeasonBestDto), "лучшие времена клуба за сезон"),
        new("/api/clubs/{id}/record-wall", "data", Neutral.Empty, typeof(ClubRecordWallDto), "рекорды, сопоставленные клубу"),

        // ---- Season best и рейтинги рекордов ----
        new("/api/season-best", "data", Neutral.Empty, typeof(SeasonBestNationalDto), "лучшие в стране за сезон"),
        new("/api/season-best/list", "data", Neutral.Empty, typeof(SeasonBestListDto), "рейтинг сезона (места, отставание)"),
        new("/api/season-best/list", "total", Neutral.Empty, typeof(SeasonBestListDto), "рейтинг сезона"),
        new("/api/records/ranking", "rows", Neutral.Empty, typeof(RecordRankingDto), "рейтинг стран по рекорду, отставание от мирового"),
        new("/api/records", "[].pending_update", Neutral.Empty, typeof(IReadOnlyList<RecordDto>),
            "«Update pending»: национальный медленнее мирового своего пловца (сам справочник — данные федерации, остаётся)"),
        new("/api/records/compare", "rows", Neutral.Empty, typeof(RecordCompareDto), "сравнение рекордов двух стран"),
        .. Each("/api/records/compare", typeof(RecordCompareDto), "счёт сравнения рекордов",
            "score.compared", "score.a", "score.b", "score.tie", "score.a_only", "score.b_only"),

        // ---- Группа ----
        new("/api/hub-groups/{slug}", "bests", Neutral.Empty, typeof(HubGroupDetailsDto), "рекорды группы"),
        new("/api/hub-groups/{slug}", "season_bests", Neutral.Empty, typeof(HubGroupDetailsDto), "лучшие времена группы за сезон"),
        new("/api/hub-groups/{slug}", "standings", Neutral.Empty, typeof(HubGroupDetailsDto), "зачёт группы"),
        new("/api/hub-groups/{slug}", "highlights", Neutral.Empty, typeof(HubGroupDetailsDto), "главное группы (рекорды, медали)"),
        new("/api/hub-groups/{slug}", "competitions[].records", Neutral.Empty, typeof(HubGroupDetailsDto), "рекорды группы на старте"),
        .. ResultRows("/api/hub-groups/{slug}", "recent_results[].", typeof(HubGroupDetailsDto)),
        .. ResultRows("/api/hub-groups/{slug}", "last_start.rows[].", typeof(HubGroupDetailsDto)),
    ];

    private static readonly (string[] Segments, Rule Rule)[] Parsed =
        All.Select(r => (r.Route.Split('/', StringSplitOptions.RemoveEmptyEntries), r)).ToArray();

    /// <summary>Правила ответа по пути запроса (без строки запроса). Пусто — урезать в этом ответе нечего.</summary>
    public static IReadOnlyList<Rule> For(string? path)
    {
        if (string.IsNullOrEmpty(path)) return [];
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        List<Rule>? found = null;
        foreach (var (route, rule) in Parsed)
            if (Matches(route, segments)) (found ??= []).Add(rule);
        return found ?? (IReadOnlyList<Rule>)[];
    }

    private static bool Matches(string[] route, string[] path)
    {
        if (route.Length != path.Length) return false;
        for (var i = 0; i < route.Length; i++)
        {
            var r = route[i];
            if (r.Length > 1 && r[0] == '{' && r[^1] == '}') continue;
            if (!string.Equals(r, path[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}
