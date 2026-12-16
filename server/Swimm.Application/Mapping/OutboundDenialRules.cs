using System.Text.RegularExpressions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Кто отказал ответом 429 (решение Влада 16.12.2026: «мы проверяем cf-error-type, cf-error-origin?» — нет, не
/// проверяли). Перед loglig стоит Cloudflare; отказ может дать он (правило лимита, проверка на бота) или сам сервер
/// loglig за ним. Различаем по заголовкам Cloudflare и по заголовку страницы отказа. Это для журнала и разбора —
/// поведение (стоп по Retry-After) от вывода не зависит.
/// </summary>
/// <param name="Source"><see cref="OutboundDenialRules.Cloudflare"/> или <see cref="OutboundDenialRules.Origin"/>
/// (сервер за Cloudflare или без него).</param>
/// <param name="Server">Заголовок <c>server</c>.</param>
/// <param name="CfRay">Заголовок <c>cf-ray</c> — по нему владелец сайта найдёт запрос у себя.</param>
/// <param name="CfMitigated">Заголовок <c>cf-mitigated</c> (Cloudflare ставит, когда сам остановил запрос, например «challenge»).</param>
/// <param name="CfErrorType">Заголовок <c>cf-error-type</c>.</param>
/// <param name="CfErrorOrigin">Заголовок <c>cf-error-origin</c>.</param>
/// <param name="CfCacheStatus">Заголовок <c>cf-cache-status</c>.</param>
/// <param name="Title">Заголовок HTML-страницы отказа (<c>&lt;title&gt;</c>), до <see cref="OutboundDenialRules.TitleMax"/> символов.</param>
public sealed record OutboundDenial(
    string Source, string? Server = null, string? CfRay = null, string? CfMitigated = null,
    string? CfErrorType = null, string? CfErrorOrigin = null, string? CfCacheStatus = null, string? Title = null);

public static class OutboundDenialRules
{
    public const string Cloudflare = "cloudflare";
    public const string Origin = "origin";

    /// <summary>Сколько символов начала тела читать в поисках &lt;title&gt;.</summary>
    public const int BodyHeadChars = 4000;

    public const int TitleMax = 120;

    private static readonly Regex TitleRx = new(@"<title[^>]*>(.*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>Страницы самого Cloudflare: «Error 1015 · You are being rate limited», «Just a moment…», «Attention Required!».</summary>
    private static readonly Regex CloudflareTitleRx = new(@"cloudflare|\b1015\b|rate limited|just a moment|attention required",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>
    /// Разбор ответа: <paramref name="header"/> — значение заголовка по имени (null — нет), <paramref name="bodyHead"/> —
    /// начало тела (может быть null). Cloudflare — если он сам пометил отказ (<c>cf-mitigated</c>, <c>cf-error-type</c>)
    /// или страница — его; иначе — сервер.
    /// </summary>
    public static OutboundDenial Describe(Func<string, string?> header, string? bodyHead)
    {
        var title = TitleOf(bodyHead);
        var mitigated = Clean(header("cf-mitigated"));
        var errorType = Clean(header("cf-error-type"));
        var errorOrigin = Clean(header("cf-error-origin"));
        var byCloudflare = mitigated is not null || errorType is not null
                           || (title is not null && CloudflareTitleRx.IsMatch(title));
        return new OutboundDenial(
            byCloudflare ? Cloudflare : Origin,
            Clean(header("server")), Clean(header("cf-ray")), mitigated, errorType, errorOrigin,
            Clean(header("cf-cache-status")), title);
    }

    /// <summary>
    /// Одной строкой для лога и итога: «отказал Cloudflare (cf-mitigated=challenge, cf-ray=…, «Just a moment…»)» /
    /// «отказал сервер loglig (server=cloudflare, cf-ray=…, «יותר מדי בקשות»)».
    /// </summary>
    public static string Text(OutboundDenial d)
    {
        var parts = new List<string>();
        void Add(string name, string? value) { if (value is not null) parts.Add($"{name}={value}"); }
        Add("cf-mitigated", d.CfMitigated);
        Add("cf-error-type", d.CfErrorType);
        Add("cf-error-origin", d.CfErrorOrigin);
        Add("server", d.Server);
        Add("cf-cache-status", d.CfCacheStatus);
        Add("cf-ray", d.CfRay);
        if (d.Title is not null) parts.Add($"«{d.Title}»");
        var who = d.Source == Cloudflare ? "отказал Cloudflare" : "отказал сервер";
        return parts.Count == 0 ? who : $"{who} ({string.Join(", ", parts)})";
    }

    /// <summary>&lt;title&gt; страницы: пробелы схлопнуты, до <see cref="TitleMax"/> символов; null — нет.</summary>
    public static string? TitleOf(string? bodyHead)
    {
        if (string.IsNullOrEmpty(bodyHead)) return null;
        try
        {
            var m = TitleRx.Match(bodyHead.Length > BodyHeadChars ? bodyHead[..BodyHeadChars] : bodyHead);
            if (!m.Success) return null;
            var t = Regex.Replace(System.Net.WebUtility.HtmlDecode(m.Groups[1].Value), @"\s+", " ").Trim();
            return t.Length == 0 ? null : t.Length > TitleMax ? t[..TitleMax] : t;
        }
        catch (RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static string? Clean(string? value)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v.Length > 200 ? v[..200] : v;
    }
}
