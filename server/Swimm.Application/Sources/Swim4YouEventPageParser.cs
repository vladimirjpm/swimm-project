using System.Net;
using System.Text.RegularExpressions;

namespace Swimm.Application.Sources;

/// <summary>
/// Разбор раздела «Документы» страницы соревнования https://swim4you.ru/events/&lt;ключ&gt; (вёрстка на
/// 21.12.2026): карточка <c>file_box</c> — подпись <c>&lt;p class="mb-2"&gt;</c> и кнопка «Скачать» со
/// ссылкой на хранилище. Итогового протокола среди них нет — он приходит из архива.
/// Вид документа — по началу подписи (<see cref="KindOf"/>); незнакомая подпись — <c>event-other</c>,
/// такой документ остаётся в журнале и не качается.
/// </summary>
public static partial class Swim4YouEventPageParser
{
    [GeneratedRegex("""<p class="mb-2">(.*?)</p>\s*<a href="([^"]+)""", RegexOptions.Singleline)]
    private static partial Regex FileBoxRx();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRx();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRx();

    public static IReadOnlyList<SourceArchiveDocument> Parse(string html)
    {
        var result = new List<SourceArchiveDocument>();
        foreach (Match box in FileBoxRx().Matches(html))
        {
            var label = SpaceRx().Replace(WebUtility.HtmlDecode(TagRx().Replace(box.Groups[1].Value, " ")), " ").Trim();
            var href = WebUtility.HtmlDecode(box.Groups[2].Value);
            if (label.Length == 0) continue;
            if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) continue;
            // Документы события — только PDF: под той же вёрсткой бывают картинки и внешние ссылки.
            if (!uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) continue;
            if (result.Any(d => d.Url == uri.AbsoluteUri)) continue;
            result.Add(new SourceArchiveDocument(uri.AbsoluteUri, label, KindOf(label)));
        }
        return result;
    }

    /// <summary>«Регламент…» / «Положение…» / «Заявочный протокол…» / «Тайминг…» → вид; иначе прочее.</summary>
    public static string KindOf(string label)
    {
        var text = label.Trim();
        if (text.StartsWith("Регламент", StringComparison.OrdinalIgnoreCase)) return SourceDocKinds.Regulations;
        if (text.StartsWith("Положение", StringComparison.OrdinalIgnoreCase)) return SourceDocKinds.Statute;
        if (text.StartsWith("Заявочный протокол", StringComparison.OrdinalIgnoreCase)) return SourceDocKinds.EntryList;
        if (text.Contains("Тайминг", StringComparison.OrdinalIgnoreCase)) return SourceDocKinds.Timing;
        return SourceDocKinds.EventOther;
    }
}
