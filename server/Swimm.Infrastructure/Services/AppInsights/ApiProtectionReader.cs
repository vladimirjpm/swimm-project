using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.AppInsights;

/// <summary>
/// <see cref="IApiProtectionReader"/>: записи учёта читающего API из <c>AppTraces</c> (запросы —
/// <see cref="ApiProtectionQueries"/>). Тот же шов, что у <see cref="VisitorStatsReader"/>: runner под входом az,
/// таймаут, сбой — карточкой состояния, удачный ответ в кэше на 2 минуты (отдельно по периодам).
/// </summary>
internal sealed class ApiProtectionReader(
    IOptions<AppInsightsOptions> options,
    IAppInsightsQueryRunner runner,
    IMemoryCache cache,
    ILogger<ApiProtectionReader> logger,
    TimeProvider? time = null) : IApiProtectionReader
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Пороги подозрения и ступеней — умолчания кода (прод в сводке их не присылает, решение 7 задания З2б).</summary>
    private static readonly ApiProtectionThresholds Defaults = new(
        ReadApiRules.SuspectPerHour, ReadApiRules.SuspectSwimmersPerHour, ReadApiRules.SuspectCompetitionsPerHour,
        ReadApiRules.Stage1PerHour, ReadApiRules.Stage2PerHour, ReadApiRules.Stage3PerHour);

    public async Task<ApiProtectionOverview> GetOverviewAsync(
        TimeSpan range, bool refresh = false, CancellationToken ct = default)
    {
        var rangeKey = AppInsightsRanges.Key(range);
        var cacheKey = $"api-protection:{rangeKey}";
        if (!refresh && cache.TryGetValue(cacheKey, out ApiProtectionOverview? cached) && cached is not null)
            return cached;

        var o = options.Value;
        var missing = o.MissingKeys();
        if (missing.Count > 0) return Empty(range, AppInsightsConnections.NotConfigured(missing));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(AppInsightsReader.Timeout);
        try
        {
            var rows = await runner.RunAsync(o.WorkspaceId!.Trim(), ApiProtectionQueries.All(range), cts.Token);
            if (!rows.TryGetValue(ApiProtectionQueries.TotalsName, out var totals)
                || !rows.TryGetValue(ApiProtectionQueries.LimitsName, out var limits)
                || !rows.TryGetValue(ApiProtectionQueries.ClientsName, out var clients)
                || !rows.TryGetValue(ApiProtectionQueries.TimelineName, out var timeline)
                || !rows.TryGetValue(ApiProtectionQueries.SuspectsName, out var suspects)
                || !rows.TryGetValue(ApiProtectionQueries.DegradesName, out var degrades))
                return Empty(range, AppInsightsConnections.NoData());

            var overview = new ApiProtectionOverview(AppInsightsConnections.Ok(), rangeKey, Now(),
                MapTotals(totals), MapLimits(limits), Defaults, ApiProtectionQueries.BucketLabel(range),
                clients.Rows.Select(Client).ToList(), suspects.Rows.Select(Suspect).ToList(),
                timeline.Rows.Select(Bucket).ToList(), degrades.Rows.Select(Degrade).ToList());
            cache.Set(cacheKey, overview, AppInsightsReader.CacheFor);
            return overview;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Текст ответа Azure в журнал не пишем (в нём бывает имя учётной записи) — только вид сбоя.
            logger.LogWarning("API protection: чтение Log Analytics не удалось ({Type})", ex.GetType().Name);
            return Empty(range, AppInsightsErrorClassifier.Classify(ex, AppInsightsReader.Timeout));
        }
    }

    private ApiProtectionOverview Empty(TimeSpan range, AppInsightsConnection connection) =>
        new(connection, AppInsightsRanges.Key(range), Now(), new ApiProtectionTotals(0, 0, 0, 0, 0, 0, 0, null, 0, 0, 0),
            null, Defaults, ApiProtectionQueries.BucketLabel(range), [], [], [], []);

    /// <summary>Итоги — одна строка; пустой ответ — как «ничего не было».</summary>
    private static ApiProtectionTotals MapTotals(AppInsightsRows rows)
    {
        var r = rows.Rows.Count > 0 ? rows.Rows[0] : new Dictionary<string, object?>();
        return new ApiProtectionTotals(
            AppInsightsRowMapper.Long(r, "Requests"), AppInsightsRowMapper.Long(r, "ApiRequests"),
            AppInsightsRowMapper.Long(r, "PageRequests"), AppInsightsRowMapper.Long(r, "Rejected"),
            AppInsightsRowMapper.Long(r, "PeakKeys"), AppInsightsRowMapper.Long(r, "Summaries"),
            AppInsightsRowMapper.Long(r, "Suspects"), AppInsightsRowMapper.Date(r, "LastSummaryAt"),
            AppInsightsRowMapper.Long(r, "Slowed"), AppInsightsRowMapper.Long(r, "Blocked"),
            AppInsightsRowMapper.Long(r, "Stripped"));
    }

    /// <summary>Нет строк — нет сводок — нет лимитов.</summary>
    private static ApiProtectionLimits? MapLimits(AppInsightsRows rows) =>
        rows.Rows.Count == 0
            ? null
            : new ApiProtectionLimits(AppInsightsRowMapper.Long(rows.Rows[0], "PerMinute"), AppInsightsRowMapper.Long(rows.Rows[0], "PerDay"));

    private static ApiProtectionClient Client(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Text(r, "Key"), AppInsightsRowMapper.Long(r, "Requests"), AppInsightsRowMapper.Long(r, "Rejected"),
        AppInsightsRowMapper.Long(r, "PeakHour"), AppInsightsRowMapper.Text(r, "Ua"),
        AppInsightsRowMapper.Bool(r, "SignedIn"), AppInsightsRowMapper.Bool(r, "Flagged"),
        AppInsightsRowMapper.Long(r, "Swimmers"), AppInsightsRowMapper.Long(r, "Competitions"),
        AppInsightsRowMapper.Long(r, "Stripped"),
        AppInsightsRowMapper.Date(r, "FirstSeen") ?? default, AppInsightsRowMapper.Date(r, "LastSeen") ?? default,
        AppInsightsRowMapper.Text(r, "UserId"), AppInsightsRowMapper.Long(r, "PagesPerMinute"));

    /// <summary><c>SignedIn</c> у записи — строка «True»/«False» (все свойства лога — строки), регистр не важен.</summary>
    private static ApiProtectionSuspect Suspect(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Date(r, "TimeGenerated") ?? default, AppInsightsRowMapper.Text(r, "Key"),
        AppInsightsRowMapper.Text(r, "Reason"), AppInsightsRowMapper.Long(r, "Requests"),
        AppInsightsRowMapper.Long(r, "Rejected"), AppInsightsRowMapper.Long(r, "Swimmers"),
        AppInsightsRowMapper.Long(r, "Competitions"), AppInsightsRowMapper.Text(r, "Ua"),
        string.Equals(AppInsightsRowMapper.Text(r, "SignedIn"), "true", StringComparison.OrdinalIgnoreCase),
        AppInsightsRowMapper.Text(r, "TopPaths"), AppInsightsRowMapper.Text(r, "UserId"), AppInsightsRowMapper.Text(r, "Ip"),
        AppInsightsRowMapper.Text(r, "Country"), AppInsightsRowMapper.Text(r, "City"));

    private static ApiProtectionDegrade Degrade(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Date(r, "TimeGenerated") ?? default, AppInsightsRowMapper.Text(r, "Key"),
        AppInsightsRowMapper.Long(r, "Stage"), AppInsightsRowMapper.Text(r, "Reason"), AppInsightsRowMapper.Long(r, "Requests"),
        AppInsightsRowMapper.Text(r, "Ua"),
        string.Equals(AppInsightsRowMapper.Text(r, "SignedIn"), "true", StringComparison.OrdinalIgnoreCase),
        AppInsightsRowMapper.Text(r, "UserId"), AppInsightsRowMapper.Text(r, "Ip"),
        AppInsightsRowMapper.Text(r, "Country"), AppInsightsRowMapper.Text(r, "City"));

    private static ApiProtectionBucket Bucket(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Date(r, "Bucket") ?? default, AppInsightsRowMapper.Long(r, "Requests"),
        AppInsightsRowMapper.Long(r, "Rejected"), AppInsightsRowMapper.Long(r, "PeakKeys"));

    private DateTime Now() => _time.GetUtcNow().UtcDateTime;
}
