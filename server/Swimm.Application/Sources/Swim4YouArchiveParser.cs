using System.Net;
using System.Text.RegularExpressions;

namespace Swimm.Application.Sources;

/// <summary>Ссылка-документ в карточке архива источника.</summary>
public sealed record SourceArchiveDocument(string Url, string Label, string Kind);

/// <summary>Одно соревнование из списка источника со всеми его ссылками.</summary>
public sealed record SourceArchiveEntry(
    string ExternalKey, string Title, string? City, string? DateLabel, DateOnly? DateStart,
    string EventUrl, IReadOnlyList<SourceArchiveDocument> Documents);

/// <summary>
/// Разбор архива https://swim4you.ru/results (вёрстка на 20.12.2026). Страница отдаётся сервером
/// целиком, без пагинации: одна карточка <c>event_results_links</c> на соревнование — даты, ссылка
/// <c>/events/&lt;ключ&gt;</c>, название, город и кнопки-документы. Фильтр формы на странице на
/// ответ сервера не влияет. Вёрстка поменялась — карточек станет 0, и прогон это скажет.
/// </summary>
public static partial class Swim4YouArchiveParser
{
    public const string ArchiveUrl = "https://swim4you.ru/results";
    public const string SiteRoot = "https://swim4you.ru";
    public const string Country = "RUS";

    private const string CardMarker = "event_results_links content_box";
    private const string FinalProtocolLabel = "Итоговый протокол";
    private const string OnlineResultsLabel = "Результаты";

    [GeneratedRegex("""href="/events/([^"?#/]+)"/?""")]
    private static partial Regex EventLinkRx();

    [GeneratedRegex("""<p class="title_block[^"]*">(.*?)</p>""", RegexOptions.Singleline)]
    private static partial Regex DateRx();

    [GeneratedRegex("""<p class="text-lg[^"]*">(.*?)</p>""", RegexOptions.Singleline)]
    private static partial Regex TitleRx();

    [GeneratedRegex("""<p class="text-sub">(.*?)</p>""", RegexOptions.Singleline)]
    private static partial Regex CityRx();

    [GeneratedRegex("""<a href="([^"]+)"[^>]*>(.*?)</a>""", RegexOptions.Singleline)]
    private static partial Regex LinkRx();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRx();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRx();

    [GeneratedRegex(@"\d{4}")]
    private static partial Regex YearRx();

    [GeneratedRegex(@"^\s*(\d{1,2})\b")]
    private static partial Regex FirstDayRx();

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex WordRx();

    public static IReadOnlyList<SourceArchiveEntry> Parse(string html)
    {
        var result = new List<SourceArchiveEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in html.Split(CardMarker).Skip(1))
        {
            var key = EventLinkRx().Match(card) is { Success: true } m ? m.Groups[1].Value : null;
            if (key is null || !seen.Add(key)) continue;

            var dateLabel = Text(DateRx().Match(card).Groups[1].Value);
            var documents = new List<SourceArchiveDocument>();
            foreach (Match link in LinkRx().Matches(card))
            {
                var href = WebUtility.HtmlDecode(link.Groups[1].Value);
                var label = Text(link.Groups[2].Value);
                if (label.Length == 0 || href.StartsWith("/events/", StringComparison.Ordinal)) continue;
                if (!Uri.TryCreate(href.StartsWith('/') ? SiteRoot + href : href, UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("https" or "http"))
                    continue;
                if (documents.Any(d => d.Url == uri.AbsoluteUri)) continue;
                documents.Add(new SourceArchiveDocument(uri.AbsoluteUri, label, KindOf(label, uri)));
            }

            result.Add(new SourceArchiveEntry(
                key,
                Text(TitleRx().Match(card).Groups[1].Value) is { Length: > 0 } title ? title : key,
                NullIfEmpty(Text(CityRx().Match(card).Groups[1].Value)),
                NullIfEmpty(dateLabel),
                ParseStartDate(dateLabel),
                $"{SiteRoot}/events/{key}",
                documents));
        }
        return result;
    }

    /// <summary>
    /// Итоговый протокол — по подписи кнопки И расширению: под той же подписью не должен приехать HTML.
    /// Lenex — по расширению <c>.lxf</c> (кнопка «Файл-Lenex»).
    /// </summary>
    private static string KindOf(string label, Uri uri) =>
        label == FinalProtocolLabel && uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? SourceDocKinds.FinalProtocol
            : uri.AbsolutePath.EndsWith(".lxf", StringComparison.OrdinalIgnoreCase) ? SourceDocKinds.Lenex
            : label == OnlineResultsLabel ? SourceDocKinds.OnlineResults : SourceDocKinds.Other;

    /// <summary>
    /// «3 - 4 окт. 2026», «31 окт. - 1 нояб. 2026», «13 дек. 2026», «7 - 9 мая 2015» → первый день.
    /// Год в подписи — года ПОСЛЕДНЕГО дня: «30 дек. - 2 янв. 2026» начинается в 2025-м.
    /// </summary>
    public static DateOnly? ParseStartDate(string? label)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var dayMatch = FirstDayRx().Match(label);
        var years = YearRx().Matches(label);
        var months = WordRx().Matches(label).Select(w => MonthOf(w.Value)).Where(m => m > 0).ToList();
        if (!dayMatch.Success || years.Count == 0 || months.Count == 0) return null;

        var day = int.Parse(dayMatch.Groups[1].Value);
        var year = int.Parse(years[0].Value);
        if (years.Count == 1 && months[0] > months[^1]) year--;
        return day >= 1 && day <= DateTime.DaysInMonth(year, months[0]) ? new DateOnly(year, months[0], day) : null;
    }

    private static readonly (string Prefix, int Month)[] Months =
    [
        ("янв", 1), ("фев", 2), ("мар", 3), ("апр", 4), ("мая", 5), ("май", 5), ("июн", 6),
        ("июл", 7), ("авг", 8), ("сен", 9), ("окт", 10), ("ноя", 11), ("дек", 12),
    ];

    private static int MonthOf(string word)
    {
        foreach (var (prefix, month) in Months)
            if (word.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return month;
        return 0;
    }

    private static string Text(string html) =>
        SpaceRx().Replace(WebUtility.HtmlDecode(TagRx().Replace(html, " ")), " ").Trim();

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
