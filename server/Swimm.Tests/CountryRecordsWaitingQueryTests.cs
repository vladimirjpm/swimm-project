using Microsoft.EntityFrameworkCore;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.DataChecks;
using Xunit;
using Record = Swimm.Domain.Entities.Record;

namespace Swimm.Tests;

/// <summary>
/// «Ждём источник» без принятых «как есть» (решение Влада 11.12.2026): давнее отставание источника,
/// закрытое на /Admin/Health, в строку состояния дашборда и в пробу ожидающих не входит.
/// </summary>
public class CountryRecordsWaitingQueryTests
{
    private static SwimmDbContext Db() =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase("records-waiting-" + Guid.NewGuid()).Options);

    private static Record Rec(string regionType, string code, string distance, string time, string holderCountry) => new()
    {
        RegionType = regionType, RegionCode = code, Category = "open", AgeKey = "",
        Gender = "female", PoolType = "25m", Style = "freestyle", Distance = distance,
        Time = time, HolderName = "Holder", HolderCountry = holderCountry, RecordDate = "07/12/2026",
        UpdatedAt = DateTime.UtcNow,
    };

    /// <summary>Две страны отстают от мирового своего пловца: USA (свежее) и NED (давнее).</summary>
    private static async Task<(SwimmDbContext Db, int UsaId, int NedId)> SeedAsync()
    {
        var db = Db();
        db.Records.AddRange(
            Rec("world", "", "50m", "22.57", "USA"),
            Rec("world", "", "100m", "50.00", "NED"));
        var usa = Rec("country", "USA", "50m", "22.75", "USA");
        var ned = Rec("country", "NED", "100m", "50.90", "NED");
        db.Records.AddRange(usa, ned);
        await db.SaveChangesAsync();
        return (db, usa.Id, ned.Id);
    }

    private static DataCheckFinding Finding(int recordId, string? resolution, string checkId = CountryRecordSlowerThanOwnWorldCheck.CheckId) => new()
    {
        CheckId = checkId, EntityType = "Record", EntityId = recordId, Severity = 1,
        Message = "NR медленнее WR", Resolution = resolution,
    };

    [Fact]
    public async Task Accepted_finding_is_left_out_of_waiting_but_stays_in_full_list()
    {
        var (db, usaId, nedId) = await SeedAsync();
        await using var _ = db;
        db.DataCheckFindings.Add(Finding(nedId, DataCheckResolutions.Accepted));
        await db.SaveChangesAsync();
        var query = new CountryRecordsBehindWorldQuery(db);

        Assert.Equal(2, (await query.ListAsync()).Count);
        Assert.Equal(usaId, Assert.Single(await query.ListWaitingAsync()).RecordId);
    }

    [Fact]
    public async Task Open_fixed_and_foreign_check_findings_do_not_hide_rows()
    {
        var (db, usaId, nedId) = await SeedAsync();
        await using var _ = db;
        db.DataCheckFindings.AddRange(
            Finding(usaId, null),                                   // открытая
            Finding(nedId, DataCheckResolutions.Fixed),             // исчезала и вернулась
            Finding(nedId, DataCheckResolutions.Accepted, "records.other-check")); // принята у ДРУГОЙ проверки
        await db.SaveChangesAsync();

        Assert.Equal(2, (await new CountryRecordsBehindWorldQuery(db).ListWaitingAsync()).Count);
    }

    [Fact]
    public async Task No_findings_waiting_equals_full_list()
    {
        var (db, _, _) = await SeedAsync();
        await using var __ = db;
        var query = new CountryRecordsBehindWorldQuery(db);

        Assert.Equal((await query.ListAsync()).Count, (await query.ListWaitingAsync()).Count);
    }
}
