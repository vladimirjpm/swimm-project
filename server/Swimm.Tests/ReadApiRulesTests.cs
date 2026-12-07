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
}
