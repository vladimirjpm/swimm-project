using Swimm.Application.Dtos;

namespace Swimm.Infrastructure.Services.AppInsights;

/// <summary>
/// KQL страницы /Admin/ApiProtection (этап З2б, <c>docs/plans/api-scrape-protection-plan.md</c>). Читает записи
/// категории <c>Swimm.ReadApiWatch</c> из <c>AppTraces</c> роли сайта: <c>read-api-summary</c> (раз в 5 минут) и
/// <c>scrape-suspect</c>. Все значения в <c>Properties</c> — строки (<c>"16"</c>, <c>"True"</c>), отсюда
/// <c>tolong(...)</c>. Тексты запросов сверены на живом workspace 07.12.2026. Подстановки — только из белых
/// списков (длительность числом, шаг из трёх значений): ввод пользователя в KQL не попадает.
/// </summary>
internal static class ApiProtectionQueries
{
    public const string TotalsName = "totals";
    public const string LimitsName = "limits";
    public const string ClientsName = "clients";
    public const string TimelineName = "timeline";
    public const string SuspectsName = "suspects";
    public const string DegradesName = "degrades";

    /// <summary>Сколько строк в таблицах страницы.</summary>
    public const int TopClients = 30;
    public const int TopSuspects = 50;
    public const int TopDegrades = 50;

    /// <summary>Категория логгера, которой сайт пишет записи (<c>Swimm.API/Hosting/ReadApiWatch.cs</c>).</summary>
    public const string Category = "Swimm.ReadApiWatch";

    public static IReadOnlyList<AppInsightsQuery> All(TimeSpan range) =>
    [
        new(TotalsName, Totals(range)),
        new(LimitsName, Limits(range)),
        new(ClientsName, Clients(range)),
        new(TimelineName, Timeline(range)),
        new(SuspectsName, Suspects(range)),
        new(DegradesName, Degrades(range)),
    ];

    /// <summary>Общая голова: записи учёта сайта за период, <c>Ev</c> — имя события.</summary>
    public static string Source(TimeSpan range) =>
        $"AppTraces | where TimeGenerated > ago({AppInsightsQueries.Span(range)}) "
        + $"| where AppRoleName == '{AppInsightsRoles.WebRoleName}' "
        + $"| where tostring(Properties['CategoryName']) == '{Category}' "
        + "| extend Ev=tostring(Properties['EventName'])";

    /// <summary>
    /// Итоги: одна строка всегда (<c>summarize</c> без <c>by</c>); <c>maxif</c> по пустому — null. Замедлённые и
    /// заблокированные (З3а) — разные клиенты по записям <c>read-api-degrade</c>: ступени 1–2 и ступень 3; клиент —
    /// суточный хэш, на 7 днях один и тот же считается по разу в сутки. Урезанных ответов (З3б) — сумма <c>Stripped</c>
    /// сводок; у сводок до З3б поля нет, <c>sumif</c> пропускает пустое.
    /// </summary>
    public static string Totals(TimeSpan range) =>
        Source(range)
        + " | extend IsSum = Ev == 'read-api-summary', IsDeg = Ev == 'read-api-degrade', DegKey = tostring(Properties['Key']), "
        + "DegStage = tolong(Properties['Stage']) "
        + "| summarize Requests=sumif(tolong(Properties['Requests']), IsSum), "
        + "ApiRequests=sumif(tolong(Properties['ApiRequests']), IsSum), PageRequests=sumif(tolong(Properties['PageRequests']), IsSum), "
        + "Rejected=sumif(tolong(Properties['Rejected']), IsSum), PeakKeys=maxif(tolong(Properties['Keys']), IsSum), "
        + "Summaries=countif(IsSum), Suspects=countif(Ev == 'scrape-suspect'), LastSummaryAt=maxif(TimeGenerated, IsSum), "
        + "Slowed=dcountif(DegKey, IsDeg and DegStage < 3), Blocked=dcountif(DegKey, IsDeg and DegStage == 3), "
        + "Stripped=sumif(tolong(Properties['Stripped']), IsSum)";

    /// <summary>Лимиты З1 последней сводки.</summary>
    public static string Limits(TimeSpan range) =>
        Source(range)
        + " | where Ev == 'read-api-summary' | top 1 by TimeGenerated desc "
        + "| project PerMinute=tolong(Properties['PerMinute']), PerDay=tolong(Properties['PerDay'])";

