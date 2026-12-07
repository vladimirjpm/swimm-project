using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Swimm.Application.Dtos;
using Swimm.Infrastructure.Services.AppInsights;
using Xunit;

namespace Swimm.Tests;

/// <summary>Посетители прод-сайта за неделю (блок на /Admin/AppInsights): разбор строк, кэш, сбои Azure, KQL.</summary>
public class VisitorStatsReaderTests
{
    private static readonly DateTime Day = new(2026, 12, 7, 0, 0, 0, DateTimeKind.Utc);

    private sealed class Runner : IAppInsightsQueryRunner
    {
        public int Calls { get; private set; }
        public Exception? Throw { get; set; }
        public bool DropPlaces { get; set; }
        public IReadOnlyList<AppInsightsQuery> Last { get; private set; } = [];

        public Task<IReadOnlyDictionary<string, AppInsightsRows>> RunAsync(
            string workspaceId, IReadOnlyList<AppInsightsQuery> queries, CancellationToken ct)
        {
            Calls++;
            Last = queries;
            if (Throw is not null) throw Throw;
            var answer = new Dictionary<string, AppInsightsRows>
            {
                [VisitorStatsReader.DaysName] = new([new Dictionary<string, object?>
                {
                    ["Day"] = Day, ["Humans"] = 41L, ["SignedIn"] = 6L, ["PageLoads"] = 120L,
                    ["BotPageLoads"] = 33L, ["BotRequests"] = 140L, ["ScannerRequests"] = 9L,
                }]),
            };
            if (!DropPlaces)
                answer[VisitorStatsReader.PlacesName] = new([new Dictionary<string, object?>
                {
                    ["Country"] = "Israel", ["City"] = "Netanya", ["Humans"] = 17L,
                }]);
            return Task.FromResult<IReadOnlyDictionary<string, AppInsightsRows>>(answer);
        }
    }

    private static (VisitorStatsReader Reader, Runner Runner) Make(AppInsightsOptions? options = null)
    {
        var runner = new Runner();
        var reader = new VisitorStatsReader(
            Options.Create(options ?? new AppInsightsOptions { WorkspaceId = "ws-test", ResourceId = "/subscriptions/x" }),
            runner, new MemoryCache(new MemoryCacheOptions()), NullLogger<VisitorStatsReader>.Instance);
        return (reader, runner);
    }

    [Fact]
    public async Task Maps_days_and_places()
    {
        var (reader, _) = Make();

        var stats = await reader.GetAsync();

        Assert.Equal(AppInsightsStates.Ok, stats.Connection.State);
        Assert.Equal(new VisitorDay(Day, 41, 6, 120, 33, 140, 9), Assert.Single(stats.Days));
        Assert.Equal(new VisitorPlace("Israel", "Netanya", 17), Assert.Single(stats.Places));
    }

    [Fact]
    public async Task Cached_until_refresh()
    {
        var (reader, runner) = Make();

        await reader.GetAsync();
        await reader.GetAsync();
        Assert.Equal(1, runner.Calls);

        await reader.GetAsync(refresh: true);
        Assert.Equal(2, runner.Calls);
    }

    [Fact]
    public async Task Not_configured_does_not_call_azure()
    {
        var (reader, runner) = Make(new AppInsightsOptions());

        var stats = await reader.GetAsync();

        Assert.Equal(AppInsightsStates.NotConfigured, stats.Connection.State);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task Azure_failure_is_a_state_not_an_exception()
    {
        var (reader, runner) = Make();
        runner.Throw = new InvalidOperationException("boom");

        var stats = await reader.GetAsync();

        Assert.NotEqual(AppInsightsStates.Ok, stats.Connection.State);
        Assert.Empty(stats.Days);
    }

    [Fact]
    public async Task Partial_answer_is_no_data_and_not_cached()
    {
        var (reader, runner) = Make();
        runner.DropPlaces = true;

        Assert.Equal(AppInsightsStates.NoData, (await reader.GetAsync()).Connection.State);
        Assert.Equal(AppInsightsStates.NoData, (await reader.GetAsync()).Connection.State);
        Assert.Equal(2, runner.Calls);
    }

    [Fact]
    public void Queries_read_only_the_site_for_a_week_by_israeli_day()
    {
        foreach (var kql in new[] { VisitorStatsReader.DaysKql, VisitorStatsReader.PlacesKql })
        {
            Assert.Contains("ago(7d)", kql);
            Assert.Contains($"AppRoleName == '{AppInsightsRoles.WebRoleName}'", kql);
        }
        Assert.Contains("datetime_utc_to_local(TimeGenerated, 'Asia/Jerusalem')", VisitorStatsReader.DaysKql);
        Assert.Contains("Human == 'new'", VisitorStatsReader.PlacesKql);
    }
}
