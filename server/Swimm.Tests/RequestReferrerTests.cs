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
