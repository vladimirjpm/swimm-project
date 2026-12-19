using System.Text.RegularExpressions;

namespace Swimm.Application.Inbox;

/// <summary>Разобранный путь файла в папке: <c>ISR/20261210_comp16929_loglig16322_название/файл.pdf</c>.</summary>
public sealed record InboxPathInfo(string Country, string Folder, int? OrgCompId, int? LogligId, string FileName);

/// <summary>
/// Правила путей папки Azure (docs/plans/azure-inbox-plan.md §2). Чистые функции, без I/O.
/// </summary>
public static class InboxPathRules
{
    /// <summary>В И1 обходим только эту страну (префикс <c>ISR/</c>).</summary>
    public const string ScanPrefix = "ISR/";

    /// <summary>
    /// Служебный файл папки соревнования: ссылки «что качать» (Влад, 18.12.2026). Лежит в каждой
    /// папке, создаётся пустым (<c>{}</c>); в журнал не идёт — это не файл друга.
    /// </summary>
    public const string LinksFile = "links.json";

    private static readonly Regex CountryRx = new("^[A-Za-z]{3}$", RegexOptions.Compiled);
    private static readonly Regex CompRx = new(@"comp(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex LogligRx = new(@"loglig(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Разбор пути. null — файл в журнал не идёт: путь не <c>страна/папка/файл</c>, страна не из трёх
    /// латинских букв, имя файла служебное (с «_»: <c>_итог.txt</c>, <c>_readme.txt</c>; <see cref="LinksFile"/>).
    /// </summary>
    public static InboxPathInfo? Parse(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Минимум страна / папка соревнования / файл; файл прямо в ISR/ не идёт.
        if (parts.Length < 3) return null;
        if (!CountryRx.IsMatch(parts[0])) return null;

        var fileName = parts[^1];
        if (fileName.StartsWith('_')) return null;
        if (string.Equals(fileName, LinksFile, StringComparison.OrdinalIgnoreCase)) return null;

        var folder = parts[1];
        // Служебная папка (<c>ISR/_cards/</c> — карточки пловцов, InboxCardRules): не файлы соревнования.
        if (folder.StartsWith('_')) return null;
        return new InboxPathInfo(
            parts[0].ToUpperInvariant(),
            folder,
            FirstInt(CompRx, folder),
            FirstInt(LogligRx, folder),
            fileName);
    }

    /// <summary>
    /// compID папки, если путь — её <see cref="LinksFile"/> (<c>ISR/…comp16922…/links.json</c>); иначе null.
    /// </summary>
    public static int? LinksFileCompId(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 3 || !CountryRx.IsMatch(parts[0])) return null;
        if (!string.Equals(parts[2], LinksFile, StringComparison.OrdinalIgnoreCase)) return null;
        return FirstInt(CompRx, parts[1]);
    }

    private static int? FirstInt(Regex rx, string text)
    {
        var m = rx.Match(text);
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
    }
}
