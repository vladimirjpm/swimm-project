using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Ночная очередь <c>Sys_LogligNightQueue</c> в НАСТОЯЩЕМ Postgres под рантайм-ролью swimm_rw: UNIQUE (Kind, OrgCompId,
/// DayId) с <c>NULLS NOT DISTINCT</c> и CHECK на Kind / State — InMemory их не видит (этап 2б, спецификация §5).
/// OrgCompId у теста отрицательный (настоящих таких нет), строки удаляются в finally. Пропуск, если PG недоступен или
/// миграция LogligNightQueue не применена. Образец — <see cref="Loglig2053StorePgTests"/>.
/// </summary>
[Collection(LiveDbCollection.Name)]
public class LogligNightQueuePgTests
{
    private const string Runtime =
        "Host=localhost;Port=5445;Database=swimm;Username=swimm_rw;Password=swimm_rw_local_dev";

    private static SwimmDbContext NewDb() =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseNpgsql(Runtime).Options);

    private static async Task<bool> Available()
    {
        await using var db = NewDb();
        try
        {
            if (!await db.Database.CanConnectAsync()) return false;
            await db.LogligNightQueue.AnyAsync();
            return true;
        }
        catch { return false; }
    }

    private static int NewOrg() => -Random.Shared.Next(1_000_000, 2_000_000);

    private static LogligNightItem Item(int org, int? day = null, string kind = "heat-pages", string state = "pending") =>
        new() { Kind = kind, OrgCompId = org, DayId = day, State = state, QueuedAt = DateTime.UtcNow };

    private static async Task Cleanup(int org)
    {
        await using var db = NewDb();
        await db.LogligNightQueue.Where(i => i.OrgCompId == org).ExecuteDeleteAsync();
    }

    private static async Task<PostgresException> SaveFails(LogligNightItem item)
    {
        await using var db = NewDb();
        db.LogligNightQueue.Add(item);
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        return Assert.IsType<PostgresException>(ex.InnerException);
    }

    [Fact]
    public async Task Unique_NullDayIdIsAValue()
    {
        if (!await Available()) return;
        var org = NewOrg();
        try
        {
            await using (var db = NewDb())
            {
                db.LogligNightQueue.Add(Item(org));
                db.LogligNightQueue.Add(Item(org, day: 7));
                db.LogligNightQueue.Add(Item(org, kind: "gender-card"));    // другой вид — можно
                await db.SaveChangesAsync();
            }

            Assert.Equal(PostgresErrorCodes.UniqueViolation, (await SaveFails(Item(org))).SqlState);          // DayId NULL второй раз
            Assert.Equal(PostgresErrorCodes.UniqueViolation, (await SaveFails(Item(org, day: 7))).SqlState);
        }
        finally { await Cleanup(org); }
    }

    [Fact]
    public async Task Check_KindAndState()
    {
        if (!await Available()) return;
        var org = NewOrg();
        try
        {
            var kind = await SaveFails(Item(org, kind: "club-new"));
            Assert.Equal((PostgresErrorCodes.CheckViolation, "CK_Sys_LogligNightQueue_Kind"), (kind.SqlState, kind.ConstraintName));
            var state = await SaveFails(Item(org, state: "running"));
            Assert.Equal((PostgresErrorCodes.CheckViolation, "CK_Sys_LogligNightQueue_State"), (state.SqlState, state.ConstraintName));
        }
        finally { await Cleanup(org); }
    }

    // Миграция LogligNightQueueSplits: вид «splits» разрешён CHECK. Пропуск, если миграция ещё не применена.
    [Fact]
    public async Task Check_SplitsKindAllowed()
    {
        if (!await Available()) return;
        var org = NewOrg();
        try
        {
            await using var db = NewDb();
            db.LogligNightQueue.Add(Item(org, kind: "splits"));
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { ConstraintName: "CK_Sys_LogligNightQueue_Kind" })
            {
                return;   // база без миграции LogligNightQueueSplits
            }
            Assert.Equal(1, await NewDb().LogligNightQueue.CountAsync(i => i.OrgCompId == org && i.Kind == "splits"));
        }
        finally { await Cleanup(org); }
    }
}
