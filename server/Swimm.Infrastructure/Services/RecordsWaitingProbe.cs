using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Проба ожидающих стран (<see cref="IRecordsWaitingProbe"/>). В источник идёт только за
/// странами, у которых есть ждущая строка: шесть запросов на страну (пол × бассейн) плюс
/// список стран. Мировые не качает и дифф не строит — сравнение с базой делает правило
/// <see cref="RecordsWaitingProbeRule"/> по уже прочитанным ждущим строкам.
///
/// Когда не идёт: выключена настройкой, ожидающих нет, прогон по странам уже идёт или стоит
/// в очереди (два потока запросов источнику не нужны, а его дифф скажет то же самое).
/// </summary>
public sealed class RecordsWaitingProbe : IRecordsWaitingProbe
{
    /// <summary>Пауза между странами — как у прогона (<see cref="RecordCountryRunner"/>).</summary>
    private static readonly TimeSpan DefaultPause = TimeSpan.FromSeconds(2);

    private readonly ICountryRecordsBehindWorldQuery _behindWorld;
    private readonly IRecordCountriesProvider _countries;
    private readonly IRecordCountryFetcher _fetcher;
    private readonly IRecordCountryRunQueue _runs;
    private readonly ISettingsService _settings;
    private readonly TimeSpan _pause;

    /// <param name="pause">Пауза между странами; в тестах — ноль.</param>
    public RecordsWaitingProbe(
        ICountryRecordsBehindWorldQuery behindWorld,
        IRecordCountriesProvider countries,
        IRecordCountryFetcher fetcher,
        IRecordCountryRunQueue runs,
        ISettingsService settings,
        TimeSpan? pause = null)
    {
        _behindWorld = behindWorld;
        _countries = countries;
        _fetcher = fetcher;
        _runs = runs;
        _settings = settings;
        _pause = pause ?? DefaultPause;
    }

    public async Task<RecordsWaitingProbeOutcome> RunAsync(CancellationToken ct = default)
    {
        if (!_settings.GetValue(RecordsWaitingProbeRule.SettingKey, true))
            return RecordsWaitingProbeOutcome.NotNeeded;

        var waitingCount = 0;
        var countryCount = 0;
        try
        {
            var waiting = RecordsWaitingProbeRule.Waiting(await _behindWorld.ListWaitingAsync(ct));
            if (waiting.Count == 0) return RecordsWaitingProbeOutcome.NotNeeded;

            if (_runs.Snapshot().Any(r => r.State is RecordCountryRunState.Queued or RecordCountryRunState.Running))
                return new RecordsWaitingProbeOutcome(null, "идёт прогон стран");

            var byCountry = waiting
                .GroupBy(w => w.Country.ToUpperInvariant())
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToList();
            waitingCount = waiting.Count;
            countryCount = byCountry.Count;

            var known = (await _countries.GetCountriesAsync(ct))
                .ToDictionary(c => c.Code, StringComparer.OrdinalIgnoreCase);

            var updated = new List<RecordsWaitingUpdatedRow>();
            var failed = new List<string>();
            string? lastError = null;
            var first = true;

            foreach (var group in byCountry)
            {
                ct.ThrowIfCancellationRequested();
                if (!known.TryGetValue(group.Key, out var country))
                {
                    failed.Add(group.Key);
                    lastError = $"{group.Key}: нет в списке стран источника";
                    continue;
                }

                if (!first) await Task.Delay(_pause, ct);
                first = false;

                try
                {
                    var fetched = await _fetcher.FetchAsync(country, ct);
                    updated.AddRange(RecordsWaitingProbeRule.Updated(group, fetched.Records));
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    // Упавшая страна пробу не роняет — как в прогоне. Таймаут запроса — тоже
                    // OperationCanceledException, поэтому смотрим на токен, а не на тип.
                    failed.Add(group.Key);
                    lastError = $"{group.Key}: {ex.Message}";
                }
            }

            // Не скачалась ни одна — это не «источник не обновил», а «не знаем».
            var error = failed.Count == countryCount ? $"не скачалась ни одна страна ({lastError})" : null;
            return new RecordsWaitingProbeOutcome(new RecordsWaitingProbeResult(
                DateTime.UtcNow, waitingCount, countryCount, updated, failed, error));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Список стран не скачался или база не ответила: прогон records-check не роняем.
            return new RecordsWaitingProbeOutcome(new RecordsWaitingProbeResult(
                DateTime.UtcNow, waitingCount, countryCount, [], [], ex.Message));
        }
    }
}
