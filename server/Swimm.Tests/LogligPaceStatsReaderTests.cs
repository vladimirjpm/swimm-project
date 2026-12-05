using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Swimm.Application.Dtos;
using Swimm.Infrastructure.Services.AppInsights;
using Xunit;

namespace Swimm.Tests;

/// <summary>Статистика обращений к loglig за неделю: разбор строк, роли, кэш, сбои Azure.</summary>
public class LogligPaceStatsReaderTests
{
    private static readonly DateTime BlockAt = new(2026, 12, 5, 2, 38, 38, DateTimeKind.Utc);

    private sealed class Runner : IAppInsightsQueryRunner
    {
        public int Calls { get; private set; }
        public Exception? Throw { get; set; }
        public bool DropDays { get; set; }

        public Task<IReadOnlyDictionary<string, AppInsightsRows>> RunAsync(
            string workspaceId, IReadOnlyList<AppInsightsQuery> queries, CancellationToken ct)
        {
            Calls++;
            if (Throw is not null) throw Throw;
            var answer = new Dictionary<string, AppInsightsRows>
            {
                [LogligPaceStatsReader.BlocksName] = new([new Dictionary<string, object?>
                {
                    ["AppRoleName"] = "swimhub-web", ["BlockAt"] = BlockAt, ["Refused"] = 11L,
                    ["LastRefusedAt"] = BlockAt.AddSeconds(20), ["Before5"] = 149L, ["Before10"] = 149L,
                    ["Before30"] = 149L, ["Before60"] = 149L, ["NextOkAt"] = null,
                }]),
            };
            if (!DropDays)
                answer[LogligPaceStatsReader.DaysName] = new([new Dictionary<string, object?>
                {
                    ["Day"] = BlockAt.Date, ["AppRoleName"] = "swimhub-prodadmin", ["Requests"] = 305L,
                    ["PeakPerMinute"] = 38L, ["PeakPer10Min"] = 129L, ["Refused429"] = 5L,
                    ["OtherFailed"] = 0L, ["OtherCodes"] = "",
                }]);
            return Task.FromResult<IReadOnlyDictionary<string, AppInsightsRows>>(answer);
        }
    }

    private static (LogligPaceStatsReader Reader, Runner Runner) Make(AppInsightsOptions? options = null)
    {
        var runner = new Runner();
        var reader = new LogligPaceStatsReader(
            Options.Create(options ?? new AppInsightsOptions { WorkspaceId = "ws-test", ResourceId = "/subscriptions/x" }),
            runner, new MemoryCache(new MemoryCacheOptions()), NullLogger<LogligPaceStatsReader>.Instance);
        return (reader, runner);
    }

    [Fact]
    public async Task Maps_rows_and_short_role_names()
    {
        var (reader, _) = Make();

        var stats = await reader.GetAsync();

        Assert.Equal(AppInsightsStates.Ok, stats.Connection.State);
        var block = Assert.Single(stats.Blocks);
        Assert.Equal("prod", block.Role);
        Assert.Equal(BlockAt, block.BlockAt);
        Assert.Equal(149, block.Before5);
        Assert.Equal(11, block.Refused);
        Assert.Null(block.NextOkAt);                     // после отказа ещё не ходили
        var day = Assert.Single(stats.Days);
        Assert.Equal("prodadmin", day.Role);
        Assert.Equal(305, day.Requests);
        Assert.Equal(38, day.PeakPerMinute);
        Assert.Equal(5, day.Refused429);
    }

    [Fact]
    public async Task Caches_successful_answer_and_refresh_bypasses_it()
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
        var (reader, runner) = Make(new AppInsightsOptions { ResourceId = "/subscriptions/x" });

        var stats = await reader.GetAsync();

        Assert.Equal(AppInsightsStates.NotConfigured, stats.Connection.State);
        Assert.Equal(0, runner.Calls);
        Assert.Empty(stats.Blocks);
    }

    [Fact]
    public async Task Azure_failure_becomes_state_and_is_not_cached()
    {
        var (reader, runner) = Make();
        runner.Throw = new InvalidOperationException("boom");

        var failed = await reader.GetAsync();
        Assert.NotEqual(AppInsightsStates.Ok, failed.Connection.State);

        runner.Throw = null;
        Assert.Equal(AppInsightsStates.Ok, (await reader.GetAsync()).Connection.State);
        Assert.Equal(2, runner.Calls);
    }

    [Fact]
    public async Task Missing_table_is_no_data()
    {
        var (reader, runner) = Make();
        runner.DropDays = true;

        Assert.Equal(AppInsightsStates.NoData, (await reader.GetAsync()).Connection.State);
    }

    [Fact]
    public void Queries_cover_both_hosts_and_week()
    {
        foreach (var kql in new[] { LogligPaceStatsReader.BlocksKql, LogligPaceStatsReader.DaysKql })
        {
            Assert.Contains("Target has 'loglig'", kql);
            Assert.Contains("Target has 'isr.org.il'", kql);
            Assert.Contains("ago(7d)", kql);
        }
    }
}
