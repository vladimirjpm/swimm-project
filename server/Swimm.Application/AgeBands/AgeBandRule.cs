using System.Globalization;
using Swimm.Domain;

namespace Swimm.Application.AgeBands;

/// <summary>
/// В какую возрастную полосу попадает строка результата — ОДНО правило на клубный зачёт по
/// категориям (<c>/api/club-summary?ageBand=</c>, кнопки таба Clubs) и на поле <c>age_band</c>
/// строки <c>/api/results</c> (разбор клуба справа). Решения Влада 28–29.11.2026:
/// <list type="bullet">
/// <item>Возраст — в сезоне (<see cref="SeasonMath.AgeInSeason"/>: год окончания сезона − год
/// рождения), как везде в проекте.</item>
/// <item>Эстафета — по САМОМУ СТАРШЕМУ участнику (как у рекордов,
/// <c>CompetitionRecordsDetector.RelayCandidateKeys</c>), и только если известны годы рождения
/// всех ног; иначе полосы нет — эстафета видна только в «All».</item>
/// <item>Год рождения неизвестен — полосы нет.</item>
/// </list>
/// Исключение — страна, чьё правило складывает очки пловцов из протокола
/// (<c>ClubScoringMethods.SwimmerPoints</c>, Россия; просьба Влада 22.12.2026): там группу строки
/// печатает сам протокол, по ней он и начисляет очки, — см. <see cref="ProtocolBand"/>.
///
/// Полоса — срез «сколько очков клуб набрал пловцами этого возраста»: места и очки строки не
/// пересчитываются, поэтому сумма полос равна общему зачёту (минус строки без полосы).
///
/// Чистая функция: ни БД, ни сети. Лестницу полос даёт таблица <c>Categories</c>.
/// </summary>
public static class AgeBandRule
{
    /// <summary>Ног в эстафете: меньше — состав неполный, возраст команды не угадываем.</summary>
    public const int RelayLegs = 4;

    /// <summary>Приставка категории смешанной эстафеты (<c>mix-12-13</c>).</summary>
    private const string MixPrefix = "mix-";

    /// <summary>
    /// Возрастная группа, напечатанная в протоколе (<c>Results.EventCategory</c>): «12-13» → 12–13,
    /// «9» → 9, эстафета «mix-12-13» — та же группа 12–13. У стартов группы разные (12–13 в 2026
    /// году, 11–13 в 2025), поэтому список нигде не записан. null — категория не возрастная.
    /// </summary>
    public static AgeBand? ProtocolBand(string? eventCategory)
    {
        var text = eventCategory?.Trim() ?? "";
        if (text.StartsWith(MixPrefix, StringComparison.OrdinalIgnoreCase)) text = text[MixPrefix.Length..];

        var parts = text.Split('-');
        if (parts.Length > 2 || !TryAge(parts[0], out var min)) return null;
        var max = min;
        if (parts.Length == 2 && (!TryAge(parts[1], out max) || max < min)) return null;

        return min == max
            ? new AgeBand($"{min}", $"{min}", min, max)
            : new AgeBand($"{min}-{max}", $"{min}–{max}", min, max);
    }

    private static bool TryAge(string text, out int age) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out age) && age is > 0 and < 120;

    /// <summary>Лестница по возрастанию низа полосы — порядок кнопок и разбора.</summary>
    public static IReadOnlyList<AgeBand> Ladder(IEnumerable<AgeBand> bands) =>
        bands.OrderBy(b => b.MinAge).ThenBy(b => b.Key, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Возраст строки в сезоне: личный заплыв — пловца, эстафета — старшего из ног.
    /// null — возраст неизвестен (нет года рождения, состав эстафеты неполный).
    /// </summary>
    public static int? RowAge(
        DateTime competitionDate, bool isRelay, int birthYear, IReadOnlyCollection<int>? memberBirthYears)
    {
        var startYear = SeasonMath.StartYearOf(competitionDate);
        if (!isRelay) return SeasonMath.AgeInSeason(startYear, birthYear);

        if (memberBirthYears is not { Count: >= RelayLegs } || memberBirthYears.Any(y => y <= 0))
            return null;
        // Старший — наименьший год рождения.
        return SeasonMath.AgeInSeason(startYear, memberBirthYears.Min());
    }

    /// <summary>
    /// Ключ полосы для возраста; null — возраст неизвестен или ни в одну полосу не лёг.
    /// Если полосы перекрываются (открытые Adults 18+ и Masters 25+), побеждает старшая — та, у
    /// которой низ выше: так каждый возраст попадает ровно в одну полосу. Младше нижней полосы
    /// (семилетка при Kids от 8) — в нижнюю: она подписана «≤10», а не «8–10».
    /// </summary>
    public static string? BandOf(int? age, IReadOnlyList<AgeBand> ladder)
    {
        if (age is not int a || ladder.Count == 0) return null;

        AgeBand? hit = null;
        foreach (var b in ladder)
            if (a >= b.MinAge && (b.MaxAge is null || a <= b.MaxAge) && (hit is null || b.MinAge > hit.MinAge))
                hit = b;

        if (hit is null)
        {
            var lowest = ladder.MinBy(b => b.MinAge)!;
            if (a < lowest.MinAge) hit = lowest;
        }

        return hit?.Key;
    }

    /// <summary>Полоса строки результата: <see cref="RowAge"/> → <see cref="BandOf(int?, IReadOnlyList{AgeBand})"/>.</summary>
    public static string? BandOf(
        DateTime competitionDate, bool isRelay, int birthYear, IReadOnlyCollection<int>? memberBirthYears,
        IReadOnlyList<AgeBand> ladder) =>
        BandOf(RowAge(competitionDate, isRelay, birthYear, memberBirthYears), ladder);

    /// <summary>
    /// Подпись кнопки: возраст, который полоса реально собирает на этой лестнице. Верх — до
    /// следующей полосы (или свой MaxAge, если он ниже), поэтому подпись всегда совпадает с
    /// <see cref="BandOf(int?, IReadOnlyList{AgeBand})"/>: нижняя — «≤10», средние — «11–14»,
    /// открытая сверху — с названием категории, «Masters 25+» (голое «25+» читается загадкой).
    /// </summary>
    public static string Label(AgeBand band, IReadOnlyList<AgeBand> ladder)
    {
        var ordered = Ladder(ladder);
        var i = ordered.ToList().FindIndex(b => b.Key == band.Key);
        int? top = band.MaxAge;
        if (i >= 0 && i + 1 < ordered.Count)
        {
            var beforeNext = ordered[i + 1].MinAge - 1;
            top = top is int t ? Math.Min(t, beforeNext) : beforeNext;
        }

        if (top is null) return $"{band.Name} {band.MinAge}+";
        if (i == 0) return $"≤{top}";
        return band.MinAge == top ? $"{band.MinAge}" : $"{band.MinAge}–{top}";
    }
}
