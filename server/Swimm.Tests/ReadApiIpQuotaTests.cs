using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.API.Hosting;
using Swimm.API.Pages.Admin;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>Свой суточный лимит на адрес (З3г): разбор списка, счёт, полночь по Израилю, запись в базу.</summary>
public class ReadApiIpQuotaTests
{
    private const string Thief = "141.226.13.176";

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Set(DateTimeOffset to) => _now = to;
    }

    private sealed class FakeStore : IReadApiIpQuotaStore
    {
        public readonly Dictionary<(DateOnly, string), (int Used, int Rejected)> Rows = [];
        public bool Fail;
        public int Loads;

        public Task<IReadOnlyList<ReadApiIpQuotaCount>> LoadDayAsync(DateOnly day, CancellationToken ct = default)
        {
            Loads++;
            if (Fail) throw new InvalidOperationException("db down");
            IReadOnlyList<ReadApiIpQuotaCount> list = Rows.Where(r => r.Key.Item1 == day)
                .Select(r => new ReadApiIpQuotaCount(r.Key.Item2, r.Value.Used, r.Value.Rejected)).ToList();
            return Task.FromResult(list);
        }

        public Task AddAsync(IReadOnlyCollection<ReadApiIpQuotaDelta> deltas, CancellationToken ct = default)
        {
            if (Fail) throw new InvalidOperationException("db down");
            foreach (var d in deltas)
            {
                Rows.TryGetValue((d.Day, d.Rule), out var r);
                Rows[(d.Day, d.Rule)] = (r.Used + d.Used, r.Rejected + d.Rejected);
            }
            return Task.CompletedTask;
        }

        public Task PruneAsync(DateOnly before, CancellationToken ct = default)
        {
            foreach (var k in Rows.Keys.Where(k => k.Item1 < before).ToList()) Rows.Remove(k);
            return Task.CompletedTask;
        }
    }

    /// <summary>12:00 UTC = 14:00 по Израилю (зима, UTC+2).</summary>
    private sealed class Rig
    {
        public readonly TestClock Clock = new(new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
        public readonly AdminSettingsService Settings = new(new MemoryCache(new MemoryCacheOptions()));
        public readonly ReadApiWatch Watch;
        public readonly ReadApiIpQuota Quota;
        public readonly FakeStore Store = new();
        public readonly ReadApiIpQuotaFlusher Flusher;

        public Rig(string rules)
        {
            Assert.True(Settings.Update(ReadApiIpQuotaRules.SettingKey, rules));
            var loggers = NullLoggerFactory.Instance;
            Watch = new ReadApiWatch(new ReadApiWatchOptions(true, 100_000, 100_000, 100_000, 5),
                new ReadApiLimits(true, 300, 15_000, 2), Clock, loggers);
            Quota = new ReadApiIpQuota(Settings, Watch, Clock, loggers);
            Flusher = new ReadApiIpQuotaFlusher(Quota, Store, Clock, NullLogger<ReadApiIpQuotaFlusher>.Instance);
        }

        public async Task<(bool Passed, DefaultHttpContext Http)> Hit(string ip = Thief, string? userId = null,
            string path = "/api/results", string method = "GET")
        {
            var http = new DefaultHttpContext();
            http.Request.Method = method;
            http.Request.Path = path;
            http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            http.Response.Body = new MemoryStream();
            if (userId is not null)
                http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "test"));
            var tally = Watch.Record(http, rejected: false);
            var passed = await Quota.ApplyAsync(http, tally?.Key ?? ReadApiRateLimiter.PartitionKey(http));
            return (passed, http);
        }

        public async Task<int> Passed(int times, string ip = Thief)
        {
            var n = 0;
            for (var i = 0; i < times; i++) if ((await Hit(ip)).Passed) n++;
            return n;
        }
    }

    // ── Разбор списка ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Parse_reads_addresses_subnets_and_spaces_around_equals()
    {
        var set = ReadApiIpQuotaRules.Parse("141.226.13.176=100; 203.0.113.9/24 = 0,\n2001:db8::/32=5");
        Assert.Empty(set.Invalid);
        Assert.Equal(["141.226.13.176/32", "203.0.113.0/24", "2001:db8::/32"], set.Rules.Select(r => r.Key));
        Assert.Equal([100, 0, 5], set.Rules.Select(r => r.Limit));
    }

    [Theory]
    [InlineData("141.226.13.176")]          // без лимита
    [InlineData("141.226.13.176=")]
    [InlineData("141.226.13.176=-1")]
    [InlineData("141.226.13.176=abc")]
    [InlineData("12=100")]                  // не адрес
    [InlineData("141.226.13.176=2000000")]  // больше потолка
    public void Parse_rejects_bad_items(string text)
    {
        Assert.False(ReadApiIpQuotaRules.IsValidSetting(text));
    }

    [Fact]
    public void Empty_setting_is_valid_and_has_no_rules()
    {
        Assert.True(ReadApiIpQuotaRules.IsValidSetting(""));
        Assert.Empty(ReadApiIpQuotaRules.Parse("  ").Rules);
    }

    [Fact]
    public void Repeated_network_keeps_last_limit()
    {
        var set = ReadApiIpQuotaRules.Parse("1.2.3.4=100; 1.2.3.4/32=7");
        Assert.Equal(7, Assert.Single(set.Rules).Limit);
    }

    [Fact]
    public void Match_prefers_narrowest_rule()
    {
        var set = ReadApiIpQuotaRules.Parse("203.0.113.0/24=0; 203.0.113.7=50");
        Assert.Equal(50, set.Match(IPAddress.Parse("203.0.113.7"))!.Limit);
        Assert.Equal(0, set.Match(IPAddress.Parse("203.0.113.8"))!.Limit);
        Assert.Null(set.Match(IPAddress.Parse("198.51.100.1")));
        Assert.Equal(50, set.Match(IPAddress.Parse("::ffff:203.0.113.7"))!.Limit);
    }

    [Fact]
    public void Day_and_retry_follow_israel_midnight()
    {
        // 22:30 UTC 08.12 = 00:30 09.12 по Израилю.
        var late = new DateTimeOffset(2026, 12, 8, 22, 30, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 12, 9), ReadApiIpQuotaRules.Day(late));
        var noon = new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromHours(10), ReadApiIpQuotaRules.UntilNextDay(noon));
    }

    // ── Счёт ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Limit_lets_exactly_n_then_429_until_midnight()
    {
        var rig = new Rig(Thief + "=3");
        Assert.Equal(3, await rig.Passed(5));

        var (passed, http) = await rig.Hit();
        Assert.False(passed);
        Assert.Equal(StatusCodes.Status429TooManyRequests, http.Response.StatusCode);
        Assert.Equal("36000", http.Response.Headers.RetryAfter.ToString()); // 14:00 → полночь
    }

    [Fact]
    public async Task Zero_blocks_from_first_request_and_other_addresses_pass()
    {
        var rig = new Rig("203.0.113.0/24=0");
        Assert.False((await rig.Hit("203.0.113.50")).Passed);
        Assert.True((await rig.Hit("198.51.100.1")).Passed);
    }

    [Fact]
    public async Task Subnet_is_one_shared_wallet()
    {
        var rig = new Rig("203.0.113.0/24=2");
        Assert.True((await rig.Hit("203.0.113.1")).Passed);
        Assert.True((await rig.Hit("203.0.113.2")).Passed);
        Assert.False((await rig.Hit("203.0.113.3")).Passed);
    }

    [Fact]
    public async Task Signed_in_user_is_counted_by_address()
    {
        var rig = new Rig(Thief + "=1");
        Assert.True((await rig.Hit(userId: "u1")).Passed);
        Assert.False((await rig.Hit(userId: "u2")).Passed);
    }

    [Fact]
    public async Task Writes_are_not_counted()
    {
        var rig = new Rig(Thief + "=1");
        Assert.True((await rig.Hit(method: "POST")).Passed);
        Assert.True((await rig.Hit(method: "POST")).Passed);
        Assert.True((await rig.Hit()).Passed);
        Assert.False((await rig.Hit()).Passed);
    }

    [Fact]
    public async Task New_israel_day_resets_count()
    {
        var rig = new Rig(Thief + "=1");
        Assert.Equal(1, await rig.Passed(2));
        rig.Clock.Set(new DateTimeOffset(2026, 12, 8, 22, 1, 0, TimeSpan.Zero)); // 00:01 по Израилю
        Assert.True((await rig.Hit()).Passed);
    }

    [Fact]
    public async Task Setting_change_applies_without_restart()
    {
        var rig = new Rig(Thief + "=1");
        Assert.Equal(1, await rig.Passed(2));
        Assert.True(rig.Settings.Update(ReadApiIpQuotaRules.SettingKey, Thief + "=5"));
        Assert.True((await rig.Hit()).Passed);
        Assert.True(rig.Settings.Update(ReadApiIpQuotaRules.SettingKey, ""));
        Assert.Equal(10, await rig.Passed(10));
    }

    // ── База ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Count_from_db_survives_restart()
    {
        var rig = new Rig(Thief + "=3");
        rig.Store.Rows[(new DateOnly(2026, 12, 8), Thief + "/32")] = (2, 0); // насчитано до выката
        await rig.Flusher.TickAsync(default);
        Assert.Equal(1, await rig.Passed(3));
    }

    [Fact]
    public async Task Requests_before_load_are_added_not_lost_or_doubled()
    {
        var rig = new Rig(Thief + "=10");
        Assert.Equal(2, await rig.Passed(2));                 // до загрузки
        rig.Store.Rows[(new DateOnly(2026, 12, 8), Thief + "/32")] = (5, 0);
        await rig.Flusher.TickAsync(default);                 // загрузка + первая запись
        Assert.Equal((7, 0), rig.Store.Rows[(new DateOnly(2026, 12, 8), Thief + "/32")]);
        Assert.Equal(3, await rig.Passed(5));                  // 7 + 3 = 10
        await rig.Flusher.TickAsync(default);
        Assert.Equal((10, 2), rig.Store.Rows[(new DateOnly(2026, 12, 8), Thief + "/32")]);
    }

    [Fact]
    public async Task Failed_write_is_retried_next_tick()
    {
        var rig = new Rig(Thief + "=10");
        await rig.Flusher.TickAsync(default);
        await rig.Passed(3);
        rig.Store.Fail = true;
        await rig.Flusher.TickAsync(default);
        rig.Store.Fail = false;
        await rig.Flusher.TickAsync(default);
        Assert.Equal((3, 0), rig.Store.Rows[(new DateOnly(2026, 12, 8), Thief + "/32")]);
    }

    [Fact]
    public async Task Failed_load_blocks_writes_until_it_succeeds()
    {
        var rig = new Rig(Thief + "=10");
        rig.Store.Fail = true;
        await rig.Passed(2);
        await rig.Flusher.TickAsync(default);
        Assert.False(rig.Quota.Loaded);
        rig.Store.Fail = false;
        await rig.Flusher.TickAsync(default);
        Assert.True(rig.Quota.Loaded);
        Assert.Equal((2, 0), rig.Store.Rows[(new DateOnly(2026, 12, 8), Thief + "/32")]);
    }

    [Fact]
    public async Task Old_counts_are_pruned()
    {
        var rig = new Rig("");
        rig.Store.Rows[(new DateOnly(2026, 10, 1), "1.2.3.4/32")] = (1, 0);
        rig.Store.Rows[(new DateOnly(2026, 12, 1), "1.2.3.4/32")] = (1, 0);
        await rig.Flusher.TickAsync(default);
        Assert.Equal([new DateOnly(2026, 12, 1)], rig.Store.Rows.Keys.Select(k => k.Item1));
    }

    // ── Страница ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Page_rows_keep_setting_order_and_show_removed_rules()
    {
        var rules = ReadApiIpQuotaRules.Parse("9.9.9.9=5; 1.1.1.1=7");
        var rows = ApiProtectionModel.BuildIpQuota(rules,
            [new("1.1.1.1/32", 7, 1), new("5.5.5.5/32", 3, 0)]);
        Assert.Equal(
            [new ApiProtectionIpQuotaRow("9.9.9.9/32", 5, 0, 0), new("1.1.1.1/32", 7, 7, 1), new("5.5.5.5/32", null, 3, 0)],
            rows);
    }

    [Fact]
    public void Settings_reject_bad_list()
    {
        var settings = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        Assert.False(settings.Update(ReadApiIpQuotaRules.SettingKey, "1.2.3.4=lots"));
        Assert.True(settings.Update(ReadApiIpQuotaRules.SettingKey, "1.2.3.4=100"));
    }
}
