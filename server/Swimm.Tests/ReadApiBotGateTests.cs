using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.API.Hosting;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>Лимит одновременных запросов ботов: 2 на бота, 4 на всех, ожидание, 429 (22.12.2026).</summary>
public class ReadApiBotGateTests
{
    private const string Claude = "Mozilla/5.0 (compatible; ClaudeBot/1.0)";
    private const string Google = "Mozilla/5.0 (compatible; Googlebot/2.1)";
    private const string Browser = "Mozilla/5.0 (iPhone) Safari/604.1";

    /// <summary>Запрос, который «выполняется», пока его не отпустят.</summary>
    private sealed class Call
    {
        public readonly DefaultHttpContext Http = new();
        public readonly TaskCompletionSource Work = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly CancellationTokenSource Client = new();
        public volatile bool Running;
        public Task Task = Task.CompletedTask;
    }

    private sealed class Rig
    {
        public readonly AdminSettingsService Settings = new(new MemoryCache(new MemoryCacheOptions()));
        public readonly SearchBotVerifierTests.FakeDns Dns = new();
        public readonly ReadApiBotGate Gate;

        public Rig(ReadApiDegradeOptions? options = null)
        {
            var watch = new ReadApiWatch(new ReadApiWatchOptions(true, 100_000, 100_000, 100_000, 5),
                new ReadApiLimits(true, 300, 15_000, 2), TimeProvider.System, NullLoggerFactory.Instance);
            Gate = new ReadApiBotGate(options ?? ReadApiDegradeOptions.Default, watch,
                new SearchBotVerifier(Dns, TimeProvider.System), TimeProvider.System, Settings);
        }

        public Call Start(string ip = "203.0.113.7", string ua = Claude, string path = "/api/clubs/1/overview")
        {
            var call = new Call();
            call.Http.Request.Method = "GET";
            call.Http.Request.Path = path;
            call.Http.Request.Headers.UserAgent = ua;
            call.Http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            call.Http.Response.Body = new MemoryStream();
            call.Http.RequestAborted = call.Client.Token;
            call.Task = Gate.InvokeAsync(call.Http, async () =>
            {
                call.Running = true;
                await call.Work.Task;
            });
            return call;
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task Third_request_of_one_bot_waits_and_runs_when_a_place_frees()
    {
        var rig = new Rig();
        var calls = Enumerable.Range(0, 3).Select(_ => rig.Start()).ToList();
        Assert.Equal([true, true, false], calls.Select(c => c.Running));

        calls[0].Work.SetResult();
        await Until(() => calls[2].Running);
        calls[1].Work.SetResult();
        calls[2].Work.SetResult();
        await Task.WhenAll(calls.Select(c => c.Task));
        Assert.All(calls, c => Assert.Equal(200, c.Http.Response.StatusCode));
        Assert.Equal((0, 0), rig.Gate.Snapshot);
    }

    [Fact]
    public async Task Total_limit_holds_across_addresses_and_a_full_client_does_not_block_others()
    {
        var rig = new Rig();
        var a = Enumerable.Range(0, 3).Select(_ => rig.Start("203.0.113.1")).ToList(); // третий ждёт свой лимит
        var b = Enumerable.Range(0, 2).Select(_ => rig.Start("203.0.113.2")).ToList();
        var c = rig.Start("203.0.113.3"); // ждёт общий лимит
        Assert.Equal((4, 2), rig.Gate.Snapshot);

        b[0].Work.SetResult(); // место общее, но «a» упёрся в свой лимит — идёт «c», хотя пришёл позже
        await Until(() => c.Running);
        Assert.False(a[2].Running);

        foreach (var x in a.Append(b[1]).Append(c)) x.Work.TrySetResult();
        await Task.WhenAll(a.Append(b[1]).Append(c).Select(x => x.Task));
        Assert.Equal((0, 0), rig.Gate.Snapshot);
    }

    [Fact]
    public async Task Not_served_in_time_gets_429_with_retry_after()
    {
        var rig = new Rig();
        Assert.True(rig.Settings.Update(ReadApiRules.BotConcurrentWaitKey, "1"));
        var busy = new[] { rig.Start(), rig.Start() };
        var late = rig.Start();
        await late.Task;

        Assert.False(late.Running);
        Assert.Equal(429, late.Http.Response.StatusCode);
        Assert.Equal("1", late.Http.Response.Headers.RetryAfter.ToString());
        Assert.Contains("error", Encoding.UTF8.GetString(((MemoryStream)late.Http.Response.Body).ToArray()));
        Assert.Equal((2, 0), rig.Gate.Snapshot);
        foreach (var x in busy) x.Work.SetResult();
        await Task.WhenAll(busy.Select(x => x.Task));
    }

    [Fact]
    public async Task Gone_client_leaves_the_queue()
    {
        var rig = new Rig();
        rig.Start();
        rig.Start();
        var gone = rig.Start();
        gone.Client.Cancel();
        await gone.Task;
        Assert.False(gone.Running);
        Assert.Equal((2, 0), rig.Gate.Snapshot);
    }

    [Fact]
    public async Task Failed_request_frees_its_place()
    {
        var rig = new Rig();
        var call = rig.Start();
        call.Work.SetException(new InvalidOperationException());
        await Assert.ThrowsAsync<InvalidOperationException>(() => call.Task);
        Assert.Equal((0, 0), rig.Gate.Snapshot);
    }

    [Fact]
    public async Task Queue_of_one_client_is_bounded()
    {
        var rig = new Rig();
        for (var i = 0; i < 2 + ReadApiRules.BotMaxWaitingPerClient; i++) rig.Start();
        var extra = rig.Start();
        await extra.Task;
        Assert.Equal(429, extra.Http.Response.StatusCode);
        Assert.Equal((2, ReadApiRules.BotMaxWaitingPerClient), rig.Gate.Snapshot);
    }

    [Theory]
    [InlineData("203.0.113.7", Browser, "/api/results")]   // человек, в том числе за адресом бота
    [InlineData("203.0.113.7", Claude, "/assets/app.js")]  // не чтение
    [InlineData("66.249.66.1", Google, "/api/results")]    // настоящий Googlebot
    [InlineData("10.0.0.5", Claude, "/api/results")]       // AlwaysAllow
    public void Not_limited(string ip, string ua, string path)
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with { AlwaysAllow = ReadApiAccessList.Parse(["10.0.0.0/8"]) });
        rig.Dns.Google("66.249.66.1");
        Assert.All(Enumerable.Range(0, 10).Select(_ => rig.Start(ip, ua, path)).ToList(), c => Assert.True(c.Running));
    }

    [Fact]
    public void Fake_googlebot_is_limited_and_the_switch_turns_the_limit_off()
    {
        var rig = new Rig();
        Assert.Equal(2, Enumerable.Range(0, 5).Select(_ => rig.Start(ua: Google)).ToList().Count(c => c.Running));

        var off = new Rig();
        Assert.True(off.Settings.Update(ReadApiRules.BotLimitsKey, "false"));
        Assert.All(Enumerable.Range(0, 5).Select(_ => off.Start()).ToList(), c => Assert.True(c.Running));
    }
}
