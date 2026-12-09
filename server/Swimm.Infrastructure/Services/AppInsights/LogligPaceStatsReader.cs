using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.AppInsights;

/// <summary>
/// <see cref="ILogligPaceStatsReader"/>: неделя обращений к loglig.com / isr.org.il из
/// <c>AppDependencies</c> (оба процесса шлют исходящие запросы в одну рабочую область). Тот же шов,
/// что у /Admin/AppInsights: <see cref="IAppInsightsQueryRunner"/> под входом az, таймаут, сбой —
/// карточкой состояния, удачный ответ в кэше на 2 минуты.
///
/// Оба запроса сверены на живых данных 06.12.2026: три отказа прода 03–05.12 показали
/// 147 / 151 / 149 запросов за 5 минут до первого 429 и ~3 часа до первого успешного.
/// </summary>
internal sealed class LogligPaceStatsReader(
    IOptions<AppInsightsOptions> options,
    IAppInsightsQueryRunner runner,
    IMemoryCache cache,
    ILogger<LogligPaceStatsReader> logger,
    TimeProvider? time = null) : ILogligPaceStatsReader
{
    public const int Days = 7;
    public const string BlocksName = "blocks";
    public const string DaysName = "days";
    public const string CostsName = "costs";

    private const string CacheKey = "loglig-pace-stats";
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Исходящие запросы к loglig и сайту федерации за неделю (окно runner'а — 8 дней).</summary>
    private const string Source =
        "AppDependencies | where TimeGenerated > ago(7d) | where Target has 'loglig' or Target has 'isr.org.il'";

    /// <summary>
    /// Серии 429 (шестичасовое окно) и сколько успешных запросов было за 5/10/30/60 минут до первого
    /// отказа; <c>NextOkAt</c> — первый успешный после серии (пусто — туда ещё не ходили).
    /// </summary>
    internal static readonly string BlocksKql =
        $"let dep = {Source} | project T=TimeGenerated, AppRoleName, ResultCode; "
        + "let blocks = dep | where ResultCode == '429' "
        + "| summarize BlockAt=min(T), Refused=count(), LastRefusedAt=max(T) by AppRoleName, Slot=bin(T, 6h); "
        + RetryAfterLet
        + "blocks | join kind=inner (dep | where ResultCode != '429' | project AppRoleName, T) on AppRoleName "
        + "| summarize Before5=countif(T between ((BlockAt-5m) .. BlockAt)), "
        + "Before10=countif(T between ((BlockAt-10m) .. BlockAt)), "
        + "Before30=countif(T between ((BlockAt-30m) .. BlockAt)), "
        + "Before60=countif(T between ((BlockAt-60m) .. BlockAt)), "
        + "NextOkAt=minif(T, T > LastRefusedAt) by AppRoleName, BlockAt, Refused, LastRefusedAt, Slot "
        + "| join kind=leftouter ra on AppRoleName, Slot "
        + "| project AppRoleName, BlockAt, Refused, LastRefusedAt, Before5, Before10, Before30, Before60, NextOkAt, RetryAfter "
        + "| order by BlockAt desc";

    /// <summary>
    /// <c>Retry-After</c> первого 429 серии — из строки лога <c>OutboundPaceHandler</c> «ответил 429 …
    /// (Retry-After: …)» (с 09.12.2026; в <c>AppDependencies</c> заголовков нет). Берём свойство
    /// <c>RetryAfter</c> записи, нет его — вырезаем из текста. У серий до 09.12 колонка пустая.
    /// </summary>
    private const string RetryAfterLet =
        "let ra = AppTraces | where TimeGenerated > ago(7d) "
        + "| where tostring(Properties['CategoryName']) endswith 'OutboundPaceHandler' and Message has 'Retry-After' "
        + "| extend RetryAfter=coalesce(tostring(Properties['RetryAfter']), extract(@'Retry-After: ([^)]*)\\)', 1, Message)) "
        + "| summarize arg_min(TimeGenerated, RetryAfter) by AppRoleName, Slot=bin(TimeGenerated, 6h) "
        + "| project AppRoleName, Slot, RetryAfter; ";

    /// <summary>По суткам (UTC) и ролям: всего, пик за минуту и за 10 минут, 429 и прочие отказы с кодами.</summary>
    internal static readonly string DaysKql =
        $"let dep = {Source}; "
        + "let perMin = dep | summarize n=count() by AppRoleName, Day=startofday(TimeGenerated), bin(TimeGenerated, 1m) "
        + "| summarize PeakPerMinute=max(n) by AppRoleName, Day; "
        + "let per10 = dep | summarize n=count() by AppRoleName, Day=startofday(TimeGenerated), bin(TimeGenerated, 10m) "
        + "| summarize PeakPer10Min=max(n) by AppRoleName, Day; "
        + "dep | summarize Requests=count(), Refused429=countif(ResultCode=='429'), "
        + "OtherFailed=countif(Success==false and ResultCode!='429'), "
        + "OtherCodes=strcat_array(make_set_if(ResultCode, Success==false and ResultCode!='429', 5), ', ') "
        + "by AppRoleName, Day=startofday(TimeGenerated) "
        + "| join kind=leftouter perMin on AppRoleName, Day | join kind=leftouter per10 on AppRoleName, Day "
        + "| project Day, AppRoleName, Requests, PeakPerMinute, PeakPer10Min, Refused429, OtherFailed, OtherCodes "
        + "| order by Day desc, AppRoleName asc";

    /// <summary>
    /// Запросов за заход задачи расписания (<c>swimm.job</c>): запросы задачи в одном 30-минутном окне — к loglig.com без
    /// порта (PDF протокола) и к :2053 отдельно; самый лёгкий и самый тяжёлый заход за неделю. Сверено на живых
    /// данных 09.12.2026: results-auto — 2 PDF и 0–6 к :2053, start-list — 1–243 к :2053.
    /// </summary>
    internal static readonly string CostsKql =
        $"{Source} | extend Job=tostring(Properties['swimm.job']) | where isnotempty(Job) "
        + "| summarize Pdf=countif(Target has 'loglig' and Target !has ':2053'), P2053=countif(Target has ':2053') "
        + "by Job, AppRoleName, Run=bin(TimeGenerated, 30m) "
        + "| summarize Runs=count(), MinPdf=min(Pdf), MaxPdf=max(Pdf), Min2053=min(P2053), Max2053=max(P2053) by Job, AppRoleName "
        + "| order by Job asc, AppRoleName asc";

    public async Task<LogligPaceStats> GetAsync(bool refresh = false, CancellationToken ct = default)
    {
        if (!refresh && cache.TryGetValue(CacheKey, out LogligPaceStats? cached) && cached is not null)
            return cached;

        var o = options.Value;
        var missing = o.MissingKeys();
        if (missing.Count > 0) return Empty(AppInsightsConnections.NotConfigured(missing));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(AppInsightsReader.Timeout);
        try
        {
            var rows = await runner.RunAsync(o.WorkspaceId!.Trim(),
                [new(BlocksName, BlocksKql), new(DaysName, DaysKql), new(CostsName, CostsKql)], cts.Token);
            if (!rows.TryGetValue(BlocksName, out var blocks) || !rows.TryGetValue(DaysName, out var days))
                return Empty(AppInsightsConnections.NoData());

            var stats = new LogligPaceStats(AppInsightsConnections.Ok(), Days,
                blocks.Rows.Select(Block).ToList(), days.Rows.Select(Day).ToList(), Now(),
                rows.TryGetValue(CostsName, out var costs) ? costs.Rows.Select(Cost).ToList() : []);
            cache.Set(CacheKey, stats, AppInsightsReader.CacheFor);
            return stats;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Текст ответа Azure в журнал не пишем (в нём бывает имя учётной записи) — только вид сбоя.
            logger.LogWarning("Статистика loglig: чтение Log Analytics не удалось ({Type})", ex.GetType().Name);
            return Empty(AppInsightsErrorClassifier.Classify(ex, AppInsightsReader.Timeout));
        }
    }

    private LogligPaceStats Empty(AppInsightsConnection connection) => new(connection, Days, [], [], Now());

    private static LogligPaceBlock Block(IReadOnlyDictionary<string, object?> r) => new(
        Role(r), AppInsightsRowMapper.Date(r, "BlockAt") ?? default, AppInsightsRowMapper.Long(r, "Refused"),
        AppInsightsRowMapper.Date(r, "LastRefusedAt") ?? default,
        AppInsightsRowMapper.Long(r, "Before5"), AppInsightsRowMapper.Long(r, "Before10"),
        AppInsightsRowMapper.Long(r, "Before30"), AppInsightsRowMapper.Long(r, "Before60"),
        AppInsightsRowMapper.Date(r, "NextOkAt"), AppInsightsRowMapper.Text(r, "RetryAfter"));

    private static LogligPaceJobCost Cost(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Text(r, "Job"), Role(r), AppInsightsRowMapper.Long(r, "Runs"),
        AppInsightsRowMapper.Long(r, "MinPdf"), AppInsightsRowMapper.Long(r, "MaxPdf"),
        AppInsightsRowMapper.Long(r, "Min2053"), AppInsightsRowMapper.Long(r, "Max2053"));

    private static LogligPaceDay Day(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Date(r, "Day") ?? default, Role(r),
        AppInsightsRowMapper.Long(r, "Requests"), AppInsightsRowMapper.Long(r, "PeakPerMinute"),
        AppInsightsRowMapper.Long(r, "PeakPer10Min"), AppInsightsRowMapper.Long(r, "Refused429"),
        AppInsightsRowMapper.Long(r, "OtherFailed"), AppInsightsRowMapper.Text(r, "OtherCodes"));

    /// <summary>Имя роли телеметрии → короткое «prod» / «prodadmin»; незнакомое — как есть.</summary>
    private static string Role(IReadOnlyDictionary<string, object?> r)
    {
        var name = AppInsightsRowMapper.Text(r, "AppRoleName");
        if (name == AppInsightsRoles.WebRoleName) return "prod";
        if (name == AppInsightsRoles.ProdAdminRoleName) return "prodadmin";
        return name;
    }

    private DateTime Now() => _time.GetUtcNow().UtcDateTime;
}
