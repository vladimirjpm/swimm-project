using Swimm.Application.Mapping.MultiDay;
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
/// очки шкалы за ПРОТОКОЛЬНОЕ место секции. Где утро плывут БЕЗ деления по возрастам (заплыв общей
/// полосы «13-99»: предварительные 400, прямой финал 800/1500 — регламент зимы 12.2026), юниор
/// получает место по времени внутри своей возрастной группы — <see cref="OpenMorning"/>.</item>
/// <item><b>Взрослые</b> — общее место заплыва по времени, все возрасты вместе: среди вечернего
/// финала, а у дисциплины без вечера (800/1500 — один прямой финал) — среди всех её строк. Юниор,
/// попавший в вечерний финал или плывущий длинную дистанцию, приносит очки в оба зачёта.</item>
/// <item><b>Эстафеты</b> — место всей эстафеты × множитель правила; зачёт по возрасту полосы:
/// до 18 включительно («14-15», «15-16») — юниоры, иначе («13-99») — взрослые.</item>
/// </list>
/// Предварительные взрослых (утро «כללי») очков не приносят никому. Заплыв соблюдающих субботу
/// («mix-shabbat») своих мест не разыгрывает и очков не приносит: по регламенту это не событие,
/// а другое время старта для той же дистанции (И-88).
/// </summary>
public static class YouthAdultClubPoints
{
    /// <summary>Старший возраст, с которым эстафетная полоса ещё юниорская.</summary>
    private const int YouthMaxAge = 18;

    /// <summary>С этого возраста юниорская группа сдвоенная: «17 + 18 יחד».</summary>
    private const int YouthPairedFrom = 17;

    /// <summary>Очки каждой строки по зачётам: Id строки → (юниоры, взрослые).</summary>
    public static IReadOnlyDictionary<long, DivisionPoints> PointsForSet(
        PointRuleClubs rule, IEnumerable<ClubPointsContextRow> rows)
    {
        var source = rows.ToList();
        var points = source.ToDictionary(r => r.Id, _ => DivisionPoints.None);
        var all = source.Where(r => r.Category != ShabbatCategory).ToList();

        foreach (var relay in all.Where(r => r.IsRelay))
        {
            // Полоса эстафеты — та, что напечатана у СОБЫТИЯ. AgeGroup у строки бывает возрастом
            // самой команды («15-16» у взрослой эстафеты «14-99») — по нему взрослая эстафета
            // уходила в юниорский зачёт.
            var band = BandOf(relay.Category) is null ? relay.AgeGroup : relay.Category;
            var p = PointRulesClubsScoring.RelayPointsFor(rule, relay.Position, relay.TimeFail, isRelay: true);
            points[relay.Id] = IsYouthBand(band) ? new DivisionPoints(p, 0) : new DivisionPoints(0, p);
        }

        foreach (var discipline in all.Where(r => !r.IsRelay).GroupBy(r => r.Discipline))
        {
            foreach (var r in discipline.Where(r => r.Round == ResultRounds.TimedFinal && !IsOpenBand(r.Category)))
                points[r.Id] = new DivisionPoints(PointRulesClubsScoring.PointsFor(rule, r.Position, r.TimeFail), 0);

            var juniors = OpenMorning(discipline.ToList())
                .Where(r => !r.TimeFail && r.TimeMs > 0 && YouthGroup(r) is not null).ToList();
            foreach (var r in juniors)
            {
                var place = 1 + juniors.Count(o => YouthGroup(o) == YouthGroup(r) && o.TimeMs < r.TimeMs);
                points[r.Id] = new DivisionPoints(PointRulesClubsScoring.PointsFor(rule, place, timeFail: false), 0);
            }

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

    /// <summary>
    /// Утренние строки дисциплины, которые плыли без деления по возрастам: заплыв общей полосы
    /// («13-99», «14-99»). Если у дисциплины есть предварительные — это они (400: вечерний финал
    /// сюда не идёт), иначе прямой финал целиком (800/1500). У обычной дисциплины общая полоса
    /// утром — предварительные взрослых «19-99»: юниоров там нет, и пул ничего не даёт.
    /// </summary>
    private static IEnumerable<ClubPointsContextRow> OpenMorning(IReadOnlyList<ClubPointsContextRow> discipline)
    {
        var open = discipline.Where(r => IsOpenBand(r.Category)).ToList();
        return open.Any(r => r.HeatType == "prelim")
            ? open.Where(r => r.HeatType == "prelim")
            : open.Where(r => r.HeatType == "final");
    }

    /// <summary>
    /// Возрастная группа юниора в заплыве общей полосы; null — он в зачёте взрослых. Младший возраст
    /// полосы — это «+ год», допущенный ко взрослым (регламент: «בוגרות 2008 ומבוגרות יותר + שנתון
    /// 2014» при полосе «13-99»), юниоры начинаются со следующего. 17 и 18 лет — одна группа.
    /// </summary>
    private static int? YouthGroup(ClubPointsContextRow row)
    {
        if (row.Age is not { } age || BandOf(row.Category) is not { } band) return null;
        if (age <= band.Lower || age > YouthMaxAge) return null;
        return Math.Min(age, YouthPairedFrom);
    }

    /// <summary>«14-15», «15-16», «16» — юниорская полоса; «13-99», пусто, не число — взрослая.</summary>
    internal static bool IsYouthBand(string? ageGroup) => BandOf(ageGroup) is { } band && band.Upper <= YouthMaxAge;

    /// <summary>Общая полоса («13-99»): в ней плывут и юниоры, и взрослые. Пусто, «mix-…» — не полоса.</summary>
    internal static bool IsOpenBand(string? category) => BandOf(category) is { } band && band.Upper > YouthMaxAge;

    /// <summary>Границы полосы «15-16» / «16»; null — не возрастная полоса.</summary>
    private static (int Lower, int Upper)? BandOf(string? band)
    {
        if (string.IsNullOrWhiteSpace(band)) return null;
        var parts = band.Split('-', StringSplitOptions.TrimEntries);
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length > 2
            || !int.TryParse(parts[0], System.Globalization.NumberStyles.None, culture, out var lower)
            || !int.TryParse(parts[^1], System.Globalization.NumberStyles.None, culture, out var upper))
            return null;
        return (lower, upper);
    }

    /// <summary>Программа заплыва соблюдающих субботу («שומרי שבת מיקס»).</summary>
    private const string ShabbatCategory = MultiDayEventKey.MixShabbat;
}

/// <summary>Клубные очки одной строки по зачётам схемы «юниоры + взрослые».</summary>
public readonly record struct DivisionPoints(int Youth, int Adult)
{
    public static readonly DivisionPoints None = new(0, 0);

    /// <summary>Сумма зачётов — то, что видят места, считающие очки одним числом.</summary>
    public int Total => Youth + Adult;
}
