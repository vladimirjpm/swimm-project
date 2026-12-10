using Microsoft.Extensions.Caching.Memory;
using Swimm.Application.Dtos;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Страница соревнования <c>AthleticsDisciplines/{logligId}</c> и регламент — по ОДНОМУ запросу на заход
/// (docs/plans/loglig-week-budget-plan.md §14, шаг 1д). Один заход results-auto спрашивал страницу 2–3 раза (сезон для
/// зачёта, ссылка на регламент из превью и из классификатора) и регламент дважды — 4–6 запросов к :2053 вместо 3.
/// Удачный ответ живёт в памяти процесса <see cref="VisitCacheFor"/>: этого хватает на заход при паузе 6 с между
/// запросами, а «свежесть» на минуты для страницы программы не важна. Неудача не запоминается.
/// </summary>
public partial class LogligClient
{
    /// <summary>Сколько живёт ответ: один заход, не дольше.</summary>
    public static readonly TimeSpan VisitCacheFor = TimeSpan.FromMinutes(5);

    private static string ProgrammeKey(int logligId) => $"loglig-programme-page:{logligId}";
    private static string RegulationKey(int logligId) => $"loglig-regulation-doc:{logligId}";

    /// <summary>HTML страницы соревнования; null — не открылась (статус — в <paramref name="onStatus"/>).</summary>
    private async Task<string?> GetProgrammePageAsync(int logligId, CancellationToken ct, Action<int>? onStatus = null)
    {
        if (_cache is not null && _cache.TryGetValue(ProgrammeKey(logligId), out string? cached) && cached is not null)
            return cached;

        var client = _httpClientFactory.CreateClient("loglig");
        var response = await client.GetAsync($"{BaseUrl}/LeagueTable/AthleticsDisciplines/{logligId}", ct);
        if (!response.IsSuccessStatusCode)
        {
            onStatus?.Invoke((int)response.StatusCode);
            return null;
        }

        var page = await response.Content.ReadAsStringAsync(ct);
        _cache?.Set(ProgrammeKey(logligId), page, VisitCacheFor);
        return page;
    }

    private LogligRegulationDoc? CachedRegulation(int logligId) =>
        _cache is not null && _cache.TryGetValue(RegulationKey(logligId), out LogligRegulationDoc? doc) ? doc : null;

    private LogligRegulationDoc Remember(int logligId, LogligRegulationDoc doc)
    {
        _cache?.Set(RegulationKey(logligId), doc, VisitCacheFor);
        return doc;
    }
}
