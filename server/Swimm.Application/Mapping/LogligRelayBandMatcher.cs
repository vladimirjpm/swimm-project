using System;
using System.Collections.Generic;
using System.Linq;

namespace Swimm.Application.Mapping;

/// <summary>Эстафетная строка, как она уже лежит у нас (из PDF-импорта).</summary>
/// <param name="TimeMs">null — команда без времени (DQ/NS/DNF).</param>
/// <param name="Heat">Заплыв и дорожка — различают команды БЕЗ времени одного клуба (см. Key).</param>
public sealed record RelayRowInDb(
    long ResultId,
    string StyleName,
    string Distance,
    string Club,
    int? TimeMs,
    int? Position,
    string Gender,
    string EventStyleAge,
    string AgeGroup,
    int? OfficialClubPoints,
    int? Heat = null,
    int? Lane = null);

/// <summary>
/// Эстафетная строка пособытийного источника. Пол и полоса взяты из ШАПКИ события
/// («4X50 מעורב שליחים - בנות 14-15»), а не из подзаголовка секции: секция у всех четырёх
/// эстафетных событий 1581 подписана «גמר ישיר - נשים 19-99», хотя плывут дети 14-15.
/// </summary>
public sealed record RelayRowFromSource(
    string StyleName,
    string Distance,
    string Club,
    int? TimeMs,
    int? Position,
    string Gender,
    string Band,
    int OfficialClubPoints,
    int? Heat = null,
    int? Lane = null);

/// <summary>Что меняется в одной строке. Поля «до» нужны отчёту dry-run.</summary>
public sealed record RelayBandChange(
    long ResultId,
    string Club,
    string StyleName,
    string Distance,
    string GenderBefore, string GenderAfter,
    string BandBefore, string BandAfter,
    int? PositionBefore, int? PositionAfter,
    int? OfficialBefore, int OfficialAfter)
{
    /// <summary>Строка, у которой хоть одно поле отличается, — только такие и пишутся в БД.</summary>
    public bool HasChanges =>
        GenderBefore != GenderAfter
        || BandBefore != BandAfter
        || PositionBefore != PositionAfter
        || OfficialBefore != OfficialAfter;
}

/// <summary>План ремонта. Применять можно только план без <see cref="Problems"/>.</summary>
public sealed record RelayBandPlan(
    IReadOnlyList<RelayBandChange> Changes,
    IReadOnlyList<string> Problems)
{
    public bool CanApply => Problems.Count == 0;
}

/// <summary>
/// Сопоставление эстафетных строк пособытийного источника loglig с нашими строками того же
/// соревнования (docs/data-integrity.md §10, ремонт полос 1581).
///
/// Зачем. PDF-экспорт печатает эстафеты одной сквозной дисциплиной: пол «none», места
/// 1…48 через все возрастные полосы. Организатор же считает зачёт по полосам — у 1581 это
/// четыре события «4X50 מעורב/חופשי שליחים - בנות 14-15 / בנים 15-16», и очки достаются
/// топ-20 КАЖДОЙ полосы. Из-за сквозных мест мы платили 884 очка вместо 1766.
///
/// Почему не переимпорт эстафет с сайта, а точечная правка полей. Состав команды у нас уже
/// есть (<c>RelayMembers</c> из PDF, привязка ног к пловцам); импорт заново пересоздал бы
/// строки и ноги, а вместе с ними — ссылки, медиа и ключи upsert (рецидив И-4). Полосу же
/// источник печатает явно, и это единственное, чего протоколу не хватает.
///
/// Ключ сопоставления — <b>стиль + дистанция + клуб + время</b>. Проверено на 1581: среди
/// 95 строк такие пары уникальны с обеих сторон, включая четыре команды без времени
/// (DQ/NS у них в разных клубах). Уникальность проверяется КАЖДЫЙ раз: неоднозначность
/// делает план неприменимым целиком, а не «сматчим что получится» — частично разложенные
/// полосы дали бы кривые места, как у <c>RelayBandReconstructor</c> (всё или ничего).
///
/// Чистая функция: на входе две плоские выборки, на выходе план. Ни сети, ни БД.
/// </summary>
public static class LogligRelayBandMatcher
{
    /// <summary>
    /// Эстафетное событие ещё не проплыто: у источника нет ни одной команды с временем.
    /// Бывает у идущего соревнования (16891, 05.11.2026): страница уже есть, а в ней только
    /// заявленные команды без результата, по две у клуба — ключ «клуб + no-time» дублируется,
    /// и весь план становился неприменимым из-за событий, которых ещё не было. Чинить в таком
    /// событии нечего, у нас его строк тоже нет — пропускаем целиком. Событие, где время есть
    /// хоть у одной команды, идёт в матчинг как обычно, вместе со своими DQ/NS.
    /// </summary>
    public static bool IsNotSwumYet(IEnumerable<int?> teamTimesMs) =>
        !teamTimesMs.Any(t => t is not null);

