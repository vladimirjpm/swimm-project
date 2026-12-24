using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Swimm.API.Telemetry;
using Swimm.Application.Abstractions;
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
        string ua = Browser, string? userId = null, bool admin = false)
    {
        var activity = new Activity("test");
        activity.SetTag(RequestSource.Tag, source);
        if (page is not null) activity.SetTag(RequestReferrer.PageTag, page);

        var http = new DefaultHttpContext();
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        http.Request.Headers.UserAgent = ua;
        if (userId is not null)
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, admin ? "Admin" : "User")], "test"));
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

    // ── Свои не считаются (решение Влада 24.12.2026) ─────────────────────────────────────

    private const string Computer = "Mozilla/5.0 (Windows NT 10.0) Chrome/156.0";
    private const string OtherComputer = "Mozilla/5.0 (X11; Linux) Chrome/140.0";

    private static object? Undo(DailyVisitors visitors, (Activity Activity, DefaultHttpContext Http) r)
    {
        VisitorTelemetry.Enrich(r.Activity, r.Http, visitors);
        Assert.Null(r.Activity.GetTagItem(VisitorTelemetry.HumanTag));
        Assert.Null(r.Activity.GetTagItem(VisitorTelemetry.SignedInTag));
        return r.Activity.GetTagItem(VisitorTelemetry.HumanUndoTag);
    }

    [Fact]
    public void Admin_and_computers_at_his_address_are_not_humans()
    {
        var visitors = new DailyVisitors(Clock());

        Assert.Null(Undo(visitors, Request(ua: Computer, userId: "1", admin: true)));   // вычитать нечего
        Assert.Null(Human(visitors, Request(ua: Computer)));                             // тот же браузер без входа
        Assert.Null(Human(visitors, Request(ua: OtherComputer)));                        // проверка другим браузером
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request()));                  // чужой телефон в той же сети
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request(ip: "203.0.113.8", ua: Computer)));
    }

    [Fact]
    public void Checks_counted_before_admin_came_are_subtracted_once()
    {
        var visitors = new DailyVisitors(Clock());
        Human(visitors, Request(ua: Computer));
        Human(visitors, Request(ua: OtherComputer));
        Human(visitors, Request());                                      // телефон — остаётся посчитанным
        Human(visitors, Request(ip: "203.0.113.8", ua: Computer));       // чужой адрес — тоже

        Assert.Equal(2, Undo(visitors, Request(ua: Computer, userId: "1", admin: true)));
        Assert.Null(Undo(visitors, Request(ua: Computer, userId: "1", admin: true)));
    }

    [Fact]
    public void Admin_phone_hides_only_itself()
    {
        var visitors = new DailyVisitors(Clock());
        Human(visitors, Request());
        Human(visitors, Request(ua: Computer));

        Assert.Equal(1, Undo(visitors, Request(userId: "1", admin: true)));
        Assert.Null(Undo(visitors, Request(userId: "1", admin: true)));
        Assert.Null(Human(visitors, Request()));                         // его телефон без входа
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request(ua: "Mozilla/5.0 (Android)")));
        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request(ua: OtherComputer)));
    }

    [Fact]
    public void Own_address_is_forgotten_the_next_day()
    {
        var clock = Clock();
        var visitors = new DailyVisitors(clock);
        Undo(visitors, Request(ua: Computer, userId: "1", admin: true));

        clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal(VisitorTelemetry.New, Human(visitors, Request(ua: Computer)));
    }

    // ── Люди по соревнованиям (решение Влада 24.12.2026) ─────────────────────────────────

    private static async Task<CompetitionVisits> Competitions(TimeProvider? clock = null)
    {
        var visits = new CompetitionVisits(clock ?? Clock());
        visits.Use(() => Task.FromResult(new CompetitionVisitKeys(
            new HashSet<int> { 87 },
            new Dictionary<int, string> { [1979] = "e87", [2023] = "e87", [5] = "c5" },
            new Dictionary<int, string> { [16923] = "e87" })));
        // Первое обращение только запускает чтение справочника; ждём, пока он появится.
        for (var i = 0; i < 200 && Key(visits, "/api/results?eventId=87") is null; i++) await Task.Delay(10);
        return visits;
    }

    private static HttpRequest Address(HttpRequest request, string url)
    {
        var parts = url.Split('?');
        request.Path = parts[0];
        if (parts.Length > 1) request.QueryString = new QueryString("?" + parts[1]);
        return request;
    }

    private static string? Key(CompetitionVisits visits, string url, string page = "/results") =>
        visits.Key(Address(new DefaultHttpContext().Request, url), page);

    private static (string? Visit, string? Undo) Visit(
        DailyVisitors visitors, CompetitionVisits competitions, string url, string ip = "203.0.113.7",
        string ua = Browser, bool admin = false, int status = 200)
    {
        var (activity, http) = Request(ip, page: "/results", ua: ua, userId: admin ? "1" : null, admin: admin);
        Address(http.Request, url);
        http.Response.StatusCode = status;
        VisitorTelemetry.Enrich(activity, http, visitors, competitions);
        return (activity.GetTagItem(VisitorTelemetry.VisitTag) as string,
            activity.GetTagItem(VisitorTelemetry.VisitUndoTag) as string);
    }

    [Theory]
    [InlineData("/api/results?eventId=87&page=1", "/results", "e87")]
    [InlineData("/api/results?competitionId=1979", "/competitions/1979", "e87")]
    [InlineData("/api/start-list/16923", "/competitions/upcoming/16923", "e87")]
    [InlineData("/api/start-list/16923/clubs/438", "/results", "e87")]
    [InlineData("/api/competition-overview?competitionId=5", "/results", "c5")]
    [InlineData("/api/start-list/17000", "/competitions/upcoming/17000", "s17000")]   // протокола ещё нет
    [InlineData("/api/results?eventId=999", "/results", null)]                        // такого события нет
    [InlineData("/api/results?competitionId=last", "/results", null)]
    [InlineData("/api/start-list/upcoming", "/competitions/upcoming/16923", null)]
    [InlineData("/api/records", "/results", null)]
    [InlineData("/api/results?eventId=87", "/swimmers/7", null)]                      // карточка пловца — не соревнование
    [InlineData("/api/results?eventId=87", "/competitions", null)]
    public async Task All_ids_of_a_competition_give_one_key(string url, string page, string? key) =>
        Assert.Equal(key, Key(await Competitions(), url, page));

    [Fact]
    public async Task Visitor_is_counted_once_per_competition_a_day()
    {
        var competitions = await Competitions();
        var visitors = new DailyVisitors(Clock());

        Assert.Equal("e87", Visit(visitors, competitions, "/api/results?eventId=87").Visit);
        Assert.Null(Visit(visitors, competitions, "/api/start-list/16923").Visit);              // то же соревнование
        Assert.Equal("c5", Visit(visitors, competitions, "/api/results?competitionId=5").Visit);
        Assert.Equal("e87", Visit(visitors, competitions, "/api/results?eventId=87", ip: "203.0.113.8").Visit);
        Assert.Null(Visit(visitors, competitions, "/api/start-list/17000", status: 404).Visit);
    }

    [Fact]
    public async Task Own_visits_are_subtracted_by_competition()
    {
        var competitions = await Competitions();
        var visitors = new DailyVisitors(Clock());
        Visit(visitors, competitions, "/api/results?eventId=87", ua: Computer);
        Visit(visitors, competitions, "/api/results?eventId=87", ua: OtherComputer);
        Visit(visitors, competitions, "/api/results?competitionId=5", ua: Computer);
        Visit(visitors, competitions, "/api/results?eventId=87");                                 // чужой телефон

        Assert.Equal((null, "e87:2,c5:1"), Visit(visitors, competitions, "/api/results?eventId=87", ua: Computer, admin: true));
        Assert.Equal((null, null), Visit(visitors, competitions, "/api/results?eventId=87", ua: Computer, admin: true));
        Assert.Null(Visit(visitors, competitions, "/api/results?eventId=87", ua: OtherComputer).Visit);
    }

    [Fact]
    public async Task Failed_catalog_read_leaves_requests_unmarked()
    {
        var visits = new CompetitionVisits(Clock());
        visits.Use(() => Task.FromException<CompetitionVisitKeys>(new InvalidOperationException("db")));

        Assert.Null(Key(visits, "/api/results?eventId=87"));
        await Task.Delay(50);
        Assert.Null(Key(visits, "/api/results?eventId=87"));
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
