using System.Globalization;
using System.Text.RegularExpressions;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>Возрастная группа протокола → короткая подпись, которая ложится в <c>Results.EventCategory</c>.</summary>
internal static partial class SplashAgeGroup
{
    /// <summary>
    /// «Девушки 11-12 лет» → «11-12»; «15 лет и старше» → «15+»; «10 лет и младше» → «-10».
    /// До 2018 года группы печатали годами рождения: «Год рождения 2003 - 2004» в 2017-м — «13-14»,
    /// «2005 и моложе» — «-12».
    /// </summary>
    /// <param name="year">Год старта: возраст — по календарному году (<see cref="SplashImportMapper.Age"/>).</param>
    public static string Label(string? printed, int year)
    {
        if (string.IsNullOrWhiteSpace(printed)) return "";

        var ages = Numbers(BirthYearRx(), printed).Select(born => year - born).Order().ToList();
        if (ages.Count == 0) ages = Numbers(AgeRx(), printed);

        // «11-12 лет» — два числа через тире; второе число без тире к группе не относится.
        if (ages.Count > 1 && RangeRx().IsMatch(printed)) return $"{ages[0]}-{ages[1]}";
        if (ages.Count == 0) return printed.Trim();
        if (printed.Contains("старше", StringComparison.OrdinalIgnoreCase)) return $"{ages[0]}+";
        if (printed.Contains("младше", StringComparison.OrdinalIgnoreCase)
            || printed.Contains("молож", StringComparison.OrdinalIgnoreCase)) return $"-{ages[0]}";
        return $"{ages[0]}";
    }

    private static List<int> Numbers(Regex rx, string text) =>
        rx.Matches(text).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();

    [GeneratedRegex(@"\b(?:19|20)\d{2}\b")]
    private static partial Regex BirthYearRx();

    [GeneratedRegex(@"\d{1,2}")]
    private static partial Regex AgeRx();

    [GeneratedRegex(@"\d\s*[-–—]\s*\d")]
    private static partial Regex RangeRx();
}
