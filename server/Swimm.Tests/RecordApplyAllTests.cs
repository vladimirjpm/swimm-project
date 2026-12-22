using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;
using Record = Swimm.Domain.Entities.Record;

namespace Swimm.Tests;

/// <summary>
/// «Применить все (кроме сомнительных)» (<see cref="RecordSourceCheckService.ApplyAllAsync"/>,
/// решение Влада 07.12.2026). Стережём:
/// <list type="number">
/// <item>порядок применения = <c>RecordSources.Order</c> (World Aquatics, потом федерация);</item>
/// <item>упавший источник в проходе 1 — ничего не применено;</item>
/// <item>федерация перепроверяется только если worldrecords что-то записал (общая клетка
/// country/ISR/open, И-13), иначе применяется дифф прохода 1;</item>
/// <item>упавшая перепроверка федерации — предупреждение, остальное применено;</item>
/// <item>источник без изменений Apply не зовёт; применённым проверкам ставится <c>AppliedAt</c>.</item>
/// </list>
/// </summary>
public class RecordApplyAllTests
{
    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    /// <summary>Подставной источник: считает вызовы, умеет падать целиком или на N-м вызове.</summary>
    private sealed class FakeProvider(string source, params ParsedRecordDto[] rows) : IRecordSourceProvider
    {
        public string Source => source;
        public IReadOnlyList<ParsedRecordDto> Rows { get; set; } = rows;
        public int Calls { get; private set; }
        public int? FailOnCall { get; set; }
        public bool AlwaysFail { get; set; }

        public Task<IReadOnlyList<ParsedRecordDto>> FetchAsync(RecordSourceRequest request, CancellationToken ct = default)
        {
            Calls++;
            return AlwaysFail || FailOnCall == Calls
                ? Task.FromException<IReadOnlyList<ParsedRecordDto>>(new InvalidOperationException("504"))
                : Task.FromResult(Rows);
        }
    }

    private const string Holder = "Holder";
    private const string Date = "01/01/2025";

    private static ParsedRecordDto Row(string regionType, string regionCode, string category, string ageKey, string time) =>
        new(regionType, regionCode, category, ageKey, "female", "50m", "freestyle", "50m", time, Holder, null, null, Date);

    private static Record Stored(string regionType, string regionCode, string category, string ageKey, string time) => new()
    {
        RegionType = regionType, RegionCode = regionCode, Category = category, AgeKey = ageKey,
        Gender = "female", PoolType = "50m", Style = "freestyle", Distance = "50m", Time = time,
        HolderName = Holder, RecordDate = Date, UpdatedAt = DateTime.UtcNow,
    };

    private sealed class Setup
    {
        public required SwimmDbContext Db { get; init; }
        public required RecordSourceCheckService Service { get; init; }
        public required Dictionary<string, FakeProvider> Providers { get; init; }
    }

    /// <summary>
    /// Все источники <c>RecordSources.Order</c>. worldrecords: 23.55 → 23.19 (если <paramref name="worldChanges"/>);
    /// isrorg-age: 26.10 → 26.00; остальные совпадают с базой. Часы тикают на каждый вызов,
    /// чтобы порядок <c>AppliedAt</c> был виден.
    /// </summary>
    private static async Task<Setup> BuildAsync(string name, bool worldChanges = true)
    {
        var db = CreateDb(name);
        db.Records.AddRange(
            Stored("world", "", "open", "", "23.55"),
            Stored("world", "", "masters", "25-29", "24.00"),
            Stored("world", "", "junior", "14-17", "24.00"),
            Stored("country", "ISR", "age", "15", "26.10"),
            Stored("country", "ISR", "masters", "25-29", "27.00"),
            Stored("country", "RUS", "junior", "0-17", "24.87"));
        await db.SaveChangesAsync();

        var providers = new[]
        {
            new FakeProvider(RecordSources.WorldRecords, Row("world", "", "open", "", worldChanges ? "23.19" : "23.55")),
            new FakeProvider(RecordSources.WaMasters, Row("world", "", "masters", "25-29", "24.00")),
            new FakeProvider(RecordSources.WaJunior, Row("world", "", "junior", "14-17", "24.00")),
            new FakeProvider(RecordSources.IsrOrgAge, Row("country", "ISR", "age", "15", "26.00")),
            new FakeProvider(RecordSources.IsrOrgMasters, Row("country", "ISR", "masters", "25-29", "27.00")),
            new FakeProvider(RecordSources.RusJunior, Row("country", "RUS", "junior", "0-17", "24.87")),
        };

        var tick = 0;
        var t0 = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var diff = new RecordDiffService(db, new MemoryCache(new MemoryCacheOptions()));
        var service = new RecordSourceCheckService(db, providers, diff, () => t0.AddSeconds(tick++));
        return new Setup { Db = db, Service = service, Providers = providers.ToDictionary(p => p.Source) };
    }

    private static Task<string> TimeOf(SwimmDbContext db, string regionType, string category) =>
        db.Records.AsNoTracking().Where(r => r.RegionType == regionType && r.Category == category)
            .Select(r => r.Time).SingleAsync();

