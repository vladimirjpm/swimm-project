using Swimm.Domain;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Клубные очки схемы <see cref="ClubPointDivisions.YouthAdult"/> — чемпионат «לנוער ובוגרים» с двумя
/// зачётами (регламент зимы 12.2024, loglig doc 2120 §22: «ניקוד יוענק לנוער במשחי הבוקר, לבוגרים
/// במשחי הערב»). Сверено с итоговыми таблицами федерации «ניקוד נוער/בוגרים סופי» события 60 —
/// docs/data-integrity.md, И-72.
///
/// <list type="bullet">
/// <item><b>Юниоры</b> — утренний прямой финал возрастной секции (<see cref="ResultRounds.TimedFinal"/>):
/// очки шкалы за ПРОТОКОЛЬНОЕ место секции.</item>
/// <item><b>Взрослые</b> — общее место заплыва по времени, все возрасты вместе: среди вечернего
/// финала, а у дисциплины без вечера (800/1500 — один прямой финал) — среди всех её строк. Юниор,
/// попавший в вечерний финал или плывущий длинную дистанцию, приносит очки в оба зачёта.</item>
/// <item><b>Эстафеты</b> — место всей эстафеты × множитель правила; зачёт по возрасту полосы:
/// до 18 включительно («14-15», «15-16») — юниоры, иначе («13-99») — взрослые.</item>
/// </list>
/// Предварительные взрослых (утро «כללי») очков не приносят никому.
/// </summary>
public static class YouthAdultClubPoints
{
    /// <summary>Старший возраст, с которым эстафетная полоса ещё юниорская.</summary>
    private const int YouthMaxAge = 18;

    /// <summary>Очки каждой строки по зачётам: Id строки → (юниоры, взрослые).</summary>
    public static IReadOnlyDictionary<long, DivisionPoints> PointsForSet(
        PointRuleClubs rule, IEnumerable<ClubPointsContextRow> rows)
    {
        var all = rows.ToList();
        var points = all.ToDictionary(r => r.Id, _ => DivisionPoints.None);

        foreach (var relay in all.Where(r => r.IsRelay))
        {
            var p = PointRulesClubsScoring.RelayPointsFor(rule, relay.Position, relay.TimeFail, isRelay: true);
            points[relay.Id] = IsYouthBand(relay.AgeGroup) ? new DivisionPoints(p, 0) : new DivisionPoints(0, p);
        }

        foreach (var discipline in all.Where(r => !r.IsRelay).GroupBy(r => r.Discipline))
        {
            foreach (var r in discipline.Where(r => r.Round == ResultRounds.TimedFinal))
                points[r.Id] = new DivisionPoints(PointRulesClubsScoring.PointsFor(rule, r.Position, r.TimeFail), 0);

            var timed = AdultPool(discipline.ToList()).Where(r => !r.TimeFail && r.TimeMs > 0).ToList();
            foreach (var r in timed)
            {
                var place = 1 + timed.Count(o => o.TimeMs < r.TimeMs);
                points[r.Id] = points[r.Id] with { Adult = PointRulesClubsScoring.PointsFor(rule, place, timeFail: false) };
            }
        }

        return points;
    }

    /// <summary>
    /// Строки, среди которых считается общее место взрослого зачёта. Вечер у дисциплины был, если
    /// есть возрастной финал (<see cref="ResultRounds.Final"/>) или утренние предварительные; тогда
    /// в счёт идёт только вечер. Иначе дисциплина разыграна одним прямым финалом — в счёт все.
    /// </summary>
    private static IEnumerable<ClubPointsContextRow> AdultPool(IReadOnlyList<ClubPointsContextRow> discipline)
    {
        var finals = discipline.Where(r => r.HeatType == "final").ToList();
        var hasEvening = discipline.Any(r => r.Round == ResultRounds.Final || r.HeatType == "prelim");
        return hasEvening
            ? finals.Where(r => r.Round is ResultRounds.Final or ResultRounds.FinalOpen)
            : finals;
    }

    /// <summary>«14-15», «15-16», «16» — юниорская полоса; «13-99», пусто, не число — взрослая.</summary>
    internal static bool IsYouthBand(string? ageGroup)
    {
        if (string.IsNullOrWhiteSpace(ageGroup)) return false;
        var upper = ageGroup.Split('-', StringSplitOptions.TrimEntries)[^1];
        return int.TryParse(upper, System.Globalization.CultureInfo.InvariantCulture, out var max) && max <= YouthMaxAge;
    }
}

/// <summary>Клубные очки одной строки по зачётам схемы «юниоры + взрослые».</summary>
public readonly record struct DivisionPoints(int Youth, int Adult)
{
    public static readonly DivisionPoints None = new(0, 0);

    /// <summary>Сумма зачётов — то, что видят места, считающие очки одним числом.</summary>
    public int Total => Youth + Adult;
}
