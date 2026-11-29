namespace Swimm.Application.Constants;

/// <summary>
/// Адреса, которые ищут сканеры уязвимостей (исходники, ключи, чужие движки и панели) — решение Влада
/// 29.11.2026. Один шаблон на двоих: сайт метит такой запрос, если он кончился 404
/// (<c>swimm.source=scanner</c>, <c>Swimm.API/Telemetry/RequestSource</c>), а страница /Admin/AppInsights
/// сводит такие 404 в одну строку (<c>AppInsightsQueries.Errors</c>; там — и для строк до метки).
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
        @"(?i)(\.\.|/\.(git|env|svn|hg|aws|ssh|docker|vscode|idea|vagrant|ds_store|htaccess|htpasswd)|\.(php|asp|aspx|jsp|cgi|ini|ya?ml|bak|sql|old|swp)$|etc/passwd|wp-|graphi?ql|actuator|/_?debug|/console|/manage|phpmyadmin|cgi-bin|/config|/env|/settings|/keys|/secret|swagger|openapi|/admin|/login|/oauth|/vendor|/server-status|/server-info|/credentials|/metrics|/_ignition|/health|/backup|/telescope|/horizon|error_log|/status$|/info$|id_[rd]sa|private_key|(make|pip|vagrant|jenkins|rake|gem|docker|proc|brew|gulp|grunt)file|composer\.|package\.json)";
}
