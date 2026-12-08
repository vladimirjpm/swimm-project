using System.Net;
using Swimm.Application.Mapping;
using Xunit;
using static Swimm.Application.Mapping.ReadApiRules;

namespace Swimm.Tests;

/// <summary>Чистые правила ступеней З3а: «счётчик → ступень», роботы по User-Agent и DNS-имени, ручные списки и CIDR.</summary>
public class ReadApiDegradeRulesTests
{
    private static Stage At(int requests, bool signedIn = false) =>
        DegradeStage(requests, signedIn, Stage1PerHour, Stage2PerHour, Stage3PerHour, SignedInMultiplier);

    // З3в: разнообразие за час → ступень 2 (умолчания 200 пловцов / 100 соревнований, вошедшему ×2).
    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(199, 99, false, false)]
    [InlineData(0, 100, false, true)]   // выкачка 07.12: сотое разное соревнование
    [InlineData(200, 0, false, true)]
    [InlineData(0, 199, true, false)]   // вошедшему порог вдвое выше
    [InlineData(0, 200, true, true)]
    [InlineData(400, 0, true, true)]
    public void Diversity_stage2_by_distinct_swimmers_or_competitions(int swimmers, int competitions, bool signedIn, bool expected) =>
        Assert.Equal(expected, DiversityStage2(swimmers, competitions, signedIn,
            SuspectSwimmersPerHour, SuspectCompetitionsPerHour, SignedInMultiplier));

    [Theory]
    [InlineData(0, Stage.Normal)]
    [InlineData(1000, Stage.Normal)]
    [InlineData(1001, Stage.Slow)]
    [InlineData(2000, Stage.Slow)]
    [InlineData(2001, Stage.NoDerived)]
    [InlineData(5000, Stage.NoDerived)]
    [InlineData(5001, Stage.Blocked)]
    public void Anonymous_thresholds_are_strict(int requests, Stage expected) => Assert.Equal(expected, At(requests));

    [Theory]
    [InlineData(2000, Stage.Normal)]
    [InlineData(2001, Stage.Slow)]
    [InlineData(4001, Stage.NoDerived)]
    [InlineData(10_000, Stage.NoDerived)]
    [InlineData(10_001, Stage.Blocked)]
    public void Signed_in_thresholds_are_multiplied(int requests, Stage expected) => Assert.Equal(expected, At(requests, signedIn: true));

    [Fact]
    public void Defaults_match_the_plan()
    {
        Assert.Equal((1000, 2000, 5000), (Stage1PerHour, Stage2PerHour, Stage3PerHour));
        Assert.Equal((1000, 3000), (DelayMinMs, DelayMaxMs));
        Assert.Equal("ReadApi:Degrade", DegradeConfigSection);
    }

    [Theory]
    [InlineData("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", SearchEngine.Google)]
    [InlineData("Mozilla/5.0 (Linux; Android 6.0.1) Chrome/120 Mobile Safari/537.36 (compatible; Googlebot/2.1)", SearchEngine.Google)]
    [InlineData("Mozilla/5.0 (compatible; Google-InspectionTool/1.0)", SearchEngine.Google)]
    [InlineData("Mozilla/5.0 (compatible; bingbot/2.0; +http://www.bing.com/bingbot.htm)", SearchEngine.Bing)]
    [InlineData("Mozilla/5.0 (Windows NT 10.0) Chrome/120 Safari/537.36", SearchEngine.None)]
    [InlineData("python-requests/2.31", SearchEngine.None)]
    [InlineData("", SearchEngine.None)]
    [InlineData(null, SearchEngine.None)]
    public void Claimed_search_engine_by_user_agent(string? ua, SearchEngine expected) =>
        Assert.Equal(expected, ClaimedSearchEngine(ua));

    [Theory]
    [InlineData(SearchEngine.Google, "crawl-66-249-66-1.googlebot.com", true)]
    [InlineData(SearchEngine.Google, "crawl-66-249-66-1.googlebot.com.", true)]
    [InlineData(SearchEngine.Google, "rate-limited-proxy-1.google.com", true)]
    [InlineData(SearchEngine.Google, "googlebot.com", false)]
    [InlineData(SearchEngine.Google, "evilgooglebot.com", false)]
    [InlineData(SearchEngine.Google, "crawl.googlebot.com.evil.net", false)]
    [InlineData(SearchEngine.Google, "1.2.3.4.bc.googleusercontent.com", false)]
    [InlineData(SearchEngine.Google, "msnbot-1.search.msn.com", false)]
    [InlineData(SearchEngine.Bing, "msnbot-157-55-39-1.search.msn.com", true)]
    [InlineData(SearchEngine.Bing, "crawl.googlebot.com", false)]
    [InlineData(SearchEngine.None, "crawl.googlebot.com", false)]
    [InlineData(SearchEngine.Google, null, false)]
    public void Search_engine_host_suffix(SearchEngine engine, string? host, bool expected) =>
        Assert.Equal(expected, IsSearchEngineHost(engine, host));

    [Theory]
    [InlineData("203.0.113.0/24", "203.0.113.200", true)]
    [InlineData("203.0.113.0/24", "203.0.114.1", false)]
    [InlineData("203.0.113.7/24", "203.0.113.1", true)] // биты за маской обнуляются
    [InlineData("203.0.113.7", "203.0.113.7", true)]
    [InlineData("203.0.113.7", "203.0.113.8", false)]
    [InlineData("10.0.0.0/8", "10.255.1.2", true)]
    [InlineData("10.0.0.0/9", "10.128.0.1", false)]
    [InlineData("0.0.0.0/0", "8.8.8.8", true)]
    [InlineData("203.0.113.0/24", "::ffff:203.0.113.9", true)] // IPv4 через IPv6
    [InlineData("2001:db8::/32", "2001:db8:1234::1", true)]
    [InlineData("2001:db8::/32", "2001:db9::1", false)]
    [InlineData("2001:db8:abcd:12::/63", "2001:db8:abcd:13::5", true)]
    [InlineData("2001:db8:abcd:12::/64", "2001:db8:abcd:13::5", false)]
    [InlineData("2001:db8::/32", "203.0.113.1", false)]
    public void Cidr_contains(string cidr, string ip, bool expected)
    {
        Assert.True(IpRange.TryParse(cidr, out var range));
        Assert.Equal(expected, range.Contains(IPAddress.Parse(ip)));
    }

    [Theory]
    [InlineData("203.0.113.0/33")]
    [InlineData("2001:db8::/129")]
    [InlineData("203.0.113.0/-1")]
    [InlineData("203.0.113.0/")]
    [InlineData("hello")]
    [InlineData("12")]
    [InlineData("")]
    public void Cidr_rejects_garbage(string text) => Assert.False(IpRange.TryParse(text, out _));

    [Fact]
    public void Cidr_is_canonical() =>
        Assert.Equal("203.0.113.0/24", IpRange.TryParse("203.0.113.77/24", out var r) ? r.ToString() : "");

    [Fact]
    public void Access_list_parses_ips_networks_users_and_reports_typos()
    {
        var list = ReadApiAccessList.Parse(["203.0.113.5, 198.51.100.0/24; u:42", "2001:db8::/32", null, "  ", "u:", "bad-entry"]);

        Assert.True(list.HasAddress(IPAddress.Parse("203.0.113.5")));
        Assert.True(list.HasAddress(IPAddress.Parse("198.51.100.77")));
        Assert.True(list.HasAddress(IPAddress.Parse("2001:db8::1")));
        Assert.False(list.HasAddress(IPAddress.Parse("203.0.113.6")));
        Assert.False(list.HasAddress(null));
        Assert.True(list.HasUser("u:42"));
        Assert.False(list.HasUser("u:43"));
        Assert.False(list.HasUser("ip:203.0.113.5"));
        Assert.Equal(["u:", "bad-entry"], list.Invalid);
    }

    [Fact]
    public void Empty_access_list()
    {
        Assert.True(ReadApiAccessList.Parse(null).IsEmpty);
        Assert.True(ReadApiAccessList.Parse(["", null]).IsEmpty);
        Assert.False(ReadApiAccessList.Empty.HasAddress(IPAddress.Loopback));
    }
}
