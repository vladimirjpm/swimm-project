using System.Globalization;
using System.Text.RegularExpressions;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Что написано в ячейке: место, статус, время, рождение, время реакции. Единственное место этих правил —
/// ими пользуются и колонки (<see cref="SplashColumns"/>), и рамка страницы (<see cref="SplashPageFrame"/>),
/// и сами строки (<see cref="SplashResultsParser"/>). Разряды — <see cref="SplashRank"/>.
/// </summary>
internal static partial class SplashCellText
{
    // ── место и статус ───────────────────────────────────────────────────────────────────────

    /// <summary>«15.» → 15; null — это не место.</summary>
    public static int? Place(string t) =>
        PlaceRx().Match(t) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    /// <summary>Отметка вместо места; «dsq full» (Казань 2018) — снят со всего турнира. Null — не статус.</summary>
    public static string? Status(string t) =>
        StatusRx().IsMatch(t) ? t : t.Equals("dsq full", StringComparison.OrdinalIgnoreCase) ? "DSQ" : null;

    public static bool IsPlaceOrStatus(string t) => PlaceRx().IsMatch(t) || StatusRx().IsMatch(t);

    /// <summary>Место или статус слитно с тем, что дальше: «1.ПЕРВЫЙ Глеб», «1.Волна», «DSQПЕРВЫЙ, Глеб».</summary>
    public static bool TrySplitPlace(string t, out string place, out string rest)
    {
        var m = GluedPlaceRx().Match(t);
        (place, rest) = (m.Groups[1].Value, m.Groups[2].Value);
        return m.Success;
    }

    // ── рождение и даты ──────────────────────────────────────────────────────────────────────

    /// <summary>Год рождения двумя или четырьмя цифрами.</summary>
    public static bool IsYear(string t) => YearRx().IsMatch(t);

    /// <summary>Рождение: год или (с 2025) полная дата.</summary>
    public static bool IsBirth(string t) => IsYear(t) || IsDate(t);

    public static bool IsDate(string t) => DateRx().IsMatch(t);

    /// <summary>«2008» → 2008; «08» → 2008, «98» → 1998: две цифры — не позже года старта.</summary>
    public static int Year(string t, DateOnly? eventDate)
    {
        var year = int.Parse(t, CultureInfo.InvariantCulture);
        if (t.Length == 4) return year;
        return year <= (eventDate?.Year ?? DateTime.UtcNow.Year) % 100 ? 2000 + year : 1900 + year;
    }

    /// <summary>«02.12.2023»; Руза 2023 печатает год двумя цифрами — «02.12.23».</summary>
    public static DateOnly? Date(string t) =>
        DateOnly.TryParseExact(t, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static readonly string[] DateFormats = ["dd.MM.yyyy", "dd.MM.yy"];

    /// <summary>Год слитно с длинным именем: «ДЛИННОФАМИЛЬНАЯ, Елизавета2004».</summary>
    public static bool TrySplitYear(string t, out string name, out string year)
    {
        var m = GluedYearRx().Match(t);
        (name, year) = (m.Groups[1].Value, m.Groups[2].Value);
        return m.Success;
    }

    // ── время ────────────────────────────────────────────────────────────────────────────────

    public static bool IsTime(string t) => TimeRx().IsMatch(t);

    /// <summary>«31.81» / «1:10.25» / «10:02.33» → сотые секунды.</summary>
    public static int? Centis(string t)
    {
        var m = TimeRx().Match(t);
        if (!m.Success) return null;
        var minutes = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        return (minutes * 60 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) * 100
               + int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>Сотые секунды → «31.81» / «1:10.25».</summary>
    public static string FormatCentis(int centis) => centis >= 6000
        ? string.Create(CultureInfo.InvariantCulture, $"{centis / 6000}:{centis % 6000 / 100:00}.{centis % 100:00}")
        : string.Create(CultureInfo.InvariantCulture, $"{centis / 100}.{centis % 100:00}");

    // ── время реакции ────────────────────────────────────────────────────────────────────────

    public static bool IsReaction(string t) => ReactionRx().IsMatch(t);

    /// <summary>«+0,66» → 0.66.</summary>
    public static decimal Reaction(string t) =>
        decimal.Parse(t.Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    /// <summary>Длинная команда упирается в колонку R.T., и реакция печатается вплотную: «г. Кемерово+0,69».</summary>
    public static bool TrySplitReaction(string t, out string team, out decimal reaction)
    {
        var m = GluedReactionRx().Match(t);
        (team, reaction) = m.Success ? (t[..m.Index].TrimEnd(), Reaction(m.Value)) : (t, 0);
        return m.Success;
    }

    [GeneratedRegex(@"^(\d{1,3})\.$")]
    private static partial Regex PlaceRx();

    [GeneratedRegex(@"^(?:DSQ|DNS|DNF|EXH|WDR|DQ)$")]
    private static partial Regex StatusRx();

    [GeneratedRegex(@"^(\d{1,3}\.|DSQ|DNS|DNF|EXH|WDR)([\p{L}""«'].*)$")]
    private static partial Regex GluedPlaceRx();

    [GeneratedRegex(@"^(?:(?:19|20)\d{2}|\d{2})$")]
    private static partial Regex YearRx();

    [GeneratedRegex(@"^\d{2}\.\d{2}\.\d{4}$")]
    private static partial Regex DateRx();

    [GeneratedRegex(@"^(.*\p{L})((?:19|20)\d{2})$")]
    private static partial Regex GluedYearRx();

    [GeneratedRegex(@"^(?:(\d{1,2}):)?(\d{1,2})\.(\d{2})$")]
    private static partial Regex TimeRx();

    [GeneratedRegex(@"^[+-]\d{1,2},\d{2}$")]
    private static partial Regex ReactionRx();

    [GeneratedRegex(@"(?<=\S)\s?[+-]\d,\d{2}$")]
    private static partial Regex GluedReactionRx();
}
