using System.Globalization;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;

namespace Swimm.Application.Inbox;

/// <summary>
/// Колонка «Ссылки» страницы «что качать» (решение Влада 17.12.2026): по клику сразу видно, есть ли файл на loglig.
/// Регламент — прямой ссылкой, если номер документа уже знаем, иначе страница соревнования с кнопкой «תקנון»;
/// общий стартовый лист (SL) — по ссылке на каждый день; PDF результатов («Res», обычный порт, не :2053);
/// наша страница, если затянуто. Без loglig-id — только наша страница.
/// </summary>
public static class InboxLinkRules
{
    public const string Regulation = "regulation";
    public const string RegulationPage = "regulation-page";
    public const string StartList = "start-list";
    public const string ResultsPdf = "results-pdf";
    public const string Site = "site";

    /// <summary>Больше SL-ссылок не даём: многодневки длиннее — редкость, таблица не должна расползтись.</summary>
    public const int MaxStartListDays = 10;

    public static IReadOnlyList<InboxLinkDto> Build(InboxStatusFacts f)
    {
        var links = new List<InboxLinkDto>();
        if (f.LogligId is int l)
        {
            links.Add(f.RegulationUrl is { Length: > 0 } reg
                ? new InboxLinkDto(Regulation, "תקנון", reg)
                : new InboxLinkDto(RegulationPage, "תקנון — кнопка на странице", LogligUrls.Competition(l)));

            for (var day = f.Start; day <= f.End && day < f.Start.AddDays(MaxStartListDays); day = day.AddDays(1))
                links.Add(new InboxLinkDto(StartList, "SL " + day.ToString("dd.MM", CultureInfo.InvariantCulture), LogligUrls.StartListSheet(l, day)));

            links.Add(new InboxLinkDto(ResultsPdf, "Res — PDF результатов", LogligUrls.ResultsPdf(l)));
        }
        if (f.SiteCompetitionId is int id)
            links.Add(new InboxLinkDto(Site, "на swimhub", $"/competitions/{id.ToString(CultureInfo.InvariantCulture)}"));
        return links;
    }
}
