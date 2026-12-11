using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Swimm.Application.Dtos;
using Swimm.Infrastructure.Services.AppInsights;
using Xunit;

namespace Swimm.Tests;

/// <summary>Страница /Admin/ApiProtection (З2б): разбор пяти таблиц, кэш по периодам, сбои Azure, пустая телеметрия.</summary>
public class ApiProtectionReaderTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
    private static readonly IReadOnlyDictionary<string, object?> NoRow = new Dictionary<string, object?>();

    private sealed class Runner : IAppInsightsQueryRunner
    {
        public int Calls { get; private set; }
        public Exception? Throw { get; set; }
        public string? Drop { get; set; }
        /// <summary>Пустая телеметрия: итоги — одна строка с null (maxif по пустому), остальные таблицы без строк.</summary>
        public bool Empty { get; set; }
        public IReadOnlyList<AppInsightsQuery> Last { get; private set; } = [];

        public Task<IReadOnlyDictionary<string, AppInsightsRows>> RunAsync(
            string workspaceId, IReadOnlyList<AppInsightsQuery> queries, CancellationToken ct)
        {
            Calls++;
            Last = queries;
            if (Throw is not null) throw Throw;
            var answer = new Dictionary<string, AppInsightsRows>
            {
                [ApiProtectionQueries.TotalsName] = new([Empty
                    ? new Dictionary<string, object?> { ["Requests"] = null, ["Summaries"] = 0L, ["LastSummaryAt"] = null, ["PeakKeys"] = null }
                    : new Dictionary<string, object?>
                    {
                        ["Requests"] = 1200L, ["ApiRequests"] = 900L, ["PageRequests"] = 300L, ["Rejected"] = 7L,
                        ["PeakKeys"] = 16L, ["Summaries"] = 12L, ["Suspects"] = 1L, ["LastSummaryAt"] = T0,
                        ["Slowed"] = 2L, ["Blocked"] = 1L, ["Stripped"] = 40L,
                    }]),
                [ApiProtectionQueries.LimitsName] = new(Empty
                    ? []
                    : [new Dictionary<string, object?> { ["PerMinute"] = 300L, ["PerDay"] = 15000L }]),
                [ApiProtectionQueries.ClientsName] = new(Empty
                    ? []
                    : [new Dictionary<string, object?>
                    {
                        ["Key"] = "ab12cd34", ["Requests"] = 800L, ["Rejected"] = 5L, ["PeakHour"] = 600L, ["Ua"] = "script",
                        ["SignedIn"] = false, ["Flagged"] = true, ["Swimmers"] = 210L, ["Competitions"] = 12L, ["Stripped"] = 33L,
                        ["FirstSeen"] = T0.AddHours(-3), ["LastSeen"] = T0, ["UserId"] = "7",
                    }]),
                [ApiProtectionQueries.TimelineName] = new(Empty
                    ? []
                    : [new Dictionary<string, object?> { ["Bucket"] = T0, ["Requests"] = 300L, ["Rejected"] = 2L, ["PeakKeys"] = 9L }]),
                [ApiProtectionQueries.SuspectsName] = new(Empty
                    ? []
                    : [new Dictionary<string, object?>
                    {
                        ["TimeGenerated"] = T0, ["Key"] = "ab12cd34", ["Reason"] = "swimmers", ["Requests"] = 700L,
                        ["Rejected"] = 0L, ["Swimmers"] = 200L, ["Competitions"] = 4L, ["Ua"] = "browser",
                        ["SignedIn"] = "True", ["TopPaths"] = "/api/swimmers/N=120;/api/clubs/N=5",
                        ["UserId"] = "42", ["Ip"] = "203.0.113.7", ["Country"] = "Israel", ["City"] = "Haifa",
                    }]),
                [ApiProtectionQueries.DegradesName] = new(Empty
                    ? []
                    : [new Dictionary<string, object?>
                    {
                        ["TimeGenerated"] = T0, ["Key"] = "ab12cd34", ["Stage"] = 3L, ["Reason"] = "threshold",
                        ["Requests"] = 5001L, ["Ua"] = "script", ["SignedIn"] = "False", ["UserId"] = "",
                        ["Ip"] = "203.0.113.7", ["Country"] = "Israel", ["City"] = null,
                    }]),
            };
            if (Drop is not null) answer.Remove(Drop);
            return Task.FromResult<IReadOnlyDictionary<string, AppInsightsRows>>(answer);
        }
    }

    private static (ApiProtectionReader Reader, Runner Runner) Make(AppInsightsOptions? options = null)
    {
        var runner = new Runner();
        var reader = new ApiProtectionReader(
            Options.Create(options ?? new AppInsightsOptions { WorkspaceId = "ws-test", ResourceId = "/subscriptions/x" }),
            runner, new MemoryCache(new MemoryCacheOptions()), NullLogger<ApiProtectionReader>.Instance);
        return (reader, runner);
    }

    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    [Fact]
    public async Task Maps_all_six_tables()
    {
        var (reader, runner) = Make();

        var o = await reader.GetOverviewAsync(Day);

        Assert.Equal(6, runner.Last.Count);
        Assert.Equal(AppInsightsStates.Ok, o.Connection.State);
        Assert.Equal("24h", o.Range);
        Assert.Equal(new ApiProtectionTotals(1200, 900, 300, 7, 16, 12, 1, T0, 2, 1, 40), o.Totals);
        Assert.Equal(new ApiProtectionLimits(300, 15000), o.Limits);
        Assert.Equal(new ApiProtectionThresholds(1500, 200, 100, 1000, 2000, 5000), o.Thresholds);
        Assert.Equal("1 час", o.BucketLabel);

        var client = Assert.Single(o.Clients);
        Assert.Equal(new ApiProtectionClient("ab12cd34", 800, 5, 600, "script", false, true, 210, 12, 33, T0.AddHours(-3), T0, "7"), client);
        Assert.Empty(o.UserNames); // имена подставляет контроллер и только в ProdAdmin
        Assert.Equal(new ApiProtectionBucket(T0, 300, 2, 9), Assert.Single(o.Timeline));

        var s = Assert.Single(o.Suspects);
        Assert.Equal(new ApiProtectionSuspect(T0, "ab12cd34", "swimmers", 700, 0, 200, 4, "browser", true,
            "/api/swimmers/N=120;/api/clubs/N=5", "42", "203.0.113.7", "Israel", "Haifa"), s);

        Assert.Equal(new ApiProtectionDegrade(T0, "ab12cd34", 3, "threshold", 5001, "script", false, "", "203.0.113.7",
            "Israel", ""), Assert.Single(o.Degrades));
    }

    /// <summary>Id для поиска имён — из всех трёх таблиц, без повторов; пустое и нечисловое (текст с прода) мимо.</summary>
    [Fact]
    public async Task User_ids_are_collected_from_all_tables()
    {
        var (reader, _) = Make();
        var o = await reader.GetOverviewAsync(Day);
        o = o with { Degrades = [o.Degrades[0] with { UserId = "42" }, o.Degrades[0] with { UserId = "x1" }] };

        var ids = Swimm.Application.Mapping.ApiProtectionUserIds.Collect(o);

        Assert.Equal([7, 42], ids.Order());
        var keys = Swimm.Application.Mapping.ApiProtectionUserIds.ToKeys(new Dictionary<int, string> { [7] = "Vlad" });
        Assert.Equal("Vlad", keys["7"]);
    }

    [Fact]
    public async Task Limits_are_null_when_there_are_no_summaries()
    {
        var (reader, runner) = Make();
        runner.Empty = true;

        var o = await reader.GetOverviewAsync(Day);

        Assert.Null(o.Limits);
    }

    [Fact]
    public async Task Empty_telemetry_is_ok_with_zeros_not_a_failure()
    {
        var (reader, runner) = Make();
        runner.Empty = true;

        var o = await reader.GetOverviewAsync(Day);

        Assert.Equal(AppInsightsStates.Ok, o.Connection.State);
        Assert.Equal(new ApiProtectionTotals(0, 0, 0, 0, 0, 0, 0, null, 0, 0, 0), o.Totals);
        Assert.Empty(o.Clients);
        Assert.Empty(o.Suspects);
        Assert.Empty(o.Timeline);
    }

    [Fact]
    public async Task Cached_per_range_and_bypassed_by_refresh()
    {
        var (reader, runner) = Make();

        await reader.GetOverviewAsync(Day);
        await reader.GetOverviewAsync(Day);
        Assert.Equal(1, runner.Calls);

        // Другой период — другой ключ кэша.
        var week = await reader.GetOverviewAsync(TimeSpan.FromDays(7));
        Assert.Equal(2, runner.Calls);
        Assert.Equal("7d", week.Range);
        Assert.Equal("6 часов", week.BucketLabel);

        await reader.GetOverviewAsync(Day, refresh: true);
        Assert.Equal(3, runner.Calls);
    }

    [Fact]
    public async Task Not_configured_does_not_call_azure()
    {
        var (reader, runner) = Make(new AppInsightsOptions());

        var o = await reader.GetOverviewAsync(Day);

        Assert.Equal(AppInsightsStates.NotConfigured, o.Connection.State);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task Azure_failure_is_a_state_not_an_exception()
    {
        var (reader, runner) = Make();
        runner.Throw = new InvalidOperationException("boom");

        var o = await reader.GetOverviewAsync(Day);

        Assert.NotEqual(AppInsightsStates.Ok, o.Connection.State);
        Assert.Empty(o.Clients);
        Assert.Equal(0, o.Totals.Requests);
    }

    [Theory]
    [InlineData("totals")]
    [InlineData("limits")]
    [InlineData("clients")]
    [InlineData("timeline")]
    [InlineData("suspects")]
    [InlineData("degrades")]
    public async Task Missing_table_is_no_data_and_not_cached(string dropped)
    {
        var (reader, runner) = Make();
        runner.Drop = dropped;

        Assert.Equal(AppInsightsStates.NoData, (await reader.GetOverviewAsync(Day)).Connection.State);
        Assert.Equal(AppInsightsStates.NoData, (await reader.GetOverviewAsync(Day)).Connection.State);
        Assert.Equal(2, runner.Calls);
    }

    [Fact]
    public void Row_mapper_turns_null_aggregates_into_zero_and_null_date()
    {
        var row = new Dictionary<string, object?> { ["PeakKeys"] = null, ["LastSummaryAt"] = null };
        Assert.Equal(0, AppInsightsRowMapper.Long(row, "PeakKeys"));
        Assert.Null(AppInsightsRowMapper.Date(row, "LastSummaryAt"));
        Assert.Equal(0, AppInsightsRowMapper.Long(NoRow, "Requests"));
    }
}
