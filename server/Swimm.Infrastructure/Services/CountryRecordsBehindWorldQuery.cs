using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Читает мировые и страновые open-рекорды и отдаёт их правилу
/// <see cref="CountryRecordBehindOwnWorld"/>. Два запроса: мировых — около 120 строк,
/// страновых open — около 14 тысяч, но берутся только пять осей, время и держатель.
/// </summary>
public sealed class CountryRecordsBehindWorldQuery(SwimmDbContext db) : ICountryRecordsBehindWorldQuery
{
    private const string Open = "open";

    public async Task<IReadOnlyList<CountryRecordBehindWorldDto>> ListAsync(CancellationToken ct = default)
    {
        var world = await Rows("world", ct);
        if (world.Count == 0) return [];
        var countries = await Rows("country", ct);
        return CountryRecordBehindOwnWorld.Find(countries, world);
    }

    public async Task<IReadOnlyList<CountryRecordBehindWorldDto>> ListWaitingAsync(CancellationToken ct = default)
    {
        var rows = await ListAsync(ct);
        if (rows.Count == 0) return rows;

        // Принятые «как есть» находки проверки records.country-slower-than-own-wr — ключ находки (CheckId, Record, Id).
        var accepted = (await db.DataCheckFindings.AsNoTracking()
                .Where(f => f.CheckId == DataChecks.CountryRecordSlowerThanOwnWorldCheck.CheckId
                            && f.EntityType == "Record" && f.EntityId != null
                            && f.Resolution == DataCheckResolutions.Accepted)
                .Select(f => f.EntityId!.Value)
                .ToListAsync(ct))
            .ToHashSet();
        return accepted.Count == 0 ? rows : rows.Where(r => !accepted.Contains(r.RecordId)).ToList();
    }

    private Task<List<CountryRecordBehindOwnWorld.Row>> Rows(string regionType, CancellationToken ct) =>
        db.Records.AsNoTracking()
            .Where(r => r.RegionType == regionType && r.Category == Open)
            .Select(r => new CountryRecordBehindOwnWorld.Row(
                r.Id, r.RegionCode, r.AgeKey, r.Gender, r.PoolType, r.Style, r.Distance,
                r.Time, r.HolderName, r.HolderCountry, r.RecordDate))
            .ToListAsync(ct);
}