    /// <summary>
    /// Клиенты из десяток сводок (<c>Top</c> — JSON-массив), сумма по ключу. Первый/последний раз — время запросов
    /// клиента (<c>t0</c>/<c>t1</c> в десятке); у сводок до этих полей — время записи сводки.
    /// </summary>
    public static string Clients(TimeSpan range) =>
        Source(range)
        + " | where Ev == 'read-api-summary' | mv-expand T=parse_json(tostring(Properties['Top'])) "
        + "| summarize Requests=sum(tolong(T.n)), Rejected=sum(tolong(T.r)), PeakHour=max(tolong(T.h)), "
        + "Ua=take_any(tostring(T.ua)), SignedIn=countif(tobool(T.s)) > 0, Flagged=countif(tobool(T.f)) > 0, "
        + "Swimmers=max(tolong(T.sw)), Competitions=max(tolong(T.c)), Stripped=sum(tolong(T.st)), "
        // Id вошедшего (u в десятке, с 11.12.2026); у не вошедшего и у старых сводок пусто — max берёт непустое.
        + "UserId=max(tostring(T.u)), "
        // Пик страниц за минуту (pm, З3д — с 18.12.2026); у старых сводок поля нет, max по пустому — null → 0.
        + "PagesPerMinute=max(tolong(T.pm)), "
        + "FirstSeen=min(coalesce(todatetime(T.t0), TimeGenerated)), "
        + "LastSeen=max(coalesce(todatetime(T.t1), TimeGenerated)) "
        // Отбор — самые активные (top по запросам), показ — свежие сверху (решение Влада 18.12.2026).
        + $"by Key=tostring(T.k) | top {TopClients} by Requests desc | order by LastSeen desc, Requests desc";

    /// <summary>График: запросы, отказы и число клиентов по интервалам <see cref="Bin"/>.</summary>
    public static string Timeline(TimeSpan range) =>
        Source(range)
        + " | where Ev == 'read-api-summary' | summarize Requests=sum(tolong(Properties['Requests'])), "
        + "Rejected=sum(tolong(Properties['Rejected'])), PeakKeys=max(tolong(Properties['Keys'])) "
        + $"by Bucket=bin(TimeGenerated, {Bin(range)}) | order by Bucket asc";

    /// <summary>
    /// Записи «подозрительный клиент», свежие первыми. Страна и город — от запроса, во время которого сделана
    /// запись (тот же <c>OperationId</c> в <c>AppRequests</c>): у записи лога своего места нет.
    /// </summary>
    public static string Suspects(TimeSpan range) =>
        Source(range)
        + " | where Ev == 'scrape-suspect' | project TimeGenerated, OperationId, Key=tostring(Properties['Key']), "
        + "Reason=tostring(Properties['Reason']), Requests=tolong(Properties['Requests']), "
        + "Rejected=tolong(Properties['Rejected']), Swimmers=tolong(Properties['Swimmers']), "
        + "Competitions=tolong(Properties['Competitions']), Ua=tostring(Properties['UserAgentClass']), "
        + "SignedIn=tostring(Properties['SignedIn']), TopPaths=tostring(Properties['TopPaths']), "
        + "UserId=tostring(Properties['UserId']), Ip=tostring(Properties['Ip']) "
        + $"| join kind=leftouter (AppRequests | where TimeGenerated > ago({AppInsightsQueries.Span(range)}) "
        + "| summarize Country=take_any(ClientCountryOrRegion), City=take_any(ClientCity) by OperationId) on OperationId "
        + $"| top {TopSuspects} by TimeGenerated desc";

    /// <summary>
    /// Записи «ступень поднялась» (З3а, <c>read-api-degrade</c>): кого замедляли и блокировали, свежие первыми.
    /// Страна и город — как у подозрительных, от запроса по <c>OperationId</c>.
    /// </summary>
    public static string Degrades(TimeSpan range) =>
        Source(range)
        + " | where Ev == 'read-api-degrade' | project TimeGenerated, OperationId, Key=tostring(Properties['Key']), "
        + "Stage=tolong(Properties['Stage']), Reason=tostring(Properties['Reason']), Requests=tolong(Properties['Requests']), "
        + "Ua=tostring(Properties['UserAgentClass']), SignedIn=tostring(Properties['SignedIn']), "
        + "UserId=tostring(Properties['UserId']), Ip=tostring(Properties['Ip']) "
        + $"| join kind=leftouter (AppRequests | where TimeGenerated > ago({AppInsightsQueries.Span(range)}) "
        + "| summarize Country=take_any(ClientCountryOrRegion), City=take_any(ClientCity) by OperationId) on OperationId "
        + $"| top {TopDegrades} by TimeGenerated desc";

    /// <summary>Шаг графика литералом KQL: 1 ч → 5 минут, 24 ч → 1 час, 7 дней → 6 часов.</summary>
    public static string Bin(TimeSpan range) => AppInsightsRanges.Key(range) switch
    {
        AppInsightsRanges.Hour => "5m",
        AppInsightsRanges.Day => "1h",
        _ => "6h",
    };

    /// <summary>Шаг графика для подписи под ним.</summary>
    public static string BucketLabel(TimeSpan range) => AppInsightsRanges.Key(range) switch
    {
        AppInsightsRanges.Hour => "5 минут",
        AppInsightsRanges.Day => "1 час",
        _ => "6 часов",
    };
}
