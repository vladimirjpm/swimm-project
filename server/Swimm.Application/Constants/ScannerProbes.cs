namespace Swimm.Application.Constants;

/// <summary>
/// Адреса, которые ищут сканеры уязвимостей (исходники, ключи, чужие движки и панели) — решение Влада
/// 29.11.2026. Один шаблон на двоих: сайт метит такой запрос, если он кончился 404
/// (<c>swimm.source=scanner</c>, <c>Swimm.API/Telemetry/RequestSource</c>), а страница /Admin/AppInsights
/// сводит такие 404 в строки по цели (<see cref="Purposes"/>, <c>AppInsightsQueries.Errors</c>; там — и
/// для строк до метки). Проба с ответом 2xx — тревога страницы и дашборда (<c>ProbeHits</c> в итогах).
/// <list type="bullet">
/// <item>Только вместе с 404: настоящие <c>api/…/config</c>, <c>auth/login</c>, <c>/Admin</c> в ProdAdmin
///   отвечают 200 и сканером не считаются.</item>
/// <item><c>/.well-known/*</c> — служебные запросы браузеров, не сканер.</item>
/// <item>Синтаксис — общий у RE2 (KQL) и .NET; образцы с прода — в <c>AppInsightsQueriesTests</c>.
///   Новый частый адрес сканера дописывать сюда и в образцы.</item>
/// </list>
/// </summary>
public static class ScannerProbes
{
    public const string PathRegex =
        @"(?i)(\.\.|/\.(git|env|svn|hg|aws|ssh|docker|vscode|idea|vagrant|ds_store|htaccess|htpasswd)|/.(config|cache)/|huggingface|/storage/|\.(php|asp|aspx|jsp|cgi|ini|ya?ml|bak|sql|old|swp)$|etc/passwd|wp-|phpinfo|graphi?ql|actuator|/_?debug|/console|/manage|phpmyadmin|cgi-bin|/config|/env|/settings|/keys|/secret|swagger|openapi|/admin|/login|/oauth|/vendor|/server-status|/server-info|/credentials|/metrics|/_ignition|umbraco|/health|/backup|/telescope|/horizon|error_log|/_?status$|/_?info$|/_version$|/v2/_catalog|id_[rd]sa|private_key|(make|pip|vagrant|jenkins|rake|gem|docker|proc|brew|gulp|grunt|cap)file|direnv|.envrc|composer\.|package\.json)";

    /// <summary>
    /// Что ищет проба (решение Влада 29.11.2026): адрес, совпавший с <see cref="PathRegex"/>, относится к
    /// ПЕРВОЙ цели, чей шаблон совпал; не совпал ни один — <see cref="OtherPurpose"/>. Порядок важен:
    /// <c>/static../.git/config</c> — это выход из папки (способ), а не поиск ключей.
    /// </summary>
    public static readonly IReadOnlyList<ScannerPurpose> Purposes =
    [
        new("выход из папки сайта", @"(?i)(\.\.|etc/passwd)"),
        new("ищут ключи, пароли и исходники",
            @"(?i)(/\.(git|env|svn|hg|aws|ssh|docker|vscode|idea|vagrant|ds_store|htaccess|htpasswd)|/.(config|cache)/|huggingface|/storage/|\.(ini|ya?ml|bak|sql|old|swp)$|/config|/env|/settings|/keys|/secret|/credentials|/backup|id_[rd]sa|private_key|(make|pip|vagrant|jenkins|rake|gem|docker|proc|brew|gulp|grunt|cap)file|direnv|.envrc|composer\.|package\.json)"),
        new("чужие движки: WordPress, PHP", @"(?i)(wp-|phpinfo|\.(php|asp|aspx|jsp|cgi)$|phpmyadmin|cgi-bin|/vendor|/_ignition|umbraco|/telescope|/horizon|error_log)"),
        new("служебные панели и API", @"(?i)(graphi?ql|actuator|/_?debug|/console|/manage|swagger|openapi|/admin|/login|/oauth|/server-status|/server-info|/metrics|/health|/_?status$|/_?info$|/_version$|/v2/_catalog)"),
    ];

    /// <summary>Цель пробы, не совпавшей ни с одной из <see cref="Purposes"/>.</summary>
    public const string OtherPurpose = "прочие пробы";

    /// <summary>Цель пробы по пути (для тестов и подписи; KQL строит тот же выбор через <c>case()</c>).</summary>
    public static string PurposeOf(string path) =>
        Purposes.FirstOrDefault(p => System.Text.RegularExpressions.Regex.IsMatch(path, p.Regex))?.Label ?? OtherPurpose;
}

/// <summary>Цель пробы сканера: подпись для админки и шаблон пути (синтаксис общий у RE2 и .NET).</summary>
public sealed record ScannerPurpose(string Label, string Regex);
