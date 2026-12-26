using System.Globalization;
using System.Text.RegularExpressions;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Рамка страницы — всё, что печатается вокруг таблиц: подвал (бассейн, место и даты, версия Splash)
/// и колонтитул. Отделяет её от строк протокола и достаёт из подвала сведения о старте.
/// </summary>
internal static partial class SplashPageFrame
{
    private const string Program = "Splash Meet Manager";

    /// <summary>Подвал страницы — строки не выше строки «Splash Meet Manager» больше чем на (pt).</summary>
    private const double FooterHeight = 32;

    /// <summary>
    /// Колонтитул (2015): название турнира и «Тестоград, 24 - 25 января 2015» вверху каждой страницы.
    /// Узнаём по повтору: строка стоит над первой шапкой дистанции хотя бы на половине страниц.
    /// </summary>
    public static IReadOnlySet<string> RunningTitles(IReadOnlyList<SplashPage> pages) => pages
        .SelectMany(p => p.Lines.TakeWhile(l => !SplashResultsParser.IsEventHeader(l)).Select(l => l.Text).Distinct())
        .GroupBy(t => t, StringComparer.Ordinal)
        .Where(g => g.Count() >= Math.Max(3, (pages.Count + 1) / 2))
        .Select(g => g.Key)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>Строки страницы без рамки; сведения из подвала дописывает в <paramref name="meet"/>.</summary>
    public static List<SplashLine> Body(SplashPage page, IReadOnlySet<string> titles, SplashMeet meet)
    {
        var program = page.Lines.FirstOrDefault(l => l.Cells.Any(c => c.Text.StartsWith(Program, StringComparison.Ordinal)));
        var body = new List<SplashLine>();
        var footer = new List<SplashLine>();
        foreach (var line in page.Lines.Where(l => !titles.Contains(l.Text)))
        {
            if (ReferenceEquals(line, program)) continue;
            // Своего подвала может не быть (Руза 2017, Брест 2018) — тогда вплотную к строке программы стоит таблица.
            var inFooter = program is not null && line.Y <= program.Y + FooterHeight && !BelongsToTable(line);
            (inFooter ? footer : body).Add(line);
        }

        if (program is not null && VersionRx().Match(program.Text) is { Success: true } version)
            meet.SplashVersion ??= version.Groups[1].Value;
        ReadFooter(footer, meet);
        return body;
    }

    /// <summary>
    /// Две строки над «Splash Meet Manager»: бассейн и место с датами. Раскладка плавает
    /// («ЦВВС …, 25 метров» / «г. Санкт-Петербург, 25-26 января 2020 г.» или «ДВВС "Руза"» /
    /// «Бассейн 25м»), поэтому храним обе левые ячейки как есть, а длину ищем в обеих.
    /// </summary>
    private static void ReadFooter(List<SplashLine> footer, SplashMeet meet)
    {
        for (var i = 0; i < footer.Count; i++)
        {
            var cells = footer[i].Cells;
            var left = cells[0].Text;
            // Длина бывает и справа («г. Санкт-Петербург | Бассейн 50 м.», СПб 2019) — ищем по всей строке.
            if (cells.Select(c => PoolRx().Match(c.Text)).FirstOrDefault(m => m.Success) is { } pool)
                meet.PoolLengthMeters ??= int.Parse(pool.Groups[1].Value, CultureInfo.InvariantCulture);
            if (i == 0) meet.Venue ??= left;
            else meet.PlaceAndDates ??= left;

            // Хронометраж — правая ячейка строки без адреса сайта («OMEGA ARES 21», «ALGE-TIMING»).
            if (cells.Count > 1 && TimingRx().IsMatch(cells[^1].Text)) meet.Timing ??= cells[^1].Text;
        }
    }

    /// <summary>Строка таблицы, а не подвала: начинается с места или статуса либо в ней есть время.</summary>
    private static bool BelongsToTable(SplashLine line)
    {
        var first = line.Cells[0].Text;
        return SplashCellText.IsPlaceOrStatus(first) || SplashCellText.TrySplitPlace(first, out _, out _)
               || line.Cells.Any(c => SplashCellText.IsTime(c.Text));
    }

    [GeneratedRegex(Program + @"(?:\s+\d+)?,\s*([\d.]+)")]
    private static partial Regex VersionRx();

    [GeneratedRegex(@"\b(\d{2})\s*м(?:етр|\b)", RegexOptions.IgnoreCase)]
    private static partial Regex PoolRx();

    [GeneratedRegex(@"OMEGA|ARES|TIMING|TIMMING|ALGE|SWISS|COLORADO|DAKTRONICS", RegexOptions.IgnoreCase)]
    private static partial Regex TimingRx();
}
