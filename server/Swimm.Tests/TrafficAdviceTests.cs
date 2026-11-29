using System.Text.Json;
using Swimm.API.Hosting;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// <c>/.well-known/traffic-advice</c> (решение Влада 29.11.2026): прокси предзагрузки Chrome принимает файл
/// только по этому адресу, с этим типом и в этом виде — массив правил с <c>user_agent: prefetch-proxy</c>.
/// </summary>
public class TrafficAdviceTests
{
    [Fact]
    public void Served_at_well_known_path_with_proxy_content_type()
    {
        Assert.Equal("/.well-known/traffic-advice", TrafficAdvice.Path);
        Assert.Equal("application/trafficadvice+json", TrafficAdvice.ContentType);
    }

    [Fact]
    public void Body_allows_all_prefetch()
    {
        var rule = Assert.Single(JsonDocument.Parse(TrafficAdvice.Body).RootElement.EnumerateArray());
        Assert.Equal("prefetch-proxy", rule.GetProperty("user_agent").GetString());
        Assert.Equal(1.0, rule.GetProperty("fraction").GetDouble());
        Assert.False(rule.TryGetProperty("disallow", out _));
    }
}
