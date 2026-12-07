using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// «Национальный рекорд медленнее мирового, который поставил пловец этой же страны» — по самим
/// данным, а не по датам прогонов (решение Влада 07.12.2026, дополняет
/// <see cref="CountryRunBehindWorld"/>).
///
/// Так быть не может: мировой рекорд пловца страны — и её национальный. Бывает, когда
/// World Aquatics обновил мировые, а свои списки национальных — ещё нет (07.12.2026 после
/// чемпионата мира на короткой воде: 23 строки, США 50 в/с ж 25 м — NR 22.75 при WR 22.57
/// Kate Douglass). Датовое напоминание после прогона по странам гаснет, а расхождение
/// остаётся — его и ловит это правило.
///
/// Пара — одна дисциплина (возраст, пол, бассейн, стиль, дистанция) мирового и странового
/// open-рекорда, страна держателя мирового = страна национального. Время сравнивается в мс
/// (<see cref="SwimTime.ParseToMs"/>), не строкой: «07:54.00» и «22.75» строкой не сравнить.
/// Нераспознанное время пару пропускает — сравнивать нечего.
/// </summary>
public static class CountryRecordBehindOwnWorld
{
    /// <summary>Одна строка справочника рекордов — ровно то, что нужно правилу.</summary>
    public sealed record Row(
        int Id, string RegionCode, string AgeKey, string Gender, string PoolType, string Style,
        string Distance, string Time, string? HolderName, string? HolderCountry, string? RecordDate);

    public static IReadOnlyList<CountryRecordBehindWorldDto> Find(
        IEnumerable<Row> countryRows, IEnumerable<Row> worldRows)
    {
        var world = worldRows
            .Where(w => !string.IsNullOrEmpty(w.HolderCountry))
            .GroupBy(w => Key(w.HolderCountry!, w))
            .ToDictionary(g => g.Key, g => g.First());

        var result = new List<CountryRecordBehindWorldDto>();
        foreach (var nr in countryRows)
        {
            if (!world.TryGetValue(Key(nr.RegionCode, nr), out var wr)) continue;
            if (SwimTime.ParseToMs(nr.Time) is not { } nrMs || SwimTime.ParseToMs(wr.Time) is not { } wrMs) continue;
            if (!IsBehind(nr.RegionCode, nrMs, wr.HolderCountry, wrMs)) continue;

            result.Add(new CountryRecordBehindWorldDto(
                nr.Id, nr.RegionCode, nr.Gender, nr.PoolType, nr.Style, nr.Distance,
                nr.Time, nr.HolderName, nr.RecordDate,
                wr.Time, wr.HolderName, wr.RecordDate,
                SwimTime.FormatMs(nrMs - wrMs)));
        }

        return result
            .OrderBy(r => r.Country, StringComparer.Ordinal)
            .ThenBy(r => r.Gender, StringComparer.Ordinal)
            .ThenBy(r => r.PoolType, StringComparer.Ordinal)
            .ThenBy(r => r.Style, StringComparer.Ordinal)
            .ThenBy(r => r.Distance, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Сердце правила для одной пары, когда дисциплина уже совпала (рейтинг стран берёт
    /// одну дисциплину и мировой к ней): мировой держит эта страна, а её национальный медленнее.
    /// </summary>
    public static bool IsBehind(string country, int nationalMs, string? worldHolderCountry, int worldMs) =>
        !string.IsNullOrEmpty(worldHolderCountry)
        && string.Equals(country, worldHolderCountry, StringComparison.OrdinalIgnoreCase)
        && nationalMs > worldMs;

    private static string Key(string country, Row r) =>
        $"{country.ToUpperInvariant()}|{r.AgeKey}|{r.Gender}|{r.PoolType}|{r.Style}|{r.Distance}";
}
