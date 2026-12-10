using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.LogligBudget;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Счётчик <c>Sys_Loglig2053Counts</c> и «закрыто до» <c>Sys_Loglig2053Blocks</c> в НАСТОЯЩЕМ Postgres под рантайм-ролью
/// swimm_rw: прибавка держится на <c>ON CONFLICT … DO UPDATE</c>, а InMemory его не проверяет (§4, §12). Процесс у теста
/// свой (<c>ut-…</c>), строки удаляются в finally. Пропуск, если PG недоступен или миграция Loglig2053CountsAndBlocks
/// ещё не применена. Образец — <see cref="JobRunClaimPgTests"/>.
/// </summary>
[Collection(LiveDbCollection.Name)]
public class Loglig2053StorePgTests
{
    private const string Runtime =
        "Host=localhost;Port=5445;Database=swimm;Username=swimm_rw;Password=swimm_rw_local_dev";

    private static SwimmDbContext NewDb() =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseNpgsql(Runtime).Options);

    private static ServiceProvider Services() =>
        new ServiceCollection().AddDbContext<SwimmDbContext>(o => o.UseNpgsql(Runtime)).BuildServiceProvider();

    private static async Task<bool> Available()
    {
        await using var db = NewDb();
        try
        {
            if (!await db.Database.CanConnectAsync()) return false;
            await db.Loglig2053Counts.AnyAsync();      // таблицы нет — миграция не применена
            await db.Loglig2053Blocks.AnyAsync();
            return true;
        }
        catch { return false; }
    }

    private static string NewProcess() => "ut-" + Guid.NewGuid().ToString("N")[..8];

    private static async Task Cleanup(string process)
    {
        await using var db = NewDb();
        await db.Loglig2053Counts.Where(c => c.Process == process).ExecuteDeleteAsync();
        await db.Loglig2053Blocks.Where(b => b.Process == process).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Upsert_AddsToExistingRow_SumAndPrune()
    {
        if (!await Available()) return;
        var process = NewProcess();
        await using var sp = Services();
        var store = new Loglig2053CountStore(sp.GetRequiredService<IServiceScopeFactory>());
        var day = new DateOnly(2026, 12, 10);
        try
        {
            await store.AddAsync([new(day, process, "", "sl", 1, 3, 1, 0, 30), new(day, process, "start-list", "card", 1, 2, 0, 0, 30)]);
            await store.AddAsync([new(day, process, "", "sl", 1, 4, 0, 2, 35)]);           // та же строка — прибавка
            await store.AddAsync([new(day.AddYears(-30), process, "", "sl", 1, 9, 0, 0, 30)]);

            await using (var db = NewDb())
            {
                var row = await db.Loglig2053Counts.AsNoTracking()
                    .SingleAsync(c => c.Process == process && c.Day == day && c.Job == "" && c.Kind == "sl");
                Assert.Equal((7, 1, 2, 35), (row.Requests, row.Refused429, row.CapRefused, row.Cap));
            }
            Assert.Equal(9, await store.SumRequestsAsync(day, process));
            Assert.Equal(0, await store.SumRequestsAsync(day, process + "x"));

            await store.PruneAsync(day.AddYears(-29));   // далёкое прошлое — живой счёт базы не задет
            Assert.Equal(0, await store.SumRequestsAsync(day.AddYears(-30), process));
            Assert.Equal(9, await store.SumRequestsAsync(day, process));
        }
        finally { await Cleanup(process); }
    }

    /// <summary>Два писателя (прод и ProdAdmin пишут в одну базу) разом на одну строку — ничего не теряется.</summary>
    [Fact]
    public async Task ConcurrentUpserts_DoNotLoseCounts()
    {
        if (!await Available()) return;
        var process = NewProcess();
        await using var sp = Services();
        var store = new Loglig2053CountStore(sp.GetRequiredService<IServiceScopeFactory>());
        var day = new DateOnly(2026, 12, 10);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 10).Select(_ =>
                store.AddAsync([new Loglig2053CountDelta(day, process, "", "sl", 1, 1, 0, 0, 30)])));
            Assert.Equal(10, await store.SumRequestsAsync(day, process));
        }
        finally { await Cleanup(process); }
    }

    [Fact]
    public async Task BlockStore_UpsertOverwrites_LoadsOwnProcess()
    {
        if (!await Available()) return;
        var process = NewProcess();
        await using var sp = Services();
        var store = new Loglig2053BlockStore(sp.GetRequiredService<IServiceScopeFactory>());
        var at = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        try
        {
            Assert.Null(await store.LoadAsync(process));
            await store.SaveAsync(new Loglig2053Block { Process = process, Until = at.AddDays(5), RetryAfterRaw = "432000", SetAt = at });
            await store.SaveAsync(new Loglig2053Block { Process = process, Until = at.AddHours(3), RetryAfterRaw = null, SetAt = at.AddDays(6) });

            var row = await store.LoadAsync(process);
            Assert.NotNull(row);
            Assert.Equal((at.AddHours(3), (string?)null, at.AddDays(6)), (row.Until, row.RetryAfterRaw, row.SetAt));
        }
        finally { await Cleanup(process); }
    }
}