    /// <summary>
    /// Место по всей эстафете, а не внутри секции страницы. loglig раскладывает событие
    /// «4X50 מעורב שליחים - נשים 13-99» на секции «כללי», «בנות 14», «בנות 15»… и в каждой
    /// нумерует с 1 — у одного события выходило пять первых мест (событие 60, 01.12.2026).
    /// Регламент же считает эстафету одним событием: место — среди всех команд по времени.
    /// Равное время — равное место, следующее пропускается (1, 2, 2, 4); команда без времени
    /// места не получает. Индексы результата совпадают с индексами входа.
    /// </summary>
    public static IReadOnlyList<int?> RankWholeEvent(IReadOnlyList<int?> teamTimesMs)
    {
        var timed = teamTimesMs.Where(t => t is not null).Select(t => t!.Value).ToList();
        return teamTimesMs
            .Select(t => t is int ms ? 1 + timed.Count(other => other < ms) : (int?)null)
            .ToList();
    }

    public static RelayBandPlan Build(
        IReadOnlyList<RelayRowFromSource> source,
        IReadOnlyList<RelayRowInDb> db)
    {
        var problems = new List<string>();

        var sourceByKey = Index(source, r => Key(r.StyleName, r.Distance, r.Club, r.TimeMs, r.Heat, r.Lane),
            key => problems.Add($"источник: две строки с одним ключом {key}"));
        var dbByKey = Index(db, r => Key(r.StyleName, r.Distance, r.Club, r.TimeMs, r.Heat, r.Lane),
            key => problems.Add($"база: две строки с одним ключом {key}"));

        foreach (var key in sourceByKey.Keys.Where(k => !dbByKey.ContainsKey(k)))
            problems.Add($"строка источника без пары в базе: {key}");
        foreach (var key in dbByKey.Keys.Where(k => !sourceByKey.ContainsKey(k)))
            problems.Add($"строка базы без пары у источника: {key}");

        var changes = new List<RelayBandChange>();
        foreach (var (key, src) in sourceByKey)
        {
            if (!dbByKey.TryGetValue(key, out var ours)) continue;

            // Команда без времени места не занимает — как у индивидуальных дисквалификаций
            // и как в RelayBandReconstructor. Источник ставит DQ-строкам номер по порядку
            // (у 1581 это 20, 20, 22, 26), но очков за него не платит, и наш движок правил
            // не должен видеть там места вовсе: TimeFail — не единственная защита.
            var position = src.TimeMs is null ? null : src.Position;

            // Известный пол (male/female/mixed) на «none» источника не меняем: none — это «не
            // знаем», а не поправка (Э4). Смешанную, выведенную по составу, иначе стёрло бы.
            var genderAfter = src.Gender is null or "" or "none" && ours.Gender is "male" or "female" or "mixed"
                ? ours.Gender
                : src.Gender;

            changes.Add(new RelayBandChange(
                ours.ResultId, ours.Club, ours.StyleName, ours.Distance,
                ours.Gender, genderAfter,
                ours.EventStyleAge, src.Band,
                ours.Position, position,
                ours.OfficialClubPoints, src.OfficialClubPoints));
        }

        return new RelayBandPlan(
            changes.OrderBy(c => c.StyleName, StringComparer.Ordinal)
                .ThenBy(c => c.BandAfter, StringComparer.Ordinal)
                .ThenBy(c => c.PositionAfter ?? int.MaxValue)
                .ToList(),
            problems);
    }

    private static Dictionary<string, T> Index<T>(
        IReadOnlyList<T> rows, Func<T, string> keyOf, Action<string> onDuplicate)
    {
        var index = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var key = keyOf(row);
            if (!index.TryAdd(key, row)) onDuplicate(key);
        }
        return index;
    }

    /// <summary>
    /// Ключ строки. Время — в миллисекундах, а не текстом: источник печатает «01:57.00»,
    /// PDF — «01:57.0», и посимвольное сравнение теряло бы такие пары.
    ///
    /// Команде БЕЗ времени ключ добавляет заплыв и дорожку: у одного клуба их бывает несколько в
    /// одной дисциплине, и в разных полосах (16862, 28.11.2026: מכבי קרית ביאליק — DQ у девочек
    /// 12-15 в 3/4 и 3/6 и у мальчиков 12-15 в 2/3), — «клуб + no-time» сорвал бы весь план, а пара
    /// наугад дала бы чужую полосу. Заплыв и дорожку источник и PDF печатают одни и те же. Команде
    /// со временем они не нужны: время её и так различает, а ключ остаётся прежним.
    /// </summary>
    private static string Key(string style, string distance, string club, int? timeMs, int? heat, int? lane) =>
        $"{style.ToLowerInvariant()}|{distance.ToLowerInvariant()}|{NormalizeClub(club)}|" +
        (timeMs?.ToString() ?? (heat > 0 && lane > 0 ? $"no-time|{heat}/{lane}" : "no-time"));

    /// <summary>
    /// Имя клуба у источника и в базе пишется одинаково, но апострофы бывают разными
    /// символами («מוניר אבו ח'ליס») — приводим к ивритскому гершу, как это уже делает
    /// сопоставление имён пловцов. Пробелы схлопываются: в HTML их печатает вёрстка.
    /// Порядок слов не важен: латинское имя клуба страница и PDF пишут по-разному
    /// («Eilat Swimming» против «Swimming Eilat», 16891, 05.11.2026) — тот же набор слов.
    /// </summary>
    private static string NormalizeClub(string club) =>
        string.Join(' ', club
            .Replace('\'', '׳').Replace('’', '׳').Replace('‘', '׳').Replace('`', '׳')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => w.ToLowerInvariant())
            .Order(StringComparer.Ordinal));
}
