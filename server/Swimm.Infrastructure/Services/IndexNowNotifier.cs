using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Отправка изменённых адресов в IndexNow после импорта (<see cref="IIndexNowNotifier"/>).
/// Какие адреса — решает <see cref="ISeoRepository.GetCompetitionPagePathsAsync"/>: те же страницы,
/// что в sitemap.xml, поэтому страницы детей и скрытых пловцов сюда не попадают.
/// </summary>
public sealed class IndexNowNotifier(
    IHttpClientFactory httpFactory,
    IConfiguration configuration,
    ISeoRepository seo,
    ILogger<IndexNowNotifier> logger) : IIndexNowNotifier
{
    public const string HttpClientName = "indexnow";

    // Адрес сайта — тот же ключ и то же умолчание, что у canonical и sitemap (SeoPages в Swimm.API).
    private const string BaseUrlKey = "Seo:BaseUrl";
    private const string DefaultBaseUrl = "https://swimhub.co.il";

    public sealed record Payload(string Host, string Key, string KeyLocation, IReadOnlyList<string> UrlList);

    /// <summary>Тело запроса: абсолютные адреса на хосте сайта, не больше предела протокола.</summary>
    public static Payload BuildPayload(string baseUrl, string key, IEnumerable<string> paths)
    {
        var root = baseUrl.TrimEnd('/');
        return new Payload(new Uri(root).Host, key, root + IndexNowRules.KeyPath(key),
            paths.Distinct().Take(IndexNowRules.MaxUrls).Select(p => root + p).ToList());
    }

    public async Task<string?> NotifyCompetitionsAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct = default)
    {
        if (competitionIds.Count == 0) return null;
        if (!bool.TryParse(configuration[IndexNowRules.EnabledKey], out var enabled) || !enabled) return null;
        var key = configuration[IndexNowRules.KeyKey];
        if (!IndexNowRules.IsValidKey(key)) return null;

        try
        {
            var paths = await seo.GetCompetitionPagePathsAsync(competitionIds, ct);
            if (paths.Count == 0) return null;

            var baseUrl = string.IsNullOrWhiteSpace(configuration[BaseUrlKey]) ? DefaultBaseUrl : configuration[BaseUrlKey]!;
            var payload = BuildPayload(baseUrl, key!, paths);
            using var response = await httpFactory.CreateClient(HttpClientName)
                .PostAsJsonAsync(IndexNowRules.Endpoint, payload, ct);

            var count = payload.UrlList.Count;
            if (response.IsSuccessStatusCode)
                return $"IndexNow: поисковикам отправлено адресов — {count}";

            // 403 — не нашёл файл ключа, 422 — адреса не этого сайта, 429 — слишком часто.
            logger.LogWarning("IndexNow не принял {Count} адресов: HTTP {Status}", count, (int)response.StatusCode);
            return $"IndexNow: не принял адреса (HTTP {(int)response.StatusCode}) — поисковик найдёт их по sitemap";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "IndexNow: отправка не удалась");
            return "IndexNow: отправка не удалась — поисковик найдёт адреса по sitemap";
        }
    }
}
