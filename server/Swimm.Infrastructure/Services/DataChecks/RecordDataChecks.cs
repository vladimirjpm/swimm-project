using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Infrastructure.Services.DataChecks;

/// <summary>
/// Национальный рекорд медленнее мирового, который поставил пловец этой же страны (решение
/// Влада 07.12.2026). Правило — <c>CountryRecordBehindOwnWorld</c>, данные — тот же запрос,
/// что список на /Admin/Import (<see cref="ICountryRecordsBehindWorldQuery"/>).
///
/// Чинить в базе нечего: наша копия обязана совпадать с источником. Находка закрывается сама,
/// когда World Aquatics обновит национальные списки и прогон по странам их принесёт. Если
/// источник не обновит никогда (эстафета NED 4×50 в/с ж: NR 2009, WR 2020) — «Принять как есть».
/// </summary>
public sealed class CountryRecordSlowerThanOwnWorldCheck(ICountryRecordsBehindWorldQuery query) : IDataCheck
{
    public const string CheckId = "records.country-slower-than-own-wr";
    public string Id => CheckId;
    public string Title => "Национальный рекорд медленнее мирового своего пловца";
    public string Description =>
        "Мировой рекорд держит пловец (команда) страны, а её национальный рекорд в той же дисциплине " +
        "медленнее — так быть не может. Обычно World Aquatics обновил мировые, а списки национальных " +
        "ещё нет (после чемпионата мира). В базе не правим — копия совпадает с источником: прогнать " +
        "страны на /Admin/Import, когда источник обновится, находка закроется сама. Источник так и не " +
        "обновился — «Принять как есть».";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var rows = await query.ListAsync(ct);
        if (rows.Count == 0) return DataCheckOutcome.Empty;

        return new DataCheckOutcome(rows.Count, rows
            .Take(50)
            .Select(r => new DataCheckItem(
                "Record", r.RecordId,
                $"{r.Country} · {r.Gender} {r.PoolType} {r.Style} {r.Distance}: NR {r.NationalTime} " +
                $"медленнее WR {r.WorldTime} на {r.Gap}",
                $"NR — {r.NationalHolder ?? "—"}, {r.NationalDate ?? "—"}; WR — {r.WorldHolder ?? "—"}, {r.WorldDate ?? "—"}",
                "/Admin/Import?diff=records",
                PublicRoutes.RecordsRegion(r.Country, r.Gender, r.PoolType, r.Style, r.Distance),
                SubjectName: r.WorldHolder))
            .ToList());
    }
}
