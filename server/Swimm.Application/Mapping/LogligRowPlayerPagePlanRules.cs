using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>Наша личная строка без игрока loglig — кого ищет ночной шаг страниц (П2).</summary>
/// <param name="Gender">male / female; иное (none, пусто) — пол не сужает.</param>
public sealed record LogligPageWanted(string StyleName, string Distance, string? Gender);

/// <summary>
/// П2 (решение Влада 10.12.2026, docs/plans/loglig-2b-night-queue-spec.md §6): ночью читаются только страницы дисциплин, где
/// плыл пловец без loglig-id. Отбор нарочно грубый — стиль + дистанция + пол, без возраста и даты: лишняя страница
/// дешевле пропущенного пловца. Эстафеты мимо (шаг игроков их не пишет). Порядок — программа. Чистая функция.
/// </summary>
public static class LogligRowPlayerPagePlanRules
{
    /// <summary>Номера дисциплин сетки, которые стоит прочитать, в порядке программы (без повторов).</summary>
    public static IReadOnlyList<int> Plan(IReadOnlyList<LogligDisciplineGridRowDto> grid, IReadOnlyCollection<LogligPageWanted> wanted)
    {
        if (wanted.Count == 0) return [];
        var keys = wanted
            .Select(w => (Style: Style(w.StyleName), Distance: Distance(w.Distance), Gender: Gender(w.Gender)))
            .Distinct()
            .ToList();

        var pages = new List<int>();
        foreach (var d in grid)
        {
            if (d.IsRelay || pages.Contains(d.DisciplineId)) continue;
            var style = Style(d.StyleName);
            var distance = Distance(d.Distance);
            var gender = Gender(d.Gender);
            if (style.Length == 0 || distance.Length == 0) continue;
            if (keys.Any(k => k.Style == style && k.Distance == distance
                              && (k.Gender is null || gender is null || k.Gender == gender)))
                pages.Add(d.DisciplineId);
        }
        return pages;
    }

    /// <summary>
    /// Стиль сетки — в форме наших строк: комплекс у нас <c>individual_medley</c>, сетка может дать «medley»
    /// (тот же словарь, что у доклейки промежуточных — <c>LogligRelaySplitProvider.ParserStyleOf</c>).
    /// </summary>
    internal static string Style(string? style)
    {
        var s = (style ?? "").Trim().ToLowerInvariant();
        return s.Contains("medley", StringComparison.Ordinal) ? "individual_medley" : s;
    }

    internal static string Distance(string? distance) => (distance ?? "").Trim().ToUpperInvariant();

    /// <summary>
    /// male / female; всё прочее — «пол неизвестен», не сужает. У мастерсов сетка отдаёт none (категория «מאסטרס נ 25-29»):
    /// тогда страница берётся при любом поле искомой строки — лишняя страница дешевле пропущенного пловца.
    /// </summary>
    internal static string? Gender(string? gender) => gender?.Trim().ToLowerInvariant() switch
    {
        "male" => "male",
        "female" => "female",
        _ => null,
    };
}
