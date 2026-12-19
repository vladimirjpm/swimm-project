using System.Globalization;
using System.Text.RegularExpressions;

namespace Swimm.Application.Inbox;

/// <summary>
/// Секция <c>cards</c> ответа «что качать» (Влад, 19.12.2026): карточки пловцов loglig, которые нужны, чтобы
/// что-то выяснить, пока :2053 для нас закрыт. Первая причина — смена клуба (кандидат без вердикта).
/// Друг сохраняет страницу карточки как есть в <see cref="Folder"/> под именем <see cref="FileName"/>;
/// сайт разбирает её своим парсером карточки. Чистые функции, без I/O.
/// </summary>
public static class InboxCardRules
{
    /// <summary>Папка карточек в контейнере, с завершающим «/». Имя с «_» — обход папки её в журнал не берёт.</summary>
    public const string Folder = "ISR/_cards/";

    /// <summary>Причина «выяснить клуб» (кандидат смены клуба).</summary>
    public const string ReasonClub = "club";

    /// <summary>Не больше стольких карточек в ответе: список должен читаться, а не быть простынёй.</summary>
    public const int MaxCards = 30;

    /// <summary>Не больше стольких файлов разбираем за один запрос статуса.</summary>
    public const int MaxParsePerRequest = 10;

    /// <summary>Страница карточки весит сотни килобайт; больше — не она.</summary>
    public const long MaxSizeBytes = 3L * 1024 * 1024;

    private static readonly Regex FileRx = new(@"^player-(\d{1,9})\.html?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string FileName(int logligId) =>
        "player-" + logligId.ToString(CultureInfo.InvariantCulture) + ".html";

    /// <summary>loglig-id игрока по пути файла в <see cref="Folder"/>; null — файл не карточка.</summary>
    public static int? LogligIdOf(string? path)
    {
        if (path is null || !path.StartsWith(Folder, StringComparison.OrdinalIgnoreCase)) return null;
        var m = FileRx.Match(path[Folder.Length..]);
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : null;
    }

    /// <summary>Вопрос, на который отвечает карточка: в каком из двух клубов пловец числится сейчас.</summary>
    public static string ClubQuestion(string? fromClub, string toClub) =>
        string.IsNullOrWhiteSpace(fromClub)
            ? $"Клуб сейчас: «{toClub}»?"
            : $"Клуб сейчас: «{fromClub}» или «{toClub}»?";
}