    [Fact]
    public async Task AppliesInOrder_SetsAppliedAt_AndNothingSourcesAreNotApplied()
    {
        var s = await BuildAsync(nameof(AppliesInOrder_SetsAppliedAt_AndNothingSourcesAreNotApplied));
        await using var _ = s.Db;

        var result = await s.Service.ApplyAllAsync();

        Assert.False(result.Aborted);
        Assert.Null(result.Warning);
        Assert.Equal(RecordSources.Order, result.Sources.Select(x => x.Source).ToList());

        Assert.Equal("applied", result.Sources[0].Outcome);       // worldrecords
        Assert.Equal(1, result.Sources[0].Applied);
        Assert.Equal(["nothing", "nothing"], result.Sources.Skip(1).Take(2).Select(x => x.Outcome));
        Assert.Equal("applied", result.Sources[3].Outcome);       // isrorg-age
        Assert.Equal("nothing", result.Sources[4].Outcome);
        Assert.Equal("nothing", result.Sources[5].Outcome);       // rus-junior

        Assert.Equal("23.19", await TimeOf(s.Db, "world", "open"));
        Assert.Equal("26.00", await TimeOf(s.Db, "country", "age"));

        // AppliedAt — только у применённых, и World Aquatics раньше федерации.
        var applied = await s.Db.RecordSourceChecks.Where(c => c.AppliedAt != null).ToListAsync();
        Assert.Equal([RecordSources.WorldRecords, RecordSources.IsrOrgAge],
            applied.OrderBy(c => c.AppliedAt).Select(c => c.Source).ToList());
    }

    [Fact]
    public async Task FailedSourceInFirstPass_AbortsWithoutWritingAnything()
    {
        var s = await BuildAsync(nameof(FailedSourceInFirstPass_AbortsWithoutWritingAnything));
        await using var _ = s.Db;
        s.Providers[RecordSources.IsrOrgMasters].AlwaysFail = true;

        var result = await s.Service.ApplyAllAsync();

        Assert.True(result.Aborted);
        var failed = Assert.Single(result.Sources, x => x.Outcome == "failed");
        Assert.Equal(RecordSources.IsrOrgMasters, failed.Source);
        Assert.Contains("504", failed.Error);
        Assert.DoesNotContain(result.Sources, x => x.Outcome == "applied");

        Assert.Equal("23.55", await TimeOf(s.Db, "world", "open"));
        Assert.Equal("26.10", await TimeOf(s.Db, "country", "age"));
        Assert.DoesNotContain(s.Db.RecordSourceChecks, c => c.AppliedAt != null);
    }

    [Fact]
    public async Task Federation_IsRechecked_WhenWorldRecordsApplied()
    {
        var s = await BuildAsync(nameof(Federation_IsRechecked_WhenWorldRecordsApplied));
        await using var _ = s.Db;

        await s.Service.ApplyAllAsync();

        Assert.Equal(2, s.Providers[RecordSources.IsrOrgAge].Calls);
        Assert.Equal(2, s.Providers[RecordSources.IsrOrgMasters].Calls);
        Assert.Equal(1, s.Providers[RecordSources.WaMasters].Calls);   // не федерация — один раз
    }

    [Fact]
    public async Task Federation_IsNotRechecked_WhenWorldRecordsAppliedNothing()
    {
        var s = await BuildAsync(nameof(Federation_IsNotRechecked_WhenWorldRecordsAppliedNothing), worldChanges: false);
        await using var _ = s.Db;

        var result = await s.Service.ApplyAllAsync();

        Assert.Equal("nothing", result.Sources[0].Outcome);
        Assert.Equal(1, s.Providers[RecordSources.IsrOrgAge].Calls);
        Assert.Equal(1, s.Providers[RecordSources.IsrOrgMasters].Calls);
        // Дифф прохода 1 применился как есть.
        Assert.Equal("applied", result.Sources[3].Outcome);
        Assert.Equal("26.00", await TimeOf(s.Db, "country", "age"));
    }

    [Fact]
    public async Task FederationRecheckFails_WarnsAndKeepsWorldAquaticsApplied()
    {
        var s = await BuildAsync(nameof(FederationRecheckFails_WarnsAndKeepsWorldAquaticsApplied));
        await using var _ = s.Db;
        s.Providers[RecordSources.IsrOrgAge].FailOnCall = 2;

        var result = await s.Service.ApplyAllAsync();

        Assert.False(result.Aborted);
        Assert.NotNull(result.Warning);
        Assert.Contains("федерация не скачалась", result.Warning);

        Assert.Equal("applied", result.Sources[0].Outcome);
        var age = result.Sources.Single(x => x.Source == RecordSources.IsrOrgAge);
        Assert.Equal("failed", age.Outcome);
        Assert.Contains("504", age.Error);
        // Остальные источники по порядку всё равно разобраны.
        Assert.Equal("nothing", result.Sources.Single(x => x.Source == RecordSources.IsrOrgMasters).Outcome);

        Assert.Equal("23.19", await TimeOf(s.Db, "world", "open"));
        Assert.Equal("26.10", await TimeOf(s.Db, "country", "age"));   // федерация не применена
    }
}
