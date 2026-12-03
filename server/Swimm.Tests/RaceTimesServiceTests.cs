using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Потоки занятия, этап 4 (docs/plans/trainings-coach-flow-plan.md §5.5) — сервис на InMemory: тренер
/// вводит времена заплывов в сетке, они ложатся во времена тренировки. Сессия времён заводится первой
/// записью; у занятия с ручной заливкой времена попадают в ЕЁ строки; пустое время стирает результат;
/// на будущее занятие ввод закрыт; участник читает только опубликованный план.
/// Уникальность строки в Postgres — <see cref="RaceTimesPgTests"/>.
/// </summary>
public class RaceTimesServiceTests
{
    private static readonly DateOnly Tue = new(2026, 12, 1);
    private static readonly DateOnly Wed = new(2026, 12, 2);
    private static LanePlanKey Plan => LanePlanKey.Session(Tue, "20:00");

    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private sealed record Seed(int GroupId, int Coach, int Anna, int Ben, int Eli);

    private static RaceTimesService Service(SwimmDbContext db) => new(db, new HubGroupTrainingRepository(db));

    /// <summary>
    /// Вторник 01.12 20:00, 4 дорожки: 3 и 4 — поток «заплывы» (2 заплыва), сет «Timed» 100, 100, 50, 50.
    /// Anna (F) и Ben (M) стоят в клетках, Eli — на обычной дорожке 1.
    /// </summary>
    private static async Task<Seed> SeedAsync(SwimmDbContext db, bool timed = true, bool publish = false)
    {
        var coach = new AppUser { Email = "coach@example.com", DisplayName = "Coach", SecurityStamp = "s" };
        Swimmer S(string name, string gender) => new() { LastName = name[..1], FirstName = name, BirthYear = 1980, Gender = gender };
        var (anna, ben, eli) = (S("Anna", "female"), S("Ben", "male"), S("Eli", "male"));
        var schedule = new GroupTrainingSchedule
        {
            PoolType = "25m",
            Slots = [new GroupTrainingSlot { Day = 2, Start = "20:00", End = "21:00" }],
        };
        var group = new HubGroup { Name = "Dolphins", Slug = "dolphins", Owner = coach, TrainingSchedule = schedule.ToJson() };
        db.AddRange(coach, anna, ben, eli, group);
        db.Styles.AddRange(RaceTimesRules.Styles.Select(name => new Style { Name = name }));
        await db.SaveChangesAsync();
        var order = 0;
        foreach (var s in new[] { anna, ben, eli })
            db.HubGroupMembers.Add(new HubGroupMember { HubGroupId = group.Id, SwimmerId = s.Id, SortOrder = ++order });
        await db.SaveChangesAsync();

        var plans = new LanePlanService(db);
        var saved = await plans.SaveAsync(group.Id, Plan, new LanePlanInputDto
        {
            LaneCount = 4,
            Swimmers =
            [
                new LanePlanSwimmerInputDto { SwimmerId = anna.Id, LaneNo = 3, HeatNo = 2 },
                new LanePlanSwimmerInputDto { SwimmerId = ben.Id, LaneNo = 4, HeatNo = 1 },
                new LanePlanSwimmerInputDto { SwimmerId = eli.Id, LaneNo = 1 },
            ],
        }, coach.Id);
        Assert.True(saved.Success, saved.Error);

        var (found, error) = await plans.SaveWorkoutAsync(group.Id, Plan, new WorkoutDto
        {
            Streams =
            [
                new WorkoutStreamDto { Key = "race", Title = "Races", Kind = "race", Heats = 2, Lanes = [3, 4] },
                new WorkoutStreamDto { Key = "regular", Title = "Regular", Lanes = [1, 2] },
            ],
            Sets =
            [
                new WorkoutSetDto { Title = "Warm-up", Stream = "race", Lines = [new WorkoutLineDto { Reps = 1, Distance = 400 }] },
                new WorkoutSetDto
                {
                    Title = "Races", Stream = "race", Timed = timed,
                    Lines =
                    [
                        new WorkoutLineDto { Reps = 1, Distance = 100 }, new WorkoutLineDto { Reps = 1, Distance = 100 },
                        new WorkoutLineDto { Reps = 1, Distance = 50 }, new WorkoutLineDto { Reps = 1, Distance = 50 },
                    ],
                },
            ],
        });
        Assert.True(found && error == null, error);
        if (publish) Assert.True(await plans.SetStatusAsync(group.Id, Plan, LanePlanStatus.Published, coach.Id));

        return new Seed(group.Id, coach.Id, anna.Id, ben.Id, eli.Id);
    }

