using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Счёт дня потолка :2053 в памяти и сверка с базой (docs/plans/loglig-week-budget-plan.md §3), писатель счётчика (§4).
/// </summary>
public class Loglig2053DayBudgetTests
{
    private static readonly Uri Sl = new("https://loglig.com:2053/LeagueTable/StartList/1");
    private static readonly Uri Card = new("https://loglig.com:2053/Players/Details/7");

    private static async Task<int> AdmitMany(Loglig2053TestKit kit, Uri uri, int times)
    {
        var allowed = 0;
        for (var i = 0; i < times; i++)
        {
            var a = await kit.Budget.AdmitAsync(uri, CancellationToken.None);
            if (a.Allowed) { allowed++; kit.Budget.Sent(a, refused429: false); }
        }
        return allowed;
    }

    /// <summary>«Перезапуск»: новый процесс поднимает счёт дня из базы и не начинает с нуля.</summary>
    [Fact]
    public async Task AfterRestart_CountComesFromDatabase()
    {
        var kit = new Loglig2053TestKit();
        kit.Counts.StoredSum = 25;

        Assert.Equal(5, await AdmitMany(kit, Sl, 10));
        Assert.Equal(30, kit.Budget.UsedToday);
    }

    [Fact]
    public async Task Sync_OncePerMinute_TakesLarger()
    {
        var kit = new Loglig2053TestKit();
        await AdmitMany(kit, Sl, 3);
        Assert.Equal(1, kit.Counts.SumReads);

        kit.Counts.StoredSum = 2;                       // база отстаёт от памяти — берём память
        kit.Clock.Advance(TimeSpan.FromSeconds(61));
        await AdmitMany(kit, Sl, 1);
        Assert.Equal((2, 4), (kit.Counts.SumReads, kit.Budget.UsedToday));

        kit.Counts.StoredSum = 20;                      // база впереди (другой экземпляр того же процесса) — берём базу
        await AdmitMany(kit, Sl, 1);                    // минута ещё не прошла — не перечитываем
        Assert.Equal(5, kit.Budget.UsedToday);
        kit.Clock.Advance(TimeSpan.FromSeconds(61));
        await AdmitMany(kit, Sl, 1);
        Assert.Equal(21, kit.Budget.UsedToday);
    }

    [Fact]
    public async Task NewIsraelDay_StartsFromZero()
    {
        // 21:50 UTC = 23:50 по Израилю (зима).
        var kit = new Loglig2053TestKit(new DateTimeOffset(2026, 12, 10, 21, 50, 0, TimeSpan.Zero));
        Assert.Equal(30, await AdmitMany(kit, Sl, 31));

        kit.Clock.Advance(TimeSpan.FromMinutes(15));    // 00:05 по Израилю — новые сутки
        Assert.Equal(30, await AdmitMany(kit, Sl, 31));
    }

    [Fact]
    public async Task DatabaseDown_CountsInMemory_NoThrow()
    {
        var kit = new Loglig2053TestKit();
        kit.Counts.Fail = true;

        Assert.Equal(30, await AdmitMany(kit, Sl, 32));
        Assert.Equal(1, kit.Counts.SumReads);           // повтор не раньше чем через минуту
    }

    [Fact]
    public async Task ReserveFailure_TreatedAsWholeCap()
    {
        var kit = new Loglig2053TestKit(runsPulls: true, reserve: new FixedReserve(0, fail: true));

        Assert.False((await kit.Budget.AdmitAsync(Card, CancellationToken.None)).Allowed);
        Assert.True((await kit.Budget.AdmitAsync(Sl, CancellationToken.None)).Allowed);
    }

    [Fact]
    public async Task Release_ReturnsPlace_OnlyForSameDay()
    {
        var kit = new Loglig2053TestKit();
        var a = await kit.Budget.AdmitAsync(Sl, CancellationToken.None);
        Assert.Equal(1, kit.Budget.UsedToday);

        kit.Budget.Release(a);
        Assert.Equal(0, kit.Budget.UsedToday);
        Assert.Empty(await kit.FlushAsync());           // не ушёл в сеть — в счётчике его нет
    }

    // ── RoomAsync (этап 2б) ─────────────────────────────────────────────────

    private static Loglig2053TestKit Level2Kit(Swimm.Application.Abstractions.ILoglig2053Reserve? reserve = null, bool runsPulls = false)
    {
        var kit = new Loglig2053TestKit(runsPulls: runsPulls, reserve: reserve);
        kit.Settings.Update(LogligLevels.SettingKey, "2");
        return kit;
    }

