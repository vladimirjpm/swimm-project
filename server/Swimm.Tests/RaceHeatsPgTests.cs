using Microsoft.EntityFrameworkCore;
using Npgsql;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Клетки сетки заплывов против НАСТОЯЩЕГО Postgres (потоки занятия, этап 3 — миграция AddRaceHeats):
/// то, чего InMemory не видит. Отложенная уникальность клетки <c>UQ_LanePlanSwimmers_Cell</c> — обмен
/// двух пловцов клетками одним сохранением проходит, а две строки в одной клетке база не примет;
/// CHECK — заплыв только на дорожке и в 1..20; новые виды событий ленты. Пропуск, если PG недоступен.
///
/// Тест ходит в рабочую локальную базу: заводит свою группу и двух своих пловцов и в finally
/// удаляет их — каскад уносит план.
/// </summary>
[Collection(LiveDbCollection.Name)]
public class RaceHeatsPgTests
{
    private static readonly LanePlanKey Plan = LanePlanKey.Session(new DateOnly(2026, 12, 1), "20:00");

    private const string Conn =
        "Host=localhost;Port=5445;Database=swimm;Username=swimm;Password=swimm_local_dev";

    private static SwimmDbContext NewContext() =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseNpgsql(Conn, npgsql => npgsql.EnableRetryOnFailure(maxRetryCount: 3))
            .Options);

    private static SwimmDbContext? TryCreate()
    {
        var db = NewContext();
        try { if (!db.Database.CanConnect()) { db.Dispose(); return null; } return db; }
        catch { db.Dispose(); return null; }
    }

    [Fact]
    public async Task CellSwap_Passes_DuplicateCell_And_BadHeat_Refused_OnPostgres()
    {
        await using var probe = TryCreate();
        if (probe == null) return; // PG недоступен — пропуск
        var ownerId = await probe.AppUsers.OrderBy(u => u.Id).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        if (ownerId == null) return;

        var tag = Guid.NewGuid().ToString("N")[..8];
        var group = new HubGroup { Name = "PG heats test", Slug = $"pg-heats-{tag}", OwnerUserId = ownerId.Value, TrainingSchedule = TestSchedules.EveryDay() };
        var one = new Swimmer { LastName = "PgHeats", FirstName = $"One {tag}", BirthYear = 1980, Origin = "local" };
        var two = new Swimmer { LastName = "PgHeats", FirstName = $"Two {tag}", BirthYear = 1981, Origin = "local" };
        probe.AddRange(group, one, two);
        await probe.SaveChangesAsync();

        try
        {
            probe.HubGroupMembers.AddRange(
                new HubGroupMember { HubGroupId = group.Id, SwimmerId = one.Id, SortOrder = 1 },
                new HubGroupMember { HubGroupId = group.Id, SwimmerId = two.Id, SortOrder = 2 });
            await probe.SaveChangesAsync();

            LanePlanInputDto Input(int heatOfOne, int heatOfTwo) => new()
            {
                LaneCount = 4,
                Swimmers =
                [
                    new LanePlanSwimmerInputDto { SwimmerId = one.Id, LaneNo = 3, HeatNo = heatOfOne },
                    new LanePlanSwimmerInputDto { SwimmerId = two.Id, LaneNo = 3, HeatNo = heatOfTwo },
                ],
            };

            await using (var db = NewContext())
            {
                var plans = new LanePlanService(db);
                var save = await plans.SaveAsync(group.Id, Plan, Input(2, 1), ownerId.Value);
                Assert.True(save.Success, save.Error);

                // Обмен клетками: два UPDATE подряд — на первом в клетке двое, отложенное ограничение
                // проверяется только на COMMIT.
                save = await plans.SaveAsync(group.Id, Plan, Input(1, 2), ownerId.Value);
                Assert.True(save.Success, save.Error);
                Assert.True(await plans.SetStatusAsync(group.Id, Plan, LanePlanStatus.Published, ownerId.Value));
            }

            await using (var check = NewContext())
            {
                var rows = await check.LanePlanSwimmers.AsNoTracking()
                    .Where(r => r.Plan!.HubGroupId == group.Id).OrderBy(r => r.SwimmerId).ToListAsync();
                Assert.Equal([(one.Id, 1), (two.Id, 2)], rows.Select(r => (r.SwimmerId, r.HeatNo!.Value)));
            }

            // Двое в одной клетке мимо сервиса — база не примет (на COMMIT неявной транзакции сохранения).
            await using (var check = NewContext())
            {
                var row = await check.LanePlanSwimmers.SingleAsync(r => r.Plan!.HubGroupId == group.Id && r.SwimmerId == one.Id);
                row.HeatNo = 2;
                var error = await Assert.ThrowsAnyAsync<Exception>(() => check.SaveChangesAsync());
                Assert.Contains("UQ_LanePlanSwimmers_Cell", Flatten(error));
            }

            // CHECK: заплыв без дорожки и заплыв вне 1..20.
            await using (var check = NewContext())
            {
                var row = await check.LanePlanSwimmers.SingleAsync(r => r.Plan!.HubGroupId == group.Id && r.SwimmerId == one.Id);
                row.LaneNo = null;
                await Assert.ThrowsAsync<DbUpdateException>(() => check.SaveChangesAsync());
            }
            await using (var check = NewContext())
            {
                var row = await check.LanePlanSwimmers.SingleAsync(r => r.Plan!.HubGroupId == group.Id && r.SwimmerId == one.Id);
                row.HeatNo = 21;
                await Assert.ThrowsAsync<DbUpdateException>(() => check.SaveChangesAsync());
            }

            // Новые виды событий ленты проходят CHECK; признак «Not racing» у ответа есть в таблице.
            await using (var check = NewContext())
            {
                var planId = await check.LanePlans.Where(p => p.HubGroupId == group.Id).Select(p => p.Id).SingleAsync();
                check.LanePlanEvents.AddRange(
                    new LanePlanEvent { PlanId = planId, At = DateTime.UtcNow, Kind = LanePlanEventKind.NotRacing, SwimmerId = one.Id, FromLane = 3, ToLane = 1 },
                    new LanePlanEvent { PlanId = planId, At = DateTime.UtcNow, Kind = LanePlanEventKind.Racing, SwimmerId = one.Id, FromLane = 1, ToLane = 1 });
                check.HubGroupTrainingRsvps.Add(new HubGroupTrainingRsvp
                {
                    HubGroupId = group.Id, SessionDate = Plan.Date, SessionStart = Plan.Start!, SwimmerId = one.Id,
                    Answer = TrainingRsvpAnswer.Yes, RaceOptOut = true,
                });
                await check.SaveChangesAsync();
                Assert.True(await check.HubGroupTrainingRsvps.AnyAsync(r => r.HubGroupId == group.Id && r.RaceOptOut));
            }
        }
        finally
        {
            await using var cleanup = NewContext();
            await cleanup.HubGroups.Where(g => g.Id == group.Id).ExecuteDeleteAsync();
            await cleanup.Swimmers.Where(s => s.Id == one.Id || s.Id == two.Id).ExecuteDeleteAsync();
        }
    }

    /// <summary>Текст исключения со всеми вложенными: имя ограничения лежит в <see cref="PostgresException"/>.</summary>
    private static string Flatten(Exception? error)
    {
        var parts = new List<string>();
        for (; error != null; error = error.InnerException)
            parts.Add(error is PostgresException pg ? $"{pg.ConstraintName} {pg.MessageText}" : error.Message);
        return string.Join(" | ", parts);
    }
}
