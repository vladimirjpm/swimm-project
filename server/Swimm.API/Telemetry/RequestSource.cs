using System.Net;
using System.Text.RegularExpressions;
using Swimm.Application.Constants;

namespace Swimm.API.Telemetry;

/// <summary>
/// Кто прислал запрос — тег <see cref="Tag"/> на спане запроса (в Azure — <c>AppRequests.Properties</c>).
/// Решение Влада 19.11.2026: отделить наши служебные запросы и роботов от посетителей, чтобы, когда
/// людей станет много, медленное и сломанное «у людей» не тонуло в собственных проверках.
/// <list type="bullet">
/// <item><see cref="Warmup"/> — наш прогрев после старта (<c>StartupWarmupService</c>): заголовок
///   <see cref="WarmupHeader"/> И соединение с самой машины. Снаружи заголовок ничего не даёт: от
///   App Service соединение приходит не с loopback.</item>
/// <item><see cref="Uptime"/> — внешний мониторинг (UptimeRobot; он ходит на <c>/readyz</c>, который
///   и так не пишется, — метка на случай проверок других адресов).</item>
/// <item><see cref="Bot"/> — поисковые и прочие роботы по User-Agent.</item>
/// <item><see cref="Visitor"/> — всё остальное: люди (и роботы, которые не представились).</item>
/// </list>
/// Метка — не защита: User-Agent подделывается. Она для статистики, прав по ней не даём.
/// </summary>
internal static partial class RequestSource
{
    internal const string Tag = "swimm.source";

    internal const string Warmup = "warmup";
    internal const string Uptime = "uptime";
    internal const string Bot = "bot";
    internal const string Visitor = "visitor";

    /// <summary>
    /// Не запрос к сайту, а исходящее из фоновой задачи (HTTP к loglig/isr.org.il, SQL) — ставит
    /// <see cref="JobTelemetryProcessor"/> (prod-auto-pull-plan §4.2).
    /// </summary>
    internal const string Job = "job";

    /// <summary>
    /// Сканер уязвимостей: запрос на адрес из <see cref="ScannerProbes.PathRegex"/>, кончившийся 404
    /// (решение Влада 29.11.2026). Ставится по ОТВЕТУ (<see cref="IsScannerProbe"/>) поверх visitor/bot:
    /// сканеры часто представляются обычным браузером и иначе считались бы посетителями.
    /// </summary>
    internal const string Scanner = "scanner";

    /// <summary>404 на адрес из шаблона сканера. Настоящие маршруты с похожими словами отвечают не 404.</summary>
    internal static bool IsScannerProbe(int statusCode, string? path) =>
        statusCode == StatusCodes.Status404NotFound && !string.IsNullOrEmpty(path) && ScannerRx().IsMatch(path);

    [GeneratedRegex(ScannerProbes.PathRegex)]
    private static partial Regex ScannerRx();

    internal const string WarmupHeader = "X-Swimm-Warmup";

    /// <param name="remoteIp">Адрес соединения ДО <c>UseForwardedHeaders</c> (инструментарий видит запрос
    /// раньше middleware) — подменить его заголовком X-Forwarded-For нельзя.</param>
    internal static string Classify(string? userAgent, bool hasWarmupHeader, IPAddress? remoteIp)
    {
        if (hasWarmupHeader && remoteIp is not null && IPAddress.IsLoopback(remoteIp)) return Warmup;
        if (string.IsNullOrEmpty(userAgent)) return Visitor;
        if (UptimeRx().IsMatch(userAgent)) return Uptime;
        if (BotRx().IsMatch(userAgent)) return Bot;
        return Visitor;
    }

    [GeneratedRegex("UptimeRobot|Pingdom|StatusCake|Better ?Uptime|AlwaysOn", RegexOptions.IgnoreCase)]
    private static partial Regex UptimeRx();

    // Общие слова (bot/crawl/spider) + известные роботы, у которых их нет в имени. ChatGPT-User и
    // Claude-User — заход ИИ за страницей по вопросу человека (ИИ-поиск, 25.12.2026).
    [GeneratedRegex(@"bot\b|bot/|crawl|spider|slurp|facebookexternalhit|bingpreview|mediapartners|Google-InspectionTool|GoogleOther|Lighthouse|HeadlessChrome|python-requests|curl/|wget/|Go-http-client|okhttp|axios/|node-fetch|scrapy|ahrefs|semrush|mj12|petalbot|bytespider|gptbot|claudebot|ccbot|perplexity|ChatGPT-User|Claude-User",
        RegexOptions.IgnoreCase)]
    private static partial Regex BotRx();
}
