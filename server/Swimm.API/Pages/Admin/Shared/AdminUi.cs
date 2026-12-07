namespace Swimm.API.Pages.Admin.Shared;

/// <summary>
/// Пункт навигации сайдбара. <paramref name="ExactMatch"/> — подсвечивать только при
/// точном совпадении пути (для /Admin, иначе он «активен» на всех страницах).
/// </summary>
public record AdminNavItem(string Title, string Icon, string Url, string Section = "", bool ExactMatch = false);

/// <summary>
/// Навигация админки. Добавление новой страницы = одна строка здесь + новая Razor Page.
/// </summary>
public static class AdminNav
{
    public static readonly IReadOnlyList<AdminNavItem> Items =
    [
        new("Dashboard", "gauge", "/Admin", ExactMatch: true),
        // Здоровье данных (Д3): единое место для всех проверок целостности.
        new("Health", "alert-triangle", "/Admin/Health", ExactMatch: true),

        new("Competitions", "trophy", "/Admin/Competitions", "Data"),
        new("Results", "award", "/Admin/Results", "Data"),
        new("Categories", "tag", "/Admin/Categories", "Data"),
        new("Styles", "waves", "/Admin/Styles", "Data"),
        new("Venue pools", "waves", "/Admin/VenuePools", "Data"),
        new("Records", "award", "/Admin/Records", "Data"),
        new("Points rules", "calculator", "/Admin/PointsRules", "Data"),
        // Повторяющиеся турниры и их регламент официального награждения (карточка «Official awards»).
        new("Series", "trophy", "/Admin/Series", "Data"),
        new("HubGroups", "users", "/Admin/HubGroups", "Data"),
        new("Club requests", "inbox", "/Admin/HubGroupClubRequests", "Data"),
        // Жалобы «Report» на медиа (Р62): очередь решений админа сайта.
        new("Media reports", "alert-triangle", "/Admin/MediaReports", "Data"),
        new("Import", "download", "/Admin/Import", "Data"),
        new("Swimmers", "users", "/Admin/Swimmers", "Data"),
        new("Loglig ID", "users", "/Admin/Swimmers/Loglig", "Data"),
        new("Clubs", "shield", "/Admin/Clubs", "Data"),
        new("Import History", "history", "/Admin/ImportHistory", "Data"),

        new("Media", "alert-triangle", "/Admin/Media", "System"),

        new("Users", "users", "/Admin/Users", "System"),
        new("Audit log", "history", "/Admin/Audit", "System"),
        new("DB Schema", "database", "/Admin/Db", "System"),
        new("API Reference", "radio", "/Admin/Api", "System"),
        // Как устроен кэш и кто сколько кэширует; держится в синхроне по docs/pre-push-rules.md.
        new("Cache", "database", "/Admin/Cache", "System"),
        // Фоновые службы процесса: расписания, очереди, служебные — когда и что сделали.
        new("Jobs", "activity", "/Admin/Jobs", "System"),
        // Телеметрия прод-сайта из Application Insights: ошибки, медленные запросы, исключения.
        new("App Insights", "activity", "/Admin/AppInsights", "System"),
        // Защита читающего API от выкачки (З2б): клиенты, отказы 429, подозрительные — из записей сайта в Log Analytics.
        new("API protection", "shield", "/Admin/ApiProtection", "System"),
        new("Settings", "settings", "/Admin/Settings", "System"),
        new("Services", "globe", "/Admin/Services", "System"),

        // Документация репозитория (MD, читается с диска): что в каком разделе — DocsCatalog.cs.
        new("Important", "award", "/Admin/Docs/important", "Docs"),
        new("Rules", "shield", "/Admin/Docs/rules", "Docs"),
        new("Decisions", "tag", "/Admin/Docs/decisions", "Docs"),
        // Справки «ⓘ» — все файлы docs/admin-notes/ автоматически (AdminNotesDocs.cs).
        new("Admin notes", "inbox", "/Admin/Docs/notes", "Docs"),
    ];

    /// <summary>Человекочитаемые заголовки секций сайдбара (пустая секция — без заголовка).</summary>
    public static readonly IReadOnlyDictionary<string, string> SectionTitles = new Dictionary<string, string>
    {
        [""] = "",
        ["Data"] = "Данные",
        ["System"] = "Система",
        ["Docs"] = "Документация",
    };
}

/// <summary>Модель для partial Shared/_PageHeader.</summary>
public record PageHeaderModel(string Title, string? Subtitle = null);

/// <summary>
/// Модель для partial Shared/_Pagination — единый блок «← Назад · Страница X из Y · Вперёд →».
/// URL соседних страниц каждый список считает сам (параметры фильтров разные): передаётся
/// готовая ссылка либо null (край/недоступно → неактивная кнопка). Блок не рендерится при
/// <c>TotalPages &lt;= 1</c>.
/// </summary>
public record PaginationModel(int Page, int TotalPages, string? PrevUrl, string? NextUrl);

/// <summary>
/// Модель для partial Shared/_StatusBadge.
/// Variant: success | danger | warning | info | neutral.
/// </summary>
public record StatusBadgeModel(string Text, string Variant = "neutral");
