using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Swimm.API.Hosting;
using Xunit;

namespace Swimm.Tests;

/// <summary>Глобальный лимит чтения (З1): ключи, окна, прогрев, настройки.</summary>
public class ReadApiRateLimiterTests
{
    private static readonly ReadApiLimits Small = new(true, 3, 5, 2);

    private static DefaultHttpContext Ctx(string path = "/api/results", string method = "GET",
        string ip = "203.0.113.5", string? userId = null, bool warmup = false)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.Request.Path = path;
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        if (warmup) http.Request.Headers["X-Swimm-Warmup"] = "1";
        if (userId is not null)
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId)], "test"));
        return http;
    }

    private static bool Allowed(PartitionedRateLimiter<HttpContext> limiter, HttpContext http)
    {
        using var lease = limiter.AttemptAcquire(http);
        return lease.IsAcquired;
    }

    private static int CountAllowed(PartitionedRateLimiter<HttpContext> limiter, Func<HttpContext> make, int tries)
    {
        var ok = 0;
        for (var i = 0; i < tries; i++) if (Allowed(limiter, make())) ok++;
        return ok;
    }

    [Fact]
    public async Task Anonymous_BlockedAfterPerMinute_OtherIpPasses()
    {
        using var limiter = ReadApiRateLimiter.Create(Small);
        for (var i = 0; i < 3; i++)
        {
            using var lease = await limiter.AcquireAsync(Ctx());
            Assert.True(lease.IsAcquired);
        }
        using var denied = await limiter.AcquireAsync(Ctx());
        Assert.False(denied.IsAcquired);
        Assert.True(Allowed(limiter, Ctx(ip: "203.0.113.6")));
    }

    [Fact]
    public void SignedIn_KeyIsUserId_DoubleBudget_IndependentOfIp()
    {
        var a = Ctx(userId: "42");
        Assert.Equal("u:42", ReadApiRateLimiter.PartitionKey(a));

        using var limiter = ReadApiRateLimiter.Create(Small);
        var n = 0;
        Assert.Equal(6, CountAllowed(limiter, () => Ctx(userId: "42", ip: $"203.0.113.{10 + n++}"), 10));
    }

    [Fact]
    public void Anonymous_KeyIsNormalizedIp_UnknownWhenNoAddress()
    {
        var mapped = Ctx(ip: "::ffff:203.0.113.5");
        Assert.Equal("ip:203.0.113.5", ReadApiRateLimiter.PartitionKey(mapped));

        var none = Ctx();
        none.Connection.RemoteIpAddress = null;
        Assert.Equal("ip:unknown", ReadApiRateLimiter.PartitionKey(none));
    }

    [Fact]
    public void NonReads_DoNotSpendBudget()
    {
        using var limiter = ReadApiRateLimiter.Create(Small);
        for (var i = 0; i < 20; i++)
        {
            Assert.True(Allowed(limiter, Ctx(method: "POST")));
            Assert.True(Allowed(limiter, Ctx(path: "/assets/app.js")));
        }
        Assert.Equal(3, CountAllowed(limiter, () => Ctx(), 10));
    }

    [Fact]
    public void Warmup_NeedsHeaderAndLoopback()
    {
        using var limiter = ReadApiRateLimiter.Create(Small);
        Assert.Equal(20, CountAllowed(limiter, () => Ctx(ip: "127.0.0.1", warmup: true), 20));
        // только заголовок, адрес внешний
        Assert.Equal(3, CountAllowed(limiter, () => Ctx(ip: "203.0.113.7", warmup: true), 10));
        // только loopback, без заголовка
        Assert.Equal(3, CountAllowed(limiter, () => Ctx(ip: "127.0.0.1"), 10));
    }

    [Fact]
    public void Disabled_NobodyLimited()
    {
        using var limiter = ReadApiRateLimiter.Create(Small with { Enabled = false });
        Assert.Equal(50, CountAllowed(limiter, () => Ctx(), 50));
    }

    [Fact]
    public void DayWindow_TripsBeforeMinute_WhenSmaller()
    {
        using var limiter = ReadApiRateLimiter.Create(new ReadApiLimits(true, 10, 2, 2));
        Assert.Equal(2, CountAllowed(limiter, () => Ctx(), 8));
    }

    private static ReadApiLimits Read(Dictionary<string, string?> values) =>
        ReadApiLimits.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public void FromConfiguration_EmptyGivesDefaults() =>
        Assert.Equal(new ReadApiLimits(true, 300, 15_000, 2), Read([]));

    [Fact]
    public void FromConfiguration_ReadsCustomValues() =>
        Assert.Equal(new ReadApiLimits(true, 20, 100, 3), Read(new()
        {
            ["ReadApi:RateLimit:PerMinute"] = "20",
            ["ReadApi:RateLimit:PerDay"] = "100",
            ["ReadApi:RateLimit:SignedInMultiplier"] = "3",
        }));

    [Fact]
    public void FromConfiguration_NonPositiveFallBackToDefaults() =>
        Assert.Equal(new ReadApiLimits(true, 300, 15_000, 2), Read(new()
        {
            ["ReadApi:RateLimit:PerMinute"] = "0",
            ["ReadApi:RateLimit:PerDay"] = "-5",
            ["ReadApi:RateLimit:SignedInMultiplier"] = "-1",
        }));

    [Fact]
    public void FromConfiguration_EnabledFalseIsRead() =>
        Assert.False(Read(new() { ["ReadApi:RateLimit:Enabled"] = "false" }).Enabled);
}