    [Fact]
    public async Task RoomAsync_DoesNotChangeCount()
    {
        var kit = Level2Kit();
        Assert.Equal(2, await kit.Budget.RoomAsync(Loglig2053Rows.ClubNew, CancellationToken.None));
        Assert.Equal(2, await kit.Budget.RoomAsync(Loglig2053Rows.ClubNew, CancellationToken.None));
        Assert.Equal(0, kit.Budget.UsedToday);
        Assert.Empty(await kit.FlushAsync());
    }

    [Fact]
    public async Task RoomAsync_ShrinksAfterAdmit()
    {
        var kit = Level2Kit();
        Assert.Equal(20, await kit.Budget.RoomAsync(Loglig2053Rows.HeatPages, CancellationToken.None));

        using (BackgroundJobScope.Begin("loglig-rows-night"))
        using (Loglig2053Purpose.Begin(Loglig2053Rows.HeatPages))
        {
            var a = await kit.Budget.AdmitAsync(
                new Uri("https://loglig.com:2053/LeagueTable/AthleticsDisciplineResults/5"), CancellationToken.None);
            Assert.True(a.Allowed);
        }
        Assert.Equal(19, await kit.Budget.RoomAsync(Loglig2053Rows.HeatPages, CancellationToken.None));
        Assert.Equal(1, kit.Budget.UsedToday);
    }

    [Fact]
    public async Task RoomAsync_DayCapBelowRowQuota()
    {
        var kit = Level2Kit();
        kit.Counts.StoredSum = 55;                      // потолок 60, ушло 55
        Assert.Equal(5, await kit.Budget.RoomAsync(Loglig2053Rows.HeatPages, CancellationToken.None));
    }

    [Fact]
    public async Task RoomAsync_ReserveFailure_ZeroForOptional()
    {
        var kit = Level2Kit(new FixedReserve(0, fail: true), runsPulls: true);
        Assert.Equal(0, await kit.Budget.RoomAsync(Loglig2053Rows.ClubNew, CancellationToken.None));
        Assert.Equal(60, await kit.Budget.RoomAsync(Loglig2053Rows.StartList, CancellationToken.None));
    }

    [Fact]
    public async Task RoomAsync_Level1_CardRowsOff()
    {
        var kit = new Loglig2053TestKit();
        Assert.Equal(0, await kit.Budget.RoomAsync(Loglig2053Rows.HeatPages, CancellationToken.None));
    }

    // ── Писатель ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Writer_FoldsBatchByKey()
    {
        var kit = new Loglig2053TestKit();
        var day = new DateOnly(2026, 12, 10);
        kit.Writer.Add(new(day, "prod", "", "sl", 1, 1, 0, 0, 30));
        kit.Writer.Add(new(day, "prod", "", "sl", 1, 1, 1, 0, 30));
        kit.Writer.Add(new(day, "prod", "", "sl", 1, 0, 0, 1, 35));
        kit.Writer.Add(new(day, "prod", "start-list", "sl", 1, 1, 0, 0, 30));

        Assert.Equal(2, await kit.Writer.FlushAsync(CancellationToken.None));

        var manual = kit.Counts.Added.Single(r => r.Job == "");
        Assert.Equal((2, 1, 1, 35), (manual.Requests, manual.Refused429, manual.CapRefused, manual.Cap));
        Assert.Equal(1, kit.Counts.Added.Single(r => r.Job == "start-list").Requests);
        Assert.Equal(0, await kit.Writer.FlushAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Writer_DatabaseDown_BatchLost_NoThrow()
    {
        var kit = new Loglig2053TestKit();
        kit.Counts.Fail = true;
        kit.Writer.Add(new(new DateOnly(2026, 12, 10), "prod", "", "sl", 1, 1, 0, 0, 30));

        Assert.Equal(1, await kit.Writer.FlushAsync(CancellationToken.None));
        kit.Counts.Fail = false;
        Assert.Equal(0, await kit.Writer.FlushAsync(CancellationToken.None));   // пачка не повторяется
        Assert.Empty(kit.Counts.Added);
    }

    [Fact]
    public async Task Writer_PrunesOncePerDay_Keeps90Days()
    {
        var kit = new Loglig2053TestKit();
        await kit.Writer.PruneIfDueAsync(CancellationToken.None);
        await kit.Writer.PruneIfDueAsync(CancellationToken.None);
        Assert.Equal([new DateOnly(2026, 12, 10).AddDays(-Loglig2053BudgetRules.KeepDays)], kit.Counts.PrunedBefore);

        kit.Clock.Advance(TimeSpan.FromDays(1));
        await kit.Writer.PruneIfDueAsync(CancellationToken.None);
        Assert.Equal(2, kit.Counts.PrunedBefore.Count);
    }
}
