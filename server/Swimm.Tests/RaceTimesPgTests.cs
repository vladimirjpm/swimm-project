using Microsoft.EntityFrameworkCore;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Времена заплывов против НАСТОЯЩЕГО Postgres (потоки занятия, этап 4 — миграция
/// AddTrainingResultRepeatUnique): то, чего InMemory не видит. Ввод из сетки пишет и правит строку
/// под advisory-lock группы; вторую строку того же повтора «сессия + пловец + сет + порядок» мимо
/// сервиса база не примет (<c>UQ_TrainingResults_Repeat</c>). Пропуск, если PG недоступен.
///
/// Тест ходит в рабочую локальную базу: заводит свою группу и своего пловца и в finally удаляет их
/// (времена — раньше пловца: FK RESTRICT).
/// </summary>
[Collection(LiveDbCollection.Name)]
public class RaceTimesPgTests
{
    private static readonly LanePlanKey Plan = LanePlanKey.Session(new DateOnly(2026, 12, 1), "20:00");
    private static readonly DateOnly Today = new(2026, 12, 2);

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
    public async Task SaveUpsertsOneRow_DuplicateRepeatRefused_OnPostgres()
    {
        await using var probe = TryCreate();
        if (probe == null) return; // PG недоступен — пропуск
        var ownerId = await probe.AppUsers.OrderBy(u => u.Id).Select(u => (int?)u.Id).FirstOrDefaultAsync();
        if (ownerId == null) return;

        var tag = Guid.NewGuid().ToString("N")[..8];
        var group = new HubGroup { Name = "PG race times test", Slug = $"pg-race-times-{tag}", OwnerUserId = ownerId.Value, TrainingSchedule = TestSchedules.EveryDay() };
        var one = new Swimmer { LastName = "PgRaceTimes", FirstName = $"One {tag}", BirthYear = 1980, Gender = "male", Origin = "local" };
        probe.AddRange(group, one);
        await probe.SaveChangesAsync();

        try
        {
            probe.HubGroupMembers.Add(new HubGroupMember { HubGroupId = group.Id, SwimmerId = one.Id, SortOrder = 1 });
            await probe.SaveChangesAsync();

            await using (var db = NewContext())
            {
                var plans = new LanePlanService(db);
                var save = await plans.SaveAsync(group.Id, Plan, new LanePlanInputDto
                {
                    LaneCount = 4,
                    Swimmers = [new LanePlanSwimmerInputDto { SwimmerId = one.Id, LaneNo = 3, HeatNo = 1 }],
                }, ownerId.Value);
                Assert.True(save.Success, save.Error);
                var (found, error) = await plans.SaveWorkoutAsync(group.Id, Plan, new WorkoutDto
                {
                    Streams = [new WorkoutStreamDto { Key = "race", Kind = "race", Heats = 2, Lanes = [3, 4] }],
                    Sets = [new WorkoutSetDto { Stream = "race", Timed = true, Lines = [new WorkoutLineDto { Reps = 2, Distance = 100 }] }],
                });
                Assert.True(found && error == null, error);
            }

            RaceTimesInputDto Input(string? time) => new() { Entries = [new RaceTimeEntryDto { No = 1, Time = time, Dive = true }] };

            // Первая запись заводит сессию и строку, вторая правит ТУ ЖЕ строку.
            await using (var db = NewContext())
            {
                var service = new RaceTimesService(db, new HubGroupTrainingRepository(db));
                var first = await service.SaveAsync(group.Id, Plan, one.Id, Input("129"), ownerId.Value, Today);
                Assert.True(first.Status == 0, first.Error);
                var second = await service.SaveAsync(group.Id, Plan, one.Id, Input("1:28.5"), ownerId.Value, Today);
                Assert.True(second.Status == 0, second.Error);
            }

            int sessionId;
            await using (var check = NewContext())
            {
                var row = await check.TrainingResults.AsNoTracking().Include(r => r.Session)
                    .SingleAsync(r => r.Session!.HubGroupId == group.Id);
                Assert.Equal((one.Id, 1, 1, "1:28.5", 88_500, true, "male"),
                    (row.SwimmerId, row.SetNo, row.OrderNo, row.TimeOriginal, row.TimeMillisecond!.Value, row.IsDive, row.Gender));
                Assert.Equal("20:00", row.Session!.StartTime);
                sessionId = row.SessionId;
            }

            // Вторая строка того же повтора мимо сервиса (ручной файл без DELETE) — база не примет.
            await using (var check = NewContext())
            {
                var styleId = await check.Styles.Where(s => s.Name == "freestyle").Select(s => s.Id).FirstAsync();
                check.TrainingResults.Add(new TrainingResult
                {
                    SessionId = sessionId, SwimmerId = one.Id, StyleId = styleId, Distance = "100", Gender = "male",
                    TimeOriginal = "1:30", TimeMillisecond = 90_000, SetNo = 1, OrderNo = 1,
                });
                var error = await Assert.ThrowsAnyAsync<Exception>(() => check.SaveChangesAsync());
                Assert.Contains("UQ_TrainingResults_Repeat", Flatten(error));
            }

            // Пустое время стирает строку; сессия без времён остаётся (её можно удалить в ленте).
            await using (var db = NewContext())
            {
                var service = new RaceTimesService(db, new HubGroupTrainingRepository(db));
                var cleared = await service.SaveAsync(group.Id, Plan, one.Id, Input(null), ownerId.Value, Today);
                Assert.True(cleared.Status == 0, cleared.Error);
                Assert.False(await db.TrainingResults.AnyAsync(r => r.SessionId == sessionId));
            }
        }
        finally
        {
            await using var cleanup = NewContext();
            await cleanup.TrainingResults.Where(r => r.Session!.HubGroupId == group.Id).ExecuteDeleteAsync();
            await cleanup.HubGroups.Where(g => g.Id == group.Id).ExecuteDeleteAsync();
            await cleanup.Swimmers.Where(s => s.Id == one.Id).ExecuteDeleteAsync();
        }
    }

    /// <summary>Текст исключения со всеми вложенными: имя ограничения лежит во внутреннем исключении Npgsql.</summary>
    private static string Flatten(Exception? error)
    {
        var text = "";
        for (; error != null; error = error.InnerException) text += error.Message + " | ";
        return text;
    }
}
