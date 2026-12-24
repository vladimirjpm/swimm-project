using System.Text.RegularExpressions;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Колонки таблицы результатов: X, с которых они начинаются.
///
/// Шапка у разных лет разная. С 2018 года: «Место | Фамилия, Имя | г/р | Команда | R.T. | Результат».
/// Раньше «Клуб» вместо «Команда», «Время» вместо «Результат», а у части колонок заголовка нет совсем:
/// «Место | Год рождения | Время» (Брест 2018, 2019), «Место | Фамилия Имя | Клуб | Время» (Казань 2016).
/// Чего нет в шапке, берём из самих строк под ней: колонка стоит на одном X во всей таблице.
/// Новое слово в шапке — дописать в <see cref="ReadHeader"/>.
/// </summary>
/// <param name="NameX">Null — где начинается имя, неизвестно: место и имя разделяем по содержимому.</param>
/// <param name="BirthX">У эстафеты рождения нет — здесь кончается название заявки.</param>
/// <param name="HasWaPoints">Есть колонка очков World Aquatics / FINA — целое число после времени из неё.</param>
internal sealed partial record SplashColumns(
    bool IsRelay, double? NameX, double BirthX, double TeamX, double? ReactionX, double ResultX, bool HasWaPoints)
{
    /// <summary>Текст начинается левее X своей колонки не больше чем на (pt).</summary>
    public const double Slack = 1.5;

    /// <summary>Хвост строки (R.T., время, норматив, очки) начинается левее своего заголовка не больше чем на (pt).</summary>
    private const double TailLead = 25;

    public double TailX => TailStart(ReactionX, ResultX);

    /// <summary>«Место …» и рядом колонка команды или времени.</summary>
    public static bool IsHeader(SplashLine line) =>
        Lower(line.Cells[0]).StartsWith("место", StringComparison.Ordinal)
        && line.Cells.Skip(1).Any(c => IsTeam(Lower(c)) || IsResult(Lower(c)));

    /// <param name="rows">Строки результатов под шапкой — по ним находим колонки без заголовка.</param>
    /// <returns>Null — колонку времени, рождения или команды найти не удалось.</returns>
    public static SplashColumns? Read(SplashLine header, bool isRelay, IReadOnlyList<SplashLine> rows)
    {
        var titles = ReadHeader(header);
        if (titles.Result is not double result) return null;

        var (birth, team) = (titles.Birth, titles.Team);
        if (birth is null || team is null)
        {
            // Ячейки левее времени, без места: имя, рождение, разряд, команда.
            var tailX = TailStart(titles.Reaction, result);
            var left = rows
                .Select(r => r.Cells.Where(c => c.X < tailX && !SplashCellText.IsPlaceOrStatus(c.Text)).ToList())
                .ToList();
            team ??= MostCommonX(left.Where(cells => cells.Count > 1).Select(cells => cells[^1]));
            // У эстафеты левее команды может стоять только код страны.
            birth ??= isRelay
                ? MostCommonX(left.SelectMany(cells => cells.Skip(1)).Where(c => c.X < team - Slack && CountryRx().IsMatch(c.Text))) ?? team
                : MostCommonX(left.SelectMany(cells => cells).Where(c => SplashCellText.IsBirth(c.Text)));
        }
        if (birth is null || team is null) return null;
        return new SplashColumns(isRelay, titles.Name, birth.Value, team.Value, titles.Reaction, result, titles.Wa);
    }

    private static (double? Name, double? Birth, double? Team, double? Reaction, double? Result, bool Wa) ReadHeader(SplashLine header)
    {
        double? name = null, birth = null, team = null, reaction = null, result = null;
        var wa = false;
        foreach (var c in header.Cells)
        {
            var t = Lower(c);
            if (t.Contains("фамилия"))
            {
                // «МестоФамилия, Имя» одной ячейкой (кернинг склеил) — X колонки имени неизвестен.
                if (!t.StartsWith("место", StringComparison.Ordinal)) name = c.X;
            }
            else if (IsBirth(t)) birth = c.X;
            else if (IsTeam(t)) team = c.X;
            else if (t.StartsWith("r.t", StringComparison.Ordinal)) reaction = c.X;
            else if (IsResult(t)) result = c.X;
            else if (t.Contains("wa") || t.Contains("fina")) wa = true;
        }
        return (name, birth, team, reaction, result, wa);
    }

    private static bool IsBirth(string t) =>
        t is "г/р" or "г.р." or "д/р" || t.StartsWith("дата", StringComparison.Ordinal) || t.StartsWith("год рожд", StringComparison.Ordinal);

    private static bool IsTeam(string t) => t.Contains("команда") || t.StartsWith("клуб", StringComparison.Ordinal);

    private static bool IsResult(string t) =>
        t.StartsWith("рез", StringComparison.Ordinal) || t.StartsWith("время", StringComparison.Ordinal);

    private static double TailStart(double? reactionX, double resultX) => (reactionX ?? resultX) - TailLead;

    private static double? MostCommonX(IEnumerable<SplashCell> cells) => cells
        .GroupBy(c => Math.Round(c.X, 1))
        .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
        .Select(g => (double?)g.Key).FirstOrDefault();

    private static string Lower(SplashCell c) => c.Text.ToLowerInvariant();

    [GeneratedRegex(@"^[A-Z]{3}$")]
    private static partial Regex CountryRx();
}

/// <summary>
/// Колонки по виду шапки — на весь файл. Колонки без заголовка находим по строкам, а на странице с двумя-тремя
/// строками это ненадёжно: берём колонки со страницы с такой же шапкой, где строк было больше.
/// </summary>
internal sealed class SplashColumnsMemory
{
    private readonly Dictionary<string, (SplashColumns Columns, int Rows)> _known = new(StringComparer.Ordinal);

    public SplashColumns? Read(SplashLine header, bool isRelay, IReadOnlyList<SplashLine> rows)
    {
        var key = $"{isRelay}|" + string.Join('|', header.Cells.Select(c => FormattableString.Invariant($"{c.X:0.0}:{c.Text}")));
        var seen = _known.TryGetValue(key, out var known);
        if (seen && known.Rows >= rows.Count) return known.Columns;

        var columns = SplashColumns.Read(header, isRelay, rows);
        if (columns is null) return known.Columns;
        _known[key] = (columns, rows.Count);
        return columns;
    }
}
