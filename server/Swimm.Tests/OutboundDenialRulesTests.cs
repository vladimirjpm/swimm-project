using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Кто отказал ответом 429 — Cloudflare или сервер за ним (<see cref="OutboundDenialRules"/>, 16.12.2026).</summary>
public class OutboundDenialRulesTests
{
    private static Func<string, string?> H(params (string Name, string Value)[] headers) =>
        name => headers.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    [Fact]
    public void Cf_mitigated_это_Cloudflare()
    {
        var d = OutboundDenialRules.Describe(H(("cf-mitigated", "challenge"), ("cf-ray", "r1")), null);
        Assert.Equal((OutboundDenialRules.Cloudflare, "challenge", "r1"), (d.Source, d.CfMitigated, d.CfRay));
    }

    [Fact]
    public void Cf_error_type_это_Cloudflare()
    {
        var d = OutboundDenialRules.Describe(H(("cf-error-type", "rate_limit"), ("cf-error-origin", "edge")), null);
        Assert.Equal((OutboundDenialRules.Cloudflare, "rate_limit", "edge"), (d.Source, d.CfErrorType, d.CfErrorOrigin));
    }

    [Theory]
    [InlineData("Error 1015 · You are being rate limited")]
    [InlineData("Just a moment...")]
    [InlineData("Attention Required! | Cloudflare")]
    public void Страница_Cloudflare_по_заголовку(string title)
    {
        var d = OutboundDenialRules.Describe(H(("server", "cloudflare")), $"<html><title>{title}</title></html>");
        Assert.Equal(OutboundDenialRules.Cloudflare, d.Source);
    }

    [Fact]
    public void Server_cloudflare_и_своя_страница_это_сервер()
    {
        var d = OutboundDenialRules.Describe(H(("server", "cloudflare"), ("cf-cache-status", "DYNAMIC")),
            "<html><head><title>\n  יותר מדי   בקשות </title></head></html>");
        Assert.Equal((OutboundDenialRules.Origin, "יותר מדי בקשות", "cloudflare"), (d.Source, d.Title, d.Server));
        Assert.Equal("отказал сервер (server=cloudflare, cf-cache-status=DYNAMIC, «יותר מדי בקשות»)", OutboundDenialRules.Text(d));
    }

    [Fact]
    public void Без_заголовков_и_тела_сервер_одним_словом()
    {
        var d = OutboundDenialRules.Describe(H(), null);
        Assert.Equal("отказал сервер", OutboundDenialRules.Text(d));
    }

    [Fact]
    public void Длинный_заголовок_страницы_обрезан()
    {
        var title = OutboundDenialRules.TitleOf($"<title>{new string('x', 500)}</title>");
        Assert.Equal(OutboundDenialRules.TitleMax, title!.Length);
    }
}
