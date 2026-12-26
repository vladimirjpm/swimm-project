using System.Text.RegularExpressions;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Разряд и норматив в едином виде: «I», «IIIюн», «кмс», «МС», «МСМК», «б/р».
/// Печатают их по-разному: «1юн», «I ю», «II ЮН», «IIю», «КМС», латинской «l» вместо «I» (2025).
/// </summary>
internal static partial class SplashRank
{
    private const string Pattern = @"I{1,3}(?:\s?(?i:юн?))?\.?|[123]\s?(?i:юн?)\.?|(?i:кмс|мсмк|мс|б/р)";

    /// <summary>Ячейка целиком — разряд; null — это не он.</summary>
    public static string? Read(string cell) =>
        RankRx().Match(Latin(cell.Trim())) is { Success: true } m ? Canonical(m.Value) : null;

    /// <summary>
    /// Ячейка после времени: отметка рекорда, норматив и число в любом сочетании — «РСI», «кмс», «60,00»,
    /// «305», «РСкмс60,00». Null — что-то другое.
    /// </summary>
    public static (bool Record, string? Rank, string? Number)? ReadTail(string cell)
    {
        var body = Latin(cell);
        var record = body.StartsWith("РС", StringComparison.Ordinal) || body.StartsWith("RC", StringComparison.Ordinal);
        if (record) body = body[2..];
        // «Ркмс», «РII» (Москва, 3 этап 2026): отметка рекорда одной буквой, сразу за ней норматив.
        else if (ShortRecordRx().IsMatch(body)) (record, body) = (true, body[1..]);
        var m = TailRx().Match(body);
        if (!m.Success || (body.Length == 0 && !record)) return null;
        return (record,
            m.Groups["rank"].Success ? Canonical(m.Groups["rank"].Value) : null,
            m.Groups["num"].Success ? m.Groups["num"].Value : null);
    }

    private static string Latin(string s) => s.Replace('l', 'I').Replace('І', 'I');

    private static string Canonical(string rank)
    {
        rank = rank.TrimEnd('.').Replace(" ", "");
        if (YouthRx().Match(rank) is { Success: true } youth)
        {
            var level = youth.Groups[1].Value;
            return (char.IsDigit(level[0]) ? new string('I', level[0] - '0') : level) + "юн";
        }
        return rank.ToLowerInvariant() switch
        {
            "кмс" => "кмс",
            "мс" => "МС",
            "мсмк" => "МСМК",
            "б/р" => "б/р",
            _ => rank,
        };
    }

    [GeneratedRegex(@"^(?:" + Pattern + @")$")]
    private static partial Regex RankRx();

    [GeneratedRegex(@"^(?<rank>" + Pattern + @")?(?<num>\d+(?:,\d+)?)?$")]
    private static partial Regex TailRx();

    [GeneratedRegex(@"^Р(?:" + Pattern + @")\d*$")]
    private static partial Regex ShortRecordRx();

    [GeneratedRegex(@"^(I{1,3}|[123])юн?$", RegexOptions.IgnoreCase)]
    private static partial Regex YouthRx();
}
