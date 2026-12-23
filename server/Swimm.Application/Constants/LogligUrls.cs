using System.Globalization;

namespace Swimm.Application.Constants;

/// <summary>
/// Адреса файлов loglig, которые собираются без чтения страницы соревнования — по loglig-id и дате.
/// Одно место для забора (<c>IsrOrgDiscoveryProvider</c>) и ссылок «что качать» (<c>InboxLinkRules</c>).
/// Номер документа регламента и номера дисциплин так не получить — они только в разметке страницы на :2053.
/// </summary>
public static class LogligUrls
{
    /// <summary>Страница соревнования: кнопки «תקנון», «SL», «Res», дисциплины.</summary>
    public static string Competition(int logligId) =>
        $"https://loglig.com:2053/LeagueTable/AthleticsDisciplines/{logligId}";

    /// <summary>
    /// Общий стартовый лист дня — кнопка «SL» (<c>GenerateSwimmingAllStartList</c>, :2053). Дата — <c>dd/MM/yyyy</c>.
    /// Посева нет — 200 с пустым телом; есть — PDF всего дня.
    /// </summary>
    public static string StartListSheet(int logligId, DateOnly day) =>
        "https://loglig.com:2053/LeagueTable/GenerateSwimmingAllStartList?competitionId="
        + logligId.ToString(CultureInfo.InvariantCulture)
        + "&SelectedDate=" + Uri.EscapeDataString(day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));

    /// <summary>
    /// Общий стартовый лист ВСЕХ дней одним PDF — та же кнопка «SL» с датой «הכל» («все»).
    /// </summary>
    public static string StartListAll(int logligId) =>
        "https://loglig.com:2053/LeagueTable/GenerateSwimmingAllStartList?competitionId="
        + logligId.ToString(CultureInfo.InvariantCulture)
        + "&SelectedDate=" + Uri.EscapeDataString("הכל");

    /// <summary>
    /// PDF результатов всего соревнования — кнопка «Res». Обычный порт loglig.com, НЕ :2053: блок :2053 его не
    /// закрывает. Язык loglig берёт из куки <c>_culture</c>, параметр <paramref name="culture"/> он игнорирует.
    /// </summary>
    public static string ResultsPdf(int logligId, string culture = "he-IL", bool splits = false, bool byHeat = false) =>
        "https://loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId="
        + logligId.ToString(CultureInfo.InvariantCulture)
        + "&culture=" + culture + "&isSplitResults=" + (splits ? "true" : "false") + "&isByHeat=" + (byHeat ? "true" : "false");
}
