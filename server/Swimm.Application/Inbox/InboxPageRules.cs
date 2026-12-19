using System.Globalization;
using System.Text.RegularExpressions;

namespace Swimm.Application.Inbox;

/// <summary>
/// Задания «страницы loglig для id пловцов» (Влад, 19.12.2026). Пока :2053 для сайта закрыт, результаты приходят
/// из PDF, а в PDF номеров игроков нет — новые пловцы остаются без loglig-id. Друг сохраняет как есть две страницы:
/// программу соревнования (<see cref="GridFile"/>) и страницы результатов нужных дисциплин (<see cref="EventFile"/>);
/// сайт разбирает их тем же путём, что читал сам (шаг «игрок loglig у строки», Р122 → привязка карточек Р132).
/// Чистые функции, без I/O.
/// </summary>
public static class InboxPageRules
{
    /// <summary>Папка страниц в контейнере, с завершающим «/». Имя с «_» — обход папки её в журнал не берёт.</summary>
    public const string Folder = "ISR/_pages/";

    /// <summary>Смотрим результаты не старше стольких дней: старое добирает CLI <c>--stamp-row-players</c>.</summary>
    public const int LookbackDays = 60;

    /// <summary>Не больше стольких соревнований за раз, свежее первым.</summary>
    public const int MaxCompetitions = 6;

    /// <summary>Не больше стольких заданий в ответе.</summary>
    public const int MaxTasks = 40;

    /// <summary>Не больше стольких файлов разбираем за один запрос статуса.</summary>
    public const int MaxParsePerRequest = 30;

    /// <summary>Страница весит сотни килобайт; больше — не она.</summary>
    public const long MaxSizeBytes = 5L * 1024 * 1024;

    /// <summary>Одну страницу просим не чаще раза в день.</summary>
    public const int ChecksPerDay = 1;

    private static readonly Regex GridRx = new(@"^grid-(\d{1,9})\.html?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex EventRx = new(@"^event-(\d{1,9})\.html?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string GridFile(int logligId) => "grid-" + logligId.ToString(CultureInfo.InvariantCulture) + ".html";
    public static string EventFile(int eventId) => "event-" + eventId.ToString(CultureInfo.InvariantCulture) + ".html";

    /// <summary>Программа соревнования со всеми днями (фильтр дат «הכל») — та же страница, что читает забор.</summary>
    public static string GridUrl(int logligId) =>
        "https://loglig.com:2053/LeagueTable/AthleticsDisciplines/" + logligId.ToString(CultureInfo.InvariantCulture)
        + "?dateFilter=%D7%94%D7%9B%D7%9C";

    /// <summary>Результаты одной дисциплины с подзаголовками секций — та же страница, что читает забор.</summary>
    public static string EventUrl(int eventId) =>
        "https://loglig.com:2053/LeagueTable/AthleticsDisciplineResults/" + eventId.ToString(CultureInfo.InvariantCulture)
        + "?isModal=True&showCategories=True";

    /// <summary>loglig-id соревнования по пути файла программы; null — не он.</summary>
    public static int? GridIdOf(string? path) => IdOf(path, GridRx);

    /// <summary>Номер дисциплины loglig по пути файла страницы результатов; null — не он.</summary>
    public static int? EventIdOf(string? path) => IdOf(path, EventRx);

    private static int? IdOf(string? path, Regex rx)
    {
        if (path is null || !path.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) return null;
        var m = rx.Match(path[Folder.Length..]);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : null;
    }
}