    private static RaceTimesInputDto Input(params (int No, string? Time, string? Style, bool Dive)[] entries) => new()
    {
        Entries = entries.Select(e => new RaceTimeEntryDto { No = e.No, Time = e.Time, Style = e.Style, Dive = e.Dive }).ToList(),
    };

    [Fact]
    public async Task Get_ListsStarts_OfTheTimedSet()
    {
        await using var db = CreateDb(nameof(Get_ListsStarts_OfTheTimedSet));
        var s = await SeedAsync(db);

        var times = await Service(db).GetAsync(s.GroupId, Plan, isManager: true, todayLocal: Wed);

        Assert.Equal([(1, 100, 1, 1), (2, 100, 1, 2), (3, 50, 2, 1), (4, 50, 2, 2)],
            times!.Starts.Select(x => (x.No, x.Distance, x.SetNo, x.OrderNo)));
        Assert.All(times.Starts, x => Assert.Equal("race", x.Stream));
        Assert.Empty(times.Times);
        Assert.True(times.CanEnter);
        Assert.Null(times.Blocked);
    }

    [Fact]
    public async Task Save_FirstTime_CreatesTheDaySession_LikeTheManualUpload()
    {
        await using var db = CreateDb(nameof(Save_FirstTime_CreatesTheDaySession_LikeTheManualUpload));
        var s = await SeedAsync(db);

        var result = await Service(db).SaveAsync(s.GroupId, Plan, s.Anna,
            Input((1, "129", null, false), (3, "32.3", "butterfly", true)), s.Coach, Wed);

        Assert.Equal(0, result.Status);
        var session = await db.TrainingSessions.AsNoTracking().SingleAsync();
        Assert.Equal(("20261201", "2x100->2x50", "20:00", "25m", s.Coach),
            (session.ExternalTrainingId, session.Name, session.StartTime, session.PoolType, session.CreatedByUserId!.Value));
        Assert.Equal(DateTimeKind.Utc, session.Date.Kind);

        var rows = await db.TrainingResults.AsNoTracking().Include(r => r.Style).OrderBy(r => r.SetNo).ToListAsync();
        Assert.Equal(
            [(1, 1, "100", "1:29", 89_000, "freestyle", false), (2, 1, "50", "0:32.3", 32_300, "butterfly", true)],
            rows.Select(r => (r.SetNo, r.OrderNo, r.Distance, r.TimeOriginal, r.TimeMillisecond!.Value, r.Style!.Name, r.IsDive)));
        // Пол — из карточки пловца, интенсивность заплыва — максимум.
        Assert.All(rows, r => Assert.Equal(("female", "v5", s.Anna), (r.Gender, r.Intensity, r.SwimmerId)));

        // Ответ — свежие времена занятия.
        Assert.Equal([(s.Anna, 1, 1, "1:29"), (s.Anna, 2, 1, "0:32.3")],
            result.Times!.Times.Select(t => (t.SwimmerId, t.SetNo, t.OrderNo, t.Time)));
    }

    [Fact]
    public async Task Save_OverManualUpload_UpdatesTheSameRow_KeepsItsOtherFields()
    {
        await using var db = CreateDb(nameof(Save_OverManualUpload_UpdatesTheSameRow_KeepsItsOtherFields));
        var s = await SeedAsync(db);
        // Ручная заливка 01.12: сессия без начала с ключом дня, у Ben вторая сотня (1.2) с интервалом.
        var freestyle = await db.Styles.Where(x => x.Name == "freestyle").Select(x => x.Id).SingleAsync();
        var manual = new TrainingSession
        {
            HubGroupId = s.GroupId, ExternalTrainingId = "20261201", Name = "2x100->2x50", PoolType = "25m",
            Date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        };
        db.TrainingSessions.Add(manual);
        await db.SaveChangesAsync();
        db.TrainingResults.Add(new TrainingResult
        {
            SessionId = manual.Id, SwimmerId = s.Ben, StyleId = freestyle, Distance = "100", Gender = "male",
            TimeOriginal = "1:11.08", TimeMillisecond = 71_080, SetNo = 1, OrderNo = 2, IntervalSec = 240, Intensity = "v4",
        });
        await db.SaveChangesAsync();

        // Сетка видит залитое время…
        var before = await Service(db).GetAsync(s.GroupId, Plan, isManager: true, todayLocal: Wed);
        Assert.Equal([(s.Ben, 1, 2, "1:11.08")], before!.Times.Select(t => (t.SwimmerId, t.SetNo, t.OrderNo, t.Time)));

        // …и правит ту же строку: вторая сессия и вторая строка не появляются.
        var result = await Service(db).SaveAsync(s.GroupId, Plan, s.Ben, Input((2, "1:10.5", "backstroke", true)), s.Coach, Wed);

        Assert.Equal(0, result.Status);
        Assert.Equal(1, await db.TrainingSessions.CountAsync());
        var row = await db.TrainingResults.AsNoTracking().Include(r => r.Style).SingleAsync();
        Assert.Equal((manual.Id, "1:10.5", 70_500, "backstroke"), (row.SessionId, row.TimeOriginal, row.TimeMillisecond!.Value, row.Style!.Name));
        Assert.False(row.IsDive);                       // на спине прыжка нет (Р131)
        Assert.Equal((240, "v4"), (row.IntervalSec!.Value, row.Intensity));
    }

