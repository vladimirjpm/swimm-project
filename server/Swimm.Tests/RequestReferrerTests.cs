using Swimm.API.Telemetry;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// С какого внешнего сайта пришёл посетитель (RequestReferrer) — решение Влада 29.11.2026.
/// Главное: в телеметрию уходит ТОЛЬКО имя сайта, без пути и строки запроса (там бывают поисковые слова),
/// и переходы внутри своего сайта метки не получают.
/// </summary>
[Collection(TelemetryCollection.Name)]
public class RequestReferrerTests
{
    private const string Site = "swimhub.co.il";

    [Theory]
    [InlineData("https://www.google.com/", "google.com")]
    [InlineData("https://www.google.co.il/", "google.co.il")]
    [InlineData("https://www.google.com/search?q=%D7%AA%D7%95%D7%9D+%D7%9E%D7%99%D7%A0%D7%99%D7%A1", "google.com")]
    [InlineData("https://l.facebook.com/l.php?u=https%3A%2F%2Fswimhub.co.il%2F&h=AT0secret", "l.facebook.com")]
    [InlineData("https://ISR.ORG.IL/competitions.asp?cYear=2026", "isr.org.il")]
    [InlineData("http://example.org:8080/a/b", "example.org")]
    [InlineData("android-app://com.google.android.googlequicksearchbox/", "com.google.android.googlequicksearchbox")]
    [InlineData("  https://bing.com/  ", "bing.com")]
    public void External_site_gives_host_only(string referer, string expected) =>
        Assert.Equal(expected, RequestReferrer.ExternalHost(referer, Site));

    [Theory]
    [InlineData("https://swimhub.co.il/clubs/490")]
    [InlineData("https://www.swimhub.co.il/")]
    [InlineData("https://SwimHub.co.il/swimmers/1")]
    public void Same_site_gives_nothing(string referer) =>
        Assert.Null(RequestReferrer.ExternalHost(referer, Site));

