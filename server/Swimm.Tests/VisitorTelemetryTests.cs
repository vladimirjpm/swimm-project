using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Swimm.API.Telemetry;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Откуда посетитель и живой ли он (VisitorTelemetry, решение Влада 07.12.2026): настоящий адрес — в
/// <c>client.address</c> (по нему Azure ставит страну и город, сам адрес маскирует), «живой» — первый за
/// день запрос API со страницы сайта от не-робота, «вошёл» — первый за день запрос пользователя с входом.
/// </summary>
[Collection(TelemetryCollection.Name)]
public class VisitorTelemetryTests
{
    private const string Browser = "Mozilla/5.0 (iPhone) Safari/604.1";

    // 12:00 UTC — середина израильского дня, сутки не сменятся посреди теста.
    /// <summary>Часы теста: стоят, пока их не подвинуть.</summary>
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private static TestClock Clock() => new(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));

    private static (Activity Activity, DefaultHttpContext Http) Request(
        string ip = "203.0.113.7", string source = RequestSource.Visitor, string? page = "/records",
        string ua = Browser, string? userId = null)
    {
        var activity = new Activity("test");
        activity.SetTag(RequestSource.Tag, source);
        if (page is not null) activity.SetTag(RequestReferrer.PageTag, page);

        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        http.Request.Headers.UserAgent = ua;
        if (userId is not null)
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "test"));
        return (activity, http);
    }

    private static string? Human(DailyVisitors visitors, (Activity Activity, DefaultHttpContext Http) r)
    {
        VisitorTelemetry.Enrich(r.Activity, r.Http, visitors);
        return r.Activity.GetTagItem(VisitorTelemetry.HumanTag) as string;
    }

    [Fact]
    public void Real_address_replaces_the_proxy_one()
    {
        var (activity, http) = Request(ip: "::ffff:198.51.100.4");
        activity.SetTag(VisitorTelemetry.ClientAddressTag, "10.0.0.9");   // фронтенд App Service

        VisitorTelemetry.Enrich(activity, http, new DailyVisitors(Clock()));

        Assert.Equal("198.51.100.4", activity.GetTagItem(VisitorTelemetry.ClientAddressTag));
    }

    [Fact]
    public void First_script_request_of_the_day_is_a_human_the_rest_are_not()
    {
        var visitors = new DailyVisitors(Clock());

        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request()));
        Assert.Null(Human(visitors, Request()));
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request(ip: "203.0.113.8")));            // другой адрес
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request(ua: "Mozilla/5.0 (Android)")));  // другой браузер
    }

    [Theory]
    [InlineData(RequestSource.Bot)]
    [InlineData(RequestSource.Scanner)]
    [InlineData(RequestSource.Uptime)]
    [InlineData(RequestSource.Warmup)]
    public void Robots_and_our_own_requests_are_not_humans(string source) =>
        Assert.Null(Human(new DailyVisitors(Clock()), Request(source: source)));

    [Fact]
    public void Request_without_our_page_is_not_a_human()
    {
        // Нет swimm.page — запрос не со страницы сайта: сама страница, прямой вызов API, чужой сайт.
        Assert.Null(Human(new DailyVisitors(Clock()), Request(page: null)));
    }

    [Fact]
    public void New_day_counts_the_same_visitor_again()
    {
        var clock = Clock();
        var visitors = new DailyVisitors(clock);
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request()));

        clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(Human(visitors, Request()));

        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request()));
    }

    [Fact]
    public void Day_is_israeli_not_utc()
    {
        // 21:30 UTC 07.12 — уже 23:30 по Израилю (зима, +2), 22:30 UTC — 00:30 следующего дня.
        var clock = new TestClock(new DateTimeOffset(2026, 12, 7, 21, 30, 0, TimeSpan.Zero));
        var visitors = new DailyVisitors(clock);
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request()));

        clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request()));
    }

    [Fact]
    public void Signed_in_user_counted_once_a_day_by_id_not_by_device()
    {
        var visitors = new DailyVisitors(Clock());

        var first = Request(userId: "42");
        VisitorTelemetry.Enrich(first.Activity, first.Http, visitors);
        var phone = Request(userId: "42", ip: "198.51.100.1", ua: "Mozilla/5.0 (Android)");
        VisitorTelemetry.Enrich(phone.Activity, phone.Http, visitors);
        var anonymous = Request();
        VisitorTelemetry.Enrich(anonymous.Activity, anonymous.Http, visitors);

        Assert.Equal(VisitorTelemetry.New, first.Activity.GetTagItem(VisitorTelemetry.SignedInTag));
        Assert.Null(phone.Activity.GetTagItem(VisitorTelemetry.SignedInTag));
        Assert.Null(anonymous.Activity.GetTagItem(VisitorTelemetry.SignedInTag));
    }

    [Fact]
    public void Nothing_identifying_leaves_in_the_tags()
    {
        var (activity, http) = Request(userId: "42");
        VisitorTelemetry.Enrich(activity, http, new DailyVisitors(Clock()));

        // Наружу — только адрес (его маскирует Azure) и метки «new»; ни id, ни браузера, ни хеша.
        var ours = activity.TagObjects.Where(t => t.Key.StartsWith("swimm.") && t.Key != RequestSource.Tag
            && t.Key != RequestReferrer.PageTag).ToList();
        Assert.All(ours, t => Assert.Equal(VisitorTelemetry.New, t.Value));
        Assert.Equal(2, ours.Count);
    }

    // ── Живой конвейер: адрес из X-Forwarded-For доходит до экспорта ─────────────────────

    [Fact]
    public async Task Pipeline_exports_forwarded_address_and_human_mark()
    {
        await using var pipeline = await TelemetryTestPipeline.StartAsync(forwardedHeaders: true);
        var headers = new Dictionary<string, string>
        {
            ["X-Forwarded-For"] = "192.0.2.77",
            ["User-Agent"] = Browser + " visitor-pipeline-test",
            ["Referer"] = "http://localhost/records",
        };

        await pipeline.GetAsync("/api/records", headers);
        await pipeline.GetAsync("/api/records", headers);

        var spans = pipeline.Spans.Where(s => s.Tag(VisitorTelemetry.ClientAddressTag) == "192.0.2.77").ToList();
        Assert.Equal(2, spans.Count);
        Assert.Equal(VisitorTelemetry.New, spans[0].Tag(VisitorTelemetry.HumanTag));
        Assert.Null(spans[1].Tag(VisitorTelemetry.HumanTag));
    }
}