    [Fact]
    public async Task Save_EmptyTime_DeletesTheResult_OthersUntouched()
    {
        await using var db = CreateDb(nameof(Save_EmptyTime_DeletesTheResult_OthersUntouched));
        var s = await SeedAsync(db);
        var service = Service(db);
        Assert.Equal(0, (await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((1, "129", null, false), (2, "131", null, true)), s.Coach, Wed)).Status);
        Assert.Equal(0, (await service.SaveAsync(s.GroupId, Plan, s.Ben, Input((1, "120", null, false)), s.Coach, Wed)).Status);

        var result = await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((1, " ", null, false)), s.Coach, Wed);

        Assert.Equal(0, result.Status);
        Assert.Equal([(s.Anna, 2, "1:31"), (s.Ben, 1, "1:20")],
            (await db.TrainingResults.AsNoTracking().OrderBy(r => r.SwimmerId).ToListAsync()).Select(r => (r.SwimmerId, r.OrderNo, r.TimeOriginal)));
    }

    [Fact]
    public async Task Save_OnlyDeletions_WithoutSession_CreatesNothing()
    {
        await using var db = CreateDb(nameof(Save_OnlyDeletions_WithoutSession_CreatesNothing));
        var s = await SeedAsync(db);

        var result = await Service(db).SaveAsync(s.GroupId, Plan, s.Anna, Input((1, null, null, false)), s.Coach, Wed);

        Assert.Equal(0, result.Status);
        Assert.Empty(db.TrainingSessions);
    }

    [Fact]
    public async Task Save_AnotherSessionOfTheDay_IsNotReused()
    {
        await using var db = CreateDb(nameof(Save_AnotherSessionOfTheDay_IsNotReused));
        var s = await SeedAsync(db);
        // Утреннее занятие того же дня со своей сессией и ключом дня.
        db.TrainingSessions.Add(new TrainingSession
        {
            HubGroupId = s.GroupId, ExternalTrainingId = "20261201", StartTime = "06:00", PoolType = "25m",
            Date = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        });
        await db.SaveChangesAsync();

        Assert.Equal(0, (await Service(db).SaveAsync(s.GroupId, Plan, s.Anna, Input((1, "129", null, false)), s.Coach, Wed)).Status);

        var evening = await db.TrainingSessions.AsNoTracking().SingleAsync(x => x.StartTime == "20:00");
        Assert.Equal("20261201-2000", evening.ExternalTrainingId);
        Assert.Equal(evening.Id, (await db.TrainingResults.AsNoTracking().SingleAsync()).SessionId);
    }

    [Fact]
    public async Task Save_Refusals()
    {
        await using var db = CreateDb(nameof(Save_Refusals));
        var s = await SeedAsync(db);
        var service = Service(db);

        // Занятие ещё впереди (сегодня — понедельник 30.11).
        var future = await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((1, "129", null, false)), s.Coach, Tue.AddDays(-1));
        Assert.Equal((400, RaceTimesRules.FutureMessage), (future.Status, future.Error));

        // Пловец на обычной дорожке; пловца нет в плане.
        Assert.Equal(400, (await service.SaveAsync(s.GroupId, Plan, s.Eli, Input((1, "129", null, false)), s.Coach, Wed)).Status);
        Assert.Equal(400, (await service.SaveAsync(s.GroupId, Plan, 999_999, Input((1, "129", null, false)), s.Coach, Wed)).Status);

        // Нет такого старта, не время, неизвестный стиль, старт дважды, пустой запрос.
        Assert.Equal(400, (await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((5, "129", null, false)), s.Coach, Wed)).Status);
        Assert.Equal(400, (await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((1, "75", null, false)), s.Coach, Wed)).Status);
        Assert.Equal(400, (await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((1, "129", "free_relay", false)), s.Coach, Wed)).Status);
        Assert.Equal(400, (await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((1, "129", null, false), (1, "130", null, false)), s.Coach, Wed)).Status);
        Assert.Equal(400, (await service.SaveAsync(s.GroupId, Plan, s.Anna, Input(), s.Coach, Wed)).Status);

        // У занятия нет плана — 404.
        var noPlan = LanePlanKey.Session(Tue.AddDays(7), "20:00");
        Assert.Equal(404, (await service.SaveAsync(s.GroupId, noPlan, s.Anna, Input((1, "129", null, false)), s.Coach, Tue.AddDays(8))).Status);

        // Ни один отказ ничего не записал.
        Assert.Empty(db.TrainingSessions);
        Assert.Empty(db.TrainingResults);
    }

    [Fact]
    public async Task Save_NoTimedSet_Refused()
    {
        await using var db = CreateDb(nameof(Save_NoTimedSet_Refused));
        var s = await SeedAsync(db, timed: false);

        var result = await Service(db).SaveAsync(s.GroupId, Plan, s.Anna, Input((1, "129", null, false)), s.Coach, Wed);

        Assert.Equal((400, RaceTimesRules.NoStartsMessage), (result.Status, result.Error));
    }

    [Fact]
    public async Task Get_Member_SeesTimesOnlyOfPublishedPlan_AndCannotEnter()
    {
        await using var db = CreateDb(nameof(Get_Member_SeesTimesOnlyOfPublishedPlan_AndCannotEnter));
        var s = await SeedAsync(db);
        var service = Service(db);
        Assert.Equal(0, (await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((1, "129", null, true)), s.Coach, Wed)).Status);

        // Черновик — участнику плана нет.
        Assert.Null(await service.GetAsync(s.GroupId, Plan, isManager: false, todayLocal: Wed));

        Assert.True(await new LanePlanService(db).SetStatusAsync(s.GroupId, Plan, LanePlanStatus.Published, s.Coach));
        var times = await service.GetAsync(s.GroupId, Plan, isManager: false, todayLocal: Wed);

        Assert.False(times!.CanEnter);
        Assert.Null(times.Blocked);
        var time = Assert.Single(times.Times);
        Assert.Equal((s.Anna, "1:29", 89_000, "freestyle", true), (time.SwimmerId, time.Time, time.TimeMs!.Value, time.Style, time.Dive));
    }

    [Fact]
    public async Task Get_FutureSession_ManagerSeesWhyEntryIsClosed()
    {
        await using var db = CreateDb(nameof(Get_FutureSession_ManagerSeesWhyEntryIsClosed));
        var s = await SeedAsync(db);

        var times = await Service(db).GetAsync(s.GroupId, Plan, isManager: true, todayLocal: Tue.AddDays(-1));

        Assert.False(times!.CanEnter);
        Assert.Equal(RaceTimesRules.FutureMessage, times.Blocked);
        Assert.Equal(4, times.Starts.Count);
    }

    [Fact]
    public async Task Get_IgnoresRepeatsOutsideTheStarts()
    {
        await using var db = CreateDb(nameof(Get_IgnoresRepeatsOutsideTheStarts));
        var s = await SeedAsync(db);
        var service = Service(db);
        Assert.Equal(0, (await service.SaveAsync(s.GroupId, Plan, s.Anna, Input((4, "39", null, false)), s.Coach, Wed)).Status);
        // В той же сессии — повтор обычного сета (3.1), которого среди стартов нет.
        var session = await db.TrainingSessions.SingleAsync();
        db.TrainingResults.Add(new TrainingResult
        {
            SessionId = session.Id, SwimmerId = s.Eli, StyleId = (await db.Styles.FirstAsync()).Id, Distance = "200",
            Gender = "male", TimeOriginal = "3:05", TimeMillisecond = 185_000, SetNo = 3, OrderNo = 1,
        });
        await db.SaveChangesAsync();

        var times = await service.GetAsync(s.GroupId, Plan, isManager: true, todayLocal: Wed);

        Assert.Equal([(s.Anna, 2, 2)], times!.Times.Select(t => (t.SwimmerId, t.SetNo, t.OrderNo)));
    }
}