    [Fact]
    public void Same_site_matches_www_request_host_too() =>
        Assert.Null(RequestReferrer.ExternalHost("https://swimhub.co.il/", "www.swimhub.co.il"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("/relative/path")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/secret.txt")]
    [InlineData("ftp://files.example.org/")]
    [InlineData("data:text/html,hi")]
    public void Junk_gives_nothing(string? referer) =>
        Assert.Null(RequestReferrer.ExternalHost(referer, Site));

    [Fact]
    public void Unknown_request_host_still_tags_external() =>
        Assert.Equal("google.com", RequestReferrer.ExternalHost("https://google.com/", null));

    // ── Живой конвейер: метка на спане запроса ──────────────────────────────

    [Fact]
    public async Task Pipeline_tags_external_referrer_without_path()
    {
        await using var pipeline = await TelemetryTestPipeline.StartAsync();
        await pipeline.GetAsync("/clubs/490", new Dictionary<string, string>
        {
            ["Referer"] = "https://www.google.com/search?q=secret+words",
        });

        var span = Assert.Single(pipeline.Spans);
        Assert.Equal("google.com", span.Tag(RequestReferrer.Tag));
        Assert.DoesNotContain("secret", span.AllText);
    }

    [Fact]
    public async Task Pipeline_no_tag_for_own_site_or_missing_header()
    {
        await using var pipeline = await TelemetryTestPipeline.StartAsync();
        // TestServer отвечает как localhost — переход «с себя».
        await pipeline.GetAsync("/api/clubs/490", new Dictionary<string, string> { ["Referer"] = "http://localhost/clubs/490" });
        await pipeline.GetAsync("/competitions/1875");

        Assert.Equal(2, pipeline.Spans.Count);
        Assert.All(pipeline.Spans, s => Assert.Null(s.Tag(RequestReferrer.Tag)));
    }
}

/// <summary>
/// Страница-источник запроса API (<c>swimm.page</c>) и сканеры (<c>swimm.source=scanner</c>) — решение Влада
/// 29.11.2026: у ошибки API видно, с какой страницы её вызвали, а пробы сканеров не считаются посетителями.
/// </summary>
[Collection(TelemetryCollection.Name)]
public class RequestPageAndScannerTests
{
    private const string Site = "swimhub.co.il";

    [Theory]
    [InlineData("https://swimhub.co.il/groups/17", "/groups/17")]
    [InlineData("https://www.swimhub.co.il/clubs/490?tab=points#x", "/clubs/490")]
    [InlineData("https://swimhub.co.il/", "/")]
    [InlineData("https://swimhub.co.il", "/")]
    public void Same_site_page_is_path_only(string referer, string expected) =>
        Assert.Equal(expected, RequestReferrer.SameSitePage(referer, Site));

    [Theory]
    [InlineData("https://www.google.com/search?q=x")]
    [InlineData("android-app://com.google.android.gm/")]
    [InlineData("not a url")]
    [InlineData("")]
    [InlineData(null)]
    public void Foreign_or_junk_referer_gives_no_page(string? referer) =>
        Assert.Null(RequestReferrer.SameSitePage(referer, Site));

    [Fact]
    public void Overlong_page_path_is_dropped() =>
        Assert.Null(RequestReferrer.SameSitePage("https://swimhub.co.il/" + new string('a', 300), Site));

    [Theory]
    [InlineData(404, "/.git/config", true)]
    [InlineData(404, "/static../etc/passwd", true)]
    [InlineData(404, "/api/graphql", true)]
    [InlineData(200, "/api/display-settings", false)]   // настоящий маршрут отвечает не 404
    [InlineData(200, "/Admin/AppInsights", false)]      // ProdAdmin: админка открыта
    [InlineData(404, "/swimmers/999999", false)]
    [InlineData(404, "/.well-known/traffic-advice", false)]
    [InlineData(404, null, false)]
    public void Scanner_is_404_on_probe_path(int status, string? path, bool expected) =>
        Assert.Equal(expected, RequestSource.IsScannerProbe(status, path));

    [Fact]
    public async Task Pipeline_tags_api_request_with_its_page()
    {
        await using var pipeline = await TelemetryTestPipeline.StartAsync();
        await pipeline.GetAsync("/api/hub-groups/17/lane-plans/2026-11-28-1000", new Dictionary<string, string>
        {
            ["Referer"] = "http://localhost/groups/17?tab=lanes",
        });
        await pipeline.GetAsync("/groups/17", new Dictionary<string, string> { ["Referer"] = "http://localhost/" });

        var api = Assert.Single(pipeline.Spans, s => (s.Tag("url.path") ?? "").StartsWith("/api"));
        Assert.Equal("/groups/17", api.Tag(RequestReferrer.PageTag));
        Assert.DoesNotContain("tab=lanes", api.AllText);
        // Страница (не API) метку страницы не получает: её путь и так в имени запроса.
        Assert.Null(Assert.Single(pipeline.Spans, s => s.Tag("url.path") == "/groups/17").Tag(RequestReferrer.PageTag));
    }

    [Fact]
    public async Task Pipeline_marks_scanner_404_after_error_page_reexecute()
    {
        await using var pipeline = await TelemetryTestPipeline.StartAsync();
        var notFound = new Dictionary<string, string> { [TelemetryTestPipeline.StatusHeader] = "404" };
        await pipeline.GetAsync("/.git/config", notFound);
        await pipeline.GetAsync("/old-page", notFound);
        await pipeline.GetAsync("/api/config");   // похожий адрес, но ответ 200 — не сканер

        Assert.Equal(3, pipeline.Spans.Count);
        Assert.Equal("scanner", Assert.Single(pipeline.Spans, s => s.Tag("url.path") == "/.git/config").Tag(RequestSource.Tag));
        Assert.Equal("visitor", Assert.Single(pipeline.Spans, s => s.Tag("url.path") == "/old-page").Tag(RequestSource.Tag));
        Assert.Equal("visitor", Assert.Single(pipeline.Spans, s => s.Tag("url.path") == "/api/config").Tag(RequestSource.Tag));
    }
}
