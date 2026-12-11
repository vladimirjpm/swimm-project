using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Правило пробы ожидающих: какие из ждущих национальных рекордов источник уже обновил.
/// «Ждущий» — строка <see cref="CountryRecordBehindOwnWorld"/> (национальный медленнее мирового
/// своего же пловца). «Обновил» — в свежей выдаче страны та же дисциплина стоит с временем
/// БЫСТРЕЕ нашего: Apply такой строки и снимет ожидание. Сравнение в мс, как у самого правила.
/// </summary>
public static class RecordsWaitingProbeRule
{
    /// <summary>Выключатель пробы в Admin/Settings (умолчание — включена).</summary>
    public const string SettingKey = "RecordsWaitingProbeEnabled";

    private const string Open = "open";

    /// <summary>
    /// Ожидающие без Израиля: его прогон по странам не трогает никогда (И-13,
    /// <see cref="RecordCountryRun.SkippedCode"/>) — так же делает кнопка «Прогнать только ожидающие».
    /// </summary>
    public static IReadOnlyList<CountryRecordBehindWorldDto> Waiting(IEnumerable<CountryRecordBehindWorldDto> rows) =>
        rows.Where(r => !string.Equals(r.Country, RecordCountryRun.SkippedCode, StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>Ждущие строки одной страны, которые источник уже отдаёт с временем быстрее нашего.</summary>
    public static IReadOnlyList<RecordsWaitingUpdatedRow> Updated(
        IEnumerable<CountryRecordBehindWorldDto> waitingOfCountry, IEnumerable<ParsedRecordDto> fetched)
    {
        var source = fetched.Where(p => p.Category == Open).ToList();
        var result = new List<RecordsWaitingUpdatedRow>();

        foreach (var w in waitingOfCountry)
        {
            // Источник может дать на дисциплину несколько строк (рекорд повторён) — берём быструю.
            var best = source
                .Where(p => string.Equals(p.RegionCode, w.Country, StringComparison.OrdinalIgnoreCase)
                            && p.Gender == w.Gender && p.PoolType == w.PoolType
                            && p.Style == w.Style && p.Distance == w.Distance)
                .Select(p => (p.Time, Ms: SwimTime.ParseToMs(p.Time)))
                .Where(x => x.Ms is not null)
                .OrderBy(x => x.Ms)
                .FirstOrDefault();

            if (best.Ms is { } ms && IsFaster(ms, w.NationalTime))
                result.Add(new RecordsWaitingUpdatedRow(w.RecordId, best.Time));
        }

        return result;
    }

    /// <summary>
    /// Найденное пробой время всё ещё быстрее нашего национального. После Apply оно с ним
    /// сравнивается — и старая проба перестаёт говорить «можно брать».
    /// </summary>
    public static bool StillFaster(RecordsWaitingUpdatedRow updated, CountryRecordBehindWorldDto waiting) =>
        updated.RecordId == waiting.RecordId
        && SwimTime.ParseToMs(updated.SourceTime) is { } ms
        && IsFaster(ms, waiting.NationalTime);

    private static bool IsFaster(int sourceMs, string nationalTime) =>
        SwimTime.ParseToMs(nationalTime) is { } nationalMs && sourceMs < nationalMs;
}
