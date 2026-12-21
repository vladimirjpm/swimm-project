using System.Net;
using System.Text.RegularExpressions;

namespace Swimm.Application.Sources;

/// <summary>
/// Разбор календаря https://swim4you.ru/events (вёрстка на 22.12.2026): все соревнования прошедшего и
/// следующего сезона одной страницей, будущие — с датами. Карточка: дата <c>card__date</c>, ссылка
/// <c>event_card__title</c> на <c>/events/&lt;ключ&gt;</c>, город после значка <c>map-pin</c>. Ключ тот же,
/// что в архиве результатов (<see cref="Swim4YouArchiveParser"/>). Документов в карточке нет —
/// они на странице соревнования. Вёрстка поменялась — карточек станет 0, и прогон это скажет.
/// </summary>
public static partial class Swim4YouCalendarParser
{
    public const string CalendarUrl = "https://swim4you.ru/events";

    private const string CardMarker = "class=\"card__date";

    [GeneratedRegex("""^[^>]*>(.*?)</div>""", RegexOptions.Singleline)]
    private static partial Regex DateRx();

    [GeneratedRegex("""<a href="/events/([^"?#/]+)"[^>]*class="event_card__title[^>]*>(.*?)</a>""", RegexOptions.Singleline)]
    private static partial Regex TitleRx();

    [GeneratedRegex("""map-pin[^>]*>(.*?)</div>""", RegexOptions.Singleline)]
    private static partial Regex CityRx();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRx();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRx();

    public static IReadOnlyList<SourceArchiveEntry> Parse(string html)
    {
        var result = new List<SourceArchiveEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var card in html.Split(CardMarker).Skip(1))
        {
            var link = TitleRx().Match(card);
            if (!link.Success || !seen.Add(link.Groups[1].Value)) continue;
            var key = link.Groups[1].Value;
            var dateLabel = Text(DateRx().Match(card).Groups[1].Value);
            var title = Text(link.Groups[2].Value);
            var city = Text(CityRx().Match(card).Groups[1].Value);
            result.Add(new SourceArchiveEntry(
                key, title.Length > 0 ? title : key,
                city.Length > 0 ? city : null,
                dateLabel.Length > 0 ? dateLabel : null,
                Swim4YouArchiveParser.ParseStartDate(dateLabel),
                $"{Swim4YouArchiveParser.SiteRoot}/events/{key}", []));
        }
        return result;
    }

    private static string Text(string html) =>
        SpaceRx().Replace(WebUtility.HtmlDecode(TagRx().Replace(html, " ")), " ").Trim();
}
