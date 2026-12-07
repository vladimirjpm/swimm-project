using Swimm.Application.Mapping;
using Xunit;
using static Swimm.Application.Mapping.ReadApiRules;

namespace Swimm.Tests;

/// <summary>Что считает лимит чтения (З1) и хватает ли бюджета обычной странице.</summary>
public class ReadApiRulesTests
{
    [Theory]
    [InlineData("GET", "/api/results", ReadKind.Api)]
    [InlineData("HEAD", "/api/swimmers/5/swims", ReadKind.Api)]
    [InlineData("GET", "/API/Results", ReadKind.Api)]
    [InlineData("POST", "/api/results", ReadKind.None)]
    [InlineData("PUT", "/swimmers/123", ReadKind.None)]
    [InlineData("GET", "/api/admin/jobs/monitor", ReadKind.None)]
    [InlineData("GET", "/api/dev/persona", ReadKind.None)]
    [InlineData("GET", "/api/antiforgery/token", ReadKind.None)]
    [InlineData("GET", "/api/db-status", ReadKind.None)]
    [InlineData("GET", "/", ReadKind.Page)]
    [InlineData("GET", "/swimmers/123", ReadKind.Page)]
    [InlineData("GET", "/competitions/57", ReadKind.Page)]
    [InlineData("GET", "/Admin/Jobs", ReadKind.None)]
    [InlineData("GET", "/auth/me", ReadKind.None)]
    [InlineData("GET", "/signin-google", ReadKind.None)]
    [InlineData("GET", "/healthz", ReadKind.None)]
    [InlineData("GET", "/readyz", ReadKind.None)]
    [InlineData("GET", "/version", ReadKind.None)]
    [InlineData("GET", "/error", ReadKind.None)]
    [InlineData("GET", "/.well-known/security.txt", ReadKind.None)]
    [InlineData("GET", "/assets/app.js", ReadKind.None)]
    [InlineData("GET", "/sitemap.xml", ReadKind.None)]
    [InlineData("GET", "/results_main.html", ReadKind.None)]
    [InlineData("GET", null, ReadKind.None)]
    [InlineData("GET", "", ReadKind.None)]
    public void Classify_ByMethodAndPath(string method, string? path, ReadKind expected) =>
        Assert.Equal(expected, Classify(method, path));

    [Fact]
    public void Budget_FitsHeaviestPageWithReserve()
    {
        Assert.True(PerMinute >= 4 * HeaviestPagePerMinute);
        Assert.True(PerDay > PerMinute);
    }

    [Theory]
    [InlineData("/api/swimmers/123/swims", "/api/swimmers/N/swims")]
    [InlineData("/competitions/57", "/competitions/N")]
    [InlineData("/api/results", "/api/results")]
    [InlineData("/h2h", "/h2h")]
    [InlineData("/a1/22/b3", "/a1/N/b3")]
    [InlineData("/", "/")]
    public void PathTemplate_ReplacesDigitSegments(string path, string expected) =>
        Assert.Equal(expected, PathTemplate(path));

    private static (List<int> Swimmers, List<int> Competitions) Ids(string path, string? query = null)
    {
        List<int> swimmers = [], competitions = [];
        CollectIds(path, query, swimmers, competitions);
        return (swimmers, competitions);
    }

    [Theory]
    [InlineData("/api/swimmers/5/swims")]
    [InlineData("/swimmers/5")]
    public void CollectIds_Swimmer(string path)
    {
        var (swimmers, competitions) = Ids(path);
        Assert.Equal([5], swimmers);
        Assert.Empty(competitions);
    }

    [Theory]
    [InlineData("/competitions/57", null, 57)]
    [InlineData("/api/start-list/1875", null, 1875)]
    [InlineData("/competitions/upcoming/12", null, 12)]
    [InlineData("/api/results", "?competitionId=7&page=2", 7)]
    [InlineData("/api/results", "eventId=9", 9)]
    [InlineData("/api/results", "?orgCompId=3", 3)]
    public void CollectIds_Competition(string path, string? query, int expected)
    {
        var (swimmers, competitions) = Ids(path, query);
        Assert.Empty(swimmers);
        Assert.Equal([expected], competitions);
    }

    [Theory]
    [InlineData("/api/results", "?competitionId=abc")]
    [InlineData("/api/results", "?page=2")]
    [InlineData("/competitions/upcoming", null)]
    [InlineData("/swimmers/abc", null)]
    public void CollectIds_IgnoresNonIds(string path, string? query)
    {
        var (swimmers, competitions) = Ids(path, query);
        Assert.Empty(swimmers);
        Assert.Empty(competitions);
    }
}
