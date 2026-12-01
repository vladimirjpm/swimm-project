using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Потоки занятия, этап 3 (docs/plans/trainings-coach-flow-plan.md §5.5) — сервисы на InMemory: клетка
/// сетки заплывов в плане, «Not racing» / «Race after all» (сам и тренер за пловца), «Auto-fill» без
/// отказавшихся, «Going» только на обычные дорожки и сетка в ответе занятия.
/// Ограничения Postgres (уникальность клетки, CHECK) — <see cref="RaceHeatsPgTests"/>.
/// </summary>
public class RaceHeatsServiceTests
{
    private static LanePlanKey Plan => LanePlanKey.Session(Tue, "20:00");

    private static readonly DateTime MondayNoon = new(2026, 9, 28, 12, 0, 0);
    private static readonly DateOnly Tue = new(2026, 9, 29);
    private const string TueKey = "2026-09-29-2000";

    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    /// <summary>
    /// Вторник 20:00, 4 дорожки: 1 — Fast, 2 — Slow (обычный поток), 3 и 4 — поток «заплывы», 2 заплыва.
    /// Anna (аккаунт, Fast) и Gil (без аккаунта, Fast) — последний заплыв; Ben (аккаунт, Slow) и Dan
    /// (без аккаунта, Slow) — первый; Eli (без аккаунта и уровня) — Unassigned. Все ответили «Going».
    /// </summary>
    private sealed record Seed(int GroupId, int Coach, int Anna, int Ben, int AnnaSwimmer, int BenSwimmer, int Gil, int Dan, int Eli,
        int Fast, int Slow);

    private static WorkoutDto RaceWorkout(int heats = 2) => new()
    {
        Streams =
        [
            new WorkoutStreamDto { Key = "race", Title = "Races", Kind = "race", Heats = heats, Lanes = [3, 4] },
            new WorkoutStreamDto { Key = "regular", Title = "Regular", Lanes = [1, 2] },
        ],
        Sets = [new WorkoutSetDto { Title = "Main", Lines = [new WorkoutLineDto { Reps = 4, Distance = 50 }] }],
    };

    private static async Task<Seed> SeedAsync(SwimmDbContext db, bool races = true, int? maxPerLane = null)
    {
        AppUser U(string name) => new() { Email = $"{name}@example.com", DisplayName = name, SecurityStamp = "s" };
        Swimmer S(string name) => new() { LastName = name[..1], FirstName = name, BirthYear = 1980 };
        var (coach, anna, ben) = (U("Coach"), U("Anna"), U("Ben"));
        var (annaS, benS, gil, dan, eli) = (S("Anna"), S("Ben"), S("Gil"), S("Dan"), S("Eli"));
        var schedule = new GroupTrainingSchedule { Slots = [new GroupTrainingSlot { Day = 2, Start = "20:00", End = "21:00" }] };
        var group = new HubGroup { Name = "Dolphins", Slug = "dolphins", Owner = coach, TrainingSchedule = schedule.ToJson() };
        db.AddRange(coach, anna, ben, annaS, benS, gil, dan, eli, group);
        await db.SaveChangesAsync();

        var fast = new HubGroupLevel { HubGroupId = group.Id, Rank = 1, Name = "Fast" };
        var slow = new HubGroupLevel { HubGroupId = group.Id, Rank = 2, Name = "Slow" };
        db.HubGroupLevels.AddRange(fast, slow);
        db.HubGroupUserMembers.AddRange(
            new HubGroupUserMember { HubGroupId = group.Id, UserId = anna.Id, SwimmerId = annaS.Id },
            new HubGroupUserMember { HubGroupId = group.Id, UserId = ben.Id, SwimmerId = benS.Id });
        var order = 0;
        foreach (var s in new[] { annaS, benS, gil, dan, eli })
            db.HubGroupMembers.Add(new HubGroupMember { HubGroupId = group.Id, SwimmerId = s.Id, SortOrder = ++order });
        await db.SaveChangesAsync();
        db.HubGroupSwimmerLevels.AddRange(
            new HubGroupSwimmerLevel { HubGroupId = group.Id, SwimmerId = annaS.Id, LevelId = fast.Id },
            new HubGroupSwimmerLevel { HubGroupId = group.Id, SwimmerId = gil.Id, LevelId = fast.Id },
            new HubGroupSwimmerLevel { HubGroupId = group.Id, SwimmerId = benS.Id, LevelId = slow.Id },
            new HubGroupSwimmerLevel { HubGroupId = group.Id, SwimmerId = dan.Id, LevelId = slow.Id });
        await db.SaveChangesAsync();

        var plans = new LanePlanService(db);
        var saved = await plans.SaveAsync(group.Id, Plan, new LanePlanInputDto
        {
            LaneCount = 4,
            MaxPerLane = maxPerLane,
            Lanes = [new LanePlanLaneInputDto { LaneNo = 1, LevelId = fast.Id }, new LanePlanLaneInputDto { LaneNo = 2, LevelId = slow.Id }],
            Swimmers =
            [
                new LanePlanSwimmerInputDto { SwimmerId = annaS.Id, LaneNo = 3, HeatNo = 2 },
                new LanePlanSwimmerInputDto { SwimmerId = benS.Id, LaneNo = 3, HeatNo = 1 },
                new LanePlanSwimmerInputDto { SwimmerId = gil.Id, LaneNo = 4, HeatNo = 2 },
                new LanePlanSwimmerInputDto { SwimmerId = dan.Id, LaneNo = 4, HeatNo = 1 },
                new LanePlanSwimmerInputDto { SwimmerId = eli.Id },
            ],
        }, coach.Id);
        Assert.True(saved.Success, saved.Error);
        if (races)
        {
            var (found, error) = await plans.SaveWorkoutAsync(group.Id, Plan, RaceWorkout());
            Assert.True(found && error == null, error);
        }

        var seed = new Seed(group.Id, coach.Id, anna.Id, ben.Id, annaS.Id, benS.Id, gil.Id, dan.Id, eli.Id, fast.Id, slow.Id);
        var rsvp = new TrainingRsvpService(db);
        foreach (var user in new[] { anna.Id, ben.Id })
            Assert.NotNull((await rsvp.SetAsync(group.Id, TueKey, user, false, new TrainingRsvpInputDto { Answer = "yes" }, MondayNoon)).Rsvp);
        foreach (var swimmer in new[] { gil.Id, dan.Id, eli.Id })
            Assert.NotNull((await rsvp.SetAsync(group.Id, TueKey, coach.Id, true,
                new TrainingRsvpInputDto { Answer = "yes", SwimmerId = swimmer }, MondayNoon)).Rsvp);
        return seed;
    }

    private static Task<TrainingRsvpSaveResult> RacingAsync(SwimmDbContext db, Seed s, bool racing, int? actor = null,
        int? swimmerId = null, int? userId = null) =>
        new TrainingRsvpService(db).SetRacingAsync(s.GroupId, TueKey, actor ?? s.Coach, actor == null,
            new TrainingRacingInputDto { Racing = racing, SwimmerId = swimmerId, UserId = userId }, MondayNoon);

    private static async Task<(int? LaneNo, int? HeatNo)> PlaceAsync(SwimmDbContext db, int swimmerId)
    {
        var row = await db.LanePlanSwimmers.AsNoTracking().SingleAsync(r => r.SwimmerId == swimmerId);
        return (row.LaneNo, row.HeatNo);
    }

    private static Task PublishAsync(SwimmDbContext db, Seed s) =>
        new LanePlanService(db).SetStatusAsync(s.GroupId, Plan, LanePlanStatus.Published, s.Coach);

    // ── Клетка в плане ───────────────────────────────────────────────────────

    [Fact]
    public async Task Plan_KeepsHeats_ManagerGetsStored_MemberOnlyEffective()
    {
        await using var db = CreateDb(nameof(Plan_KeepsHeats_ManagerGetsStored_MemberOnlyEffective));
        var s = await SeedAsync(db);
        await PublishAsync(db, s);
        var plans = new LanePlanService(db);

        var board = (await plans.GetAsync(s.GroupId, Plan, isManager: true))!;
        Assert.Equal([2, 1], board.Lanes[2].Swimmers.Select(x => x.HeatNo));          // порядок — как прислал редактор
        Assert.Equal([s.AnnaSwimmer, s.BenSwimmer], board.Lanes[2].Swimmers.Select(x => x.SwimmerId));
        Assert.Null(Assert.Single(board.Unassigned).HeatNo);

        // Тренер сократил число заплывов до одного: клетки второго заплыва перестали действовать.
        Assert.Null((await plans.SaveWorkoutAsync(s.GroupId, Plan, RaceWorkout(heats: 1))).Error);
        var member = (await plans.GetAsync(s.GroupId, Plan, isManager: false, s.Anna))!;
        Assert.Equal([null, 1], member.Lanes[2].Swimmers.Select(x => x.HeatNo));
        // Управляющему клетка отдаётся как сохранена — вернёт заплывы, и расстановка на месте.
        var manager = (await plans.GetAsync(s.GroupId, Plan, isManager: true))!;
        Assert.Equal([2, 1], manager.Lanes[2].Swimmers.Select(x => x.HeatNo));
    }

    [Fact]
    public async Task Plan_TwoSwimmersInOneCell_Refused()
    {
        await using var db = CreateDb(nameof(Plan_TwoSwimmersInOneCell_Refused));
        var s = await SeedAsync(db);

        var result = await new LanePlanService(db).SaveAsync(s.GroupId, Plan, new LanePlanInputDto
        {
            LaneCount = 4,
            Swimmers =
            [
                new LanePlanSwimmerInputDto { SwimmerId = s.AnnaSwimmer, LaneNo = 3, HeatNo = 2 },
                new LanePlanSwimmerInputDto { SwimmerId = s.Gil, LaneNo = 3, HeatNo = 2 },
            ],
        }, s.Coach);

        Assert.False(result.Success);
        Assert.Equal("Two swimmers are in heat 2, lane 3.", result.Error);
    }

    [Fact]
    public async Task PlanSave_WithoutHeatField_KeepsHeatsOnSameLane_ExplicitNullClears()
    {
        await using var db = CreateDb(nameof(PlanSave_WithoutHeatField_KeepsHeatsOnSameLane_ExplicitNullClears));
        var s = await SeedAsync(db);
        var plans = new LanePlanService(db);
        LanePlanSwimmerInputDto Old(int swimmerId, int? laneNo) => new() { SwimmerId = swimmerId, LaneNo = laneNo };

        // Вкладка редактора, открытая до выкладки этапа 3: пловцы без heat_no. Сетку она стирать не должна.
        var saved = await plans.SaveAsync(s.GroupId, Plan, new LanePlanInputDto
        {
            LaneCount = 4,
            Swimmers =
            [
                Old(s.AnnaSwimmer, 3),    // на той же дорожке — заплыв остаётся
                Old(s.BenSwimmer, 1),     // перенесли на другую дорожку — заплыв снят
                Old(s.Gil, null),         // в Unassigned — заплыв снят
                Old(s.Dan, 4),            // на той же дорожке
                Old(s.Eli, 4),            // пришёл из Unassigned — клетки у него и не было
            ],
        }, s.Coach);
        Assert.True(saved.Success, saved.Error);
        Assert.Equal((3, 2), await PlaceAsync(db, s.AnnaSwimmer));
        Assert.Equal((1, null), await PlaceAsync(db, s.BenSwimmer));
        Assert.Equal((null, null), await PlaceAsync(db, s.Gil));
        Assert.Equal((4, 1), await PlaceAsync(db, s.Dan));
        Assert.Equal((4, null), await PlaceAsync(db, s.Eli));

        // Нынешний редактор шлёт heat_no всегда: явный null снимает заплыв, значение — ставит.
        saved = await plans.SaveAsync(s.GroupId, Plan, new LanePlanInputDto
        {
            LaneCount = 4,
            Swimmers =
            [
                new LanePlanSwimmerInputDto { SwimmerId = s.AnnaSwimmer, LaneNo = 3, HeatNo = null },
                new LanePlanSwimmerInputDto { SwimmerId = s.Dan, LaneNo = 4, HeatNo = 2 },
            ],
        }, s.Coach);
        Assert.True(saved.Success, saved.Error);
        Assert.Equal((3, null), await PlaceAsync(db, s.AnnaSwimmer));
        Assert.Equal((4, 2), await PlaceAsync(db, s.Dan));
    }

    [Fact]
    public async Task CoachPinsOptedOutIntoCell_ClearsOptOut_PlainResaveDoesNot()
    {
        await using var db = CreateDb(nameof(CoachPinsOptedOutIntoCell_ClearsOptOut_PlainResaveDoesNot));
        var s = await SeedAsync(db);
        await PublishAsync(db, s);
        var plans = new LanePlanService(db);
        var rsvp = new TrainingRsvpService(db);
        Task<bool> OptedOutAsync(int userId) =>
            db.HubGroupTrainingRsvps.AsNoTracking().Where(r => r.UserId == userId).Select(r => r.RaceOptOut).SingleAsync();
        LanePlanInputDto Grid(bool annaPinned, bool benInCell) => new()
        {
            LaneCount = 4,
            Lanes = [new LanePlanLaneInputDto { LaneNo = 1, LevelId = s.Fast }, new LanePlanLaneInputDto { LaneNo = 2, LevelId = s.Slow }],
            Swimmers =
            [
                new LanePlanSwimmerInputDto { SwimmerId = s.AnnaSwimmer, LaneNo = 3, HeatNo = 2, Pinned = annaPinned },
                new LanePlanSwimmerInputDto { SwimmerId = s.BenSwimmer, LaneNo = benInCell ? 3 : 2, HeatNo = benInCell ? 1 : null },
                new LanePlanSwimmerInputDto { SwimmerId = s.Gil, LaneNo = 4, HeatNo = 2 },
                new LanePlanSwimmerInputDto { SwimmerId = s.Dan, LaneNo = 4, HeatNo = 1 },
                new LanePlanSwimmerInputDto { SwimmerId = s.Eli },
            ],
        };

        // Anna и Ben отказались сами — оба на обычных дорожках.
        await RacingAsync(db, s, racing: false, actor: s.Anna);
        await RacingAsync(db, s, racing: false, actor: s.Ben);
        Assert.Equal((1, null), await PlaceAsync(db, s.AnnaSwimmer));

        // Редактор тренера с прежней расстановкой досохранил её (никого не закрепляя): клетки вернулись,
        // но чужой отказ это не отменяет.
        Assert.True((await plans.SaveAsync(s.GroupId, Plan, Grid(annaPinned: false, benInCell: true), s.Coach)).Success);
        Assert.Equal((3, 2), await PlaceAsync(db, s.AnnaSwimmer));
        Assert.True(await OptedOutAsync(s.Anna));
        Assert.True(await OptedOutAsync(s.Ben));

        // Участница снова жмёт «Not racing»: признак уже стоит, но из клетки она всё равно уходит.
        var again = (await RacingAsync(db, s, racing: false, actor: s.Anna)).Rsvp!;
        Assert.Equal((3, 2), (again.LaneChange!.Before.LaneNo, again.LaneChange.Before.HeatNo));
        Assert.Equal((1, null), await PlaceAsync(db, s.AnnaSwimmer));

        // Тренер ставит её в клетку руками (закрепляя): она плывёт — отказ снят; Ben на обычной дорожке — нет.
        Assert.True((await plans.SaveAsync(s.GroupId, Plan, Grid(annaPinned: true, benInCell: false), s.Coach)).Success);
        Assert.False(await OptedOutAsync(s.Anna));
        Assert.True(await OptedOutAsync(s.Ben));
        var dto = (await rsvp.GetAsync(s.GroupId, TueKey, s.Anna, false, MondayNoon))!;
        Assert.False(dto.Mine!.RaceOptOut);
        Assert.Contains(Assert.Single(dto.LaneView!.Races!).Cells, c => c.IsMe);

        // Тренер отметил её «Not racing» (сервер увёл её на дорожку 1), а потом снова поставил руками в
        // ту же клетку: для неё клетка опять новая — отказ снова снят.
        await RacingAsync(db, s, racing: false, actor: null, userId: s.Anna);
        Assert.True(await OptedOutAsync(s.Anna));
        Assert.True((await plans.SaveAsync(s.GroupId, Plan, Grid(annaPinned: true, benInCell: false), s.Coach)).Success);
        Assert.False(await OptedOutAsync(s.Anna));
    }

    [Fact]
    public async Task HasRaces_FollowsLaneCount_ManagerSeesDraft()
    {
        await using var db = CreateDb(nameof(HasRaces_FollowsLaneCount_ManagerSeesDraft));
        var s = await SeedAsync(db);
        var rsvp = new TrainingRsvpService(db);

        // Черновик: тренеру заплывы видны, участнику — нет.
        Assert.True((await rsvp.GetAsync(s.GroupId, TueKey, s.Coach, true, MondayNoon))!.HasRaces);
        Assert.False((await rsvp.GetAsync(s.GroupId, TueKey, s.Anna, false, MondayNoon))!.HasRaces);

        // Дорожек стало две: дорожки потока заплывов (3, 4) убраны — заплывов у занятия нет.
        var saved = await new LanePlanService(db).SaveAsync(s.GroupId, Plan, new LanePlanInputDto
        {
            LaneCount = 2,
            Swimmers = [new LanePlanSwimmerInputDto { SwimmerId = s.AnnaSwimmer, LaneNo = 1, HeatNo = null }],
        }, s.Coach);
        Assert.True(saved.Success, saved.Error);
        await PublishAsync(db, s);

        Assert.False((await rsvp.GetAsync(s.GroupId, TueKey, s.Coach, true, MondayNoon))!.HasRaces);
        Assert.False((await rsvp.GetAsync(s.GroupId, TueKey, s.Anna, false, MondayNoon))!.HasRaces);
        Assert.Equal("This training has no races.", (await RacingAsync(db, s, racing: false, actor: s.Anna)).Error);
    }

    // ── «Not racing» ─────────────────────────────────────────────────────────

    [Fact]
    public async Task NotRacing_Self_MovesToRegularLaneOfOwnLevel_StaysGoing_RaceAfterAllKeepsPlace()
    {
        await using var db = CreateDb(nameof(NotRacing_Self_MovesToRegularLaneOfOwnLevel_StaysGoing_RaceAfterAllKeepsPlace));
        var s = await SeedAsync(db);
        await PublishAsync(db, s);

        var dto = (await RacingAsync(db, s, racing: false, actor: s.Anna)).Rsvp!;

        // Из клетки «заплыв 2 · дорожка 3» — на дорожку 1 (Fast, обычный поток); ответ — по-прежнему «Going».
        Assert.Equal((3, 2), (dto.LaneChange!.Before.LaneNo, dto.LaneChange.Before.HeatNo));
        Assert.Equal((1, null), (dto.LaneChange.After.LaneNo, dto.LaneChange.After.HeatNo));
        Assert.Equal((1, null), await PlaceAsync(db, s.AnnaSwimmer));
        Assert.Equal("yes", dto.Mine!.Answer);
        Assert.True(dto.Mine.RaceOptOut);
        Assert.Equal(5, dto.Yes);
        // Лента «Since publishing»: тренер видит отказ и переезд.
        var notRacing = await db.LanePlanEvents.AsNoTracking().SingleAsync(e => e.Kind == LanePlanEventKind.NotRacing);
        Assert.Equal((s.AnnaSwimmer, 3, 1, false), (notRacing.SwimmerId, notRacing.FromLane, notRacing.ToLane, notRacing.ByCoach));
        // Её клетки в сетке больше нет.
        Assert.DoesNotContain(Assert.Single(dto.LaneView!.Races!).Cells, c => c.IsMe);

        // Повтор ничего не двигает.
        Assert.Null((await RacingAsync(db, s, racing: false, actor: s.Anna)).Rsvp!.LaneChange);

        // «Race after all»: снова участница заплывов, место то же — клетку даст тренер или Auto-fill.
        var back = (await RacingAsync(db, s, racing: true, actor: s.Anna)).Rsvp!;
        Assert.Null(back.LaneChange);
        Assert.False(back.Mine!.RaceOptOut);
        Assert.Equal((1, null), await PlaceAsync(db, s.AnnaSwimmer));
        var racing = await db.LanePlanEvents.AsNoTracking().SingleAsync(e => e.Kind == LanePlanEventKind.Racing);
        Assert.Equal((s.AnnaSwimmer, 1, 1), (racing.SwimmerId, racing.FromLane, racing.ToLane));

        // Передумала ещё раз: уже стоит на обычной дорожке — места не меняет, но тренер это видит в ленте
        // (иначе последней строкой осталось бы «хочет в заплывы»).
        Assert.Null((await RacingAsync(db, s, racing: false, actor: s.Anna)).Rsvp!.LaneChange);
        var kinds = await db.LanePlanEvents.AsNoTracking().OrderBy(e => e.Id).Select(e => e.Kind).ToListAsync();
        Assert.Equal(["published", "not_racing", "racing", "not_racing"], kinds);
        var last = await db.LanePlanEvents.AsNoTracking().OrderBy(e => e.Id).LastAsync();
        Assert.Equal((1, 1), (last.FromLane, last.ToLane));
    }

    [Fact]
    public async Task NotRacing_ByCoachForSwimmerWithoutAccount_MemberCannotForOthers()
    {
        await using var db = CreateDb(nameof(NotRacing_ByCoachForSwimmerWithoutAccount_MemberCannotForOthers));
        var s = await SeedAsync(db);

        // Тренер за Dan (Slow, без аккаунта) — на дорожку 2; план при этом черновик.
        var dto = (await RacingAsync(db, s, racing: false, swimmerId: s.Dan)).Rsvp!;
        Assert.Equal((2, null), await PlaceAsync(db, s.Dan));
        Assert.True(dto.People!.Single(p => p.SwimmerId == s.Dan).RaceOptOut);
        Assert.False(dto.People!.Single(p => p.SwimmerId == s.Gil).RaceOptOut);
        Assert.Empty(await db.LanePlanEvents.ToListAsync());      // черновик ленты не ведёт

        // Тренер за аккаунт Ben — флаг на его ответе, пловец Ben переезжает.
        await RacingAsync(db, s, racing: false, userId: s.Ben);
        Assert.Equal((2, null), await PlaceAsync(db, s.BenSwimmer));

        // Участник за другого — нельзя.
        Assert.Equal(403, (await RacingAsync(db, s, racing: false, actor: s.Anna, swimmerId: s.Gil)).Status);
        Assert.Equal(403, (await RacingAsync(db, s, racing: false, actor: s.Anna, userId: s.Ben)).Status);
    }

    [Fact]
    public async Task NotRacing_NeedsGoingAnswer_AndRaces()
    {
        await using var db = CreateDb(nameof(NotRacing_NeedsGoingAnswer_AndRaces));
        var s = await SeedAsync(db);
        var rsvp = new TrainingRsvpService(db);

        // Участник черновика не видит — для него заплывов ещё нет; тренеру можно.
        Assert.Equal("This training has no races.", (await RacingAsync(db, s, racing: false, actor: s.Ben)).Error);
        Assert.NotNull((await RacingAsync(db, s, racing: false, userId: s.Ben)).Rsvp);

        // «Can't come» — заплывы не про него.
        await PublishAsync(db, s);
        await rsvp.SetAsync(s.GroupId, TueKey, s.Anna, false, new TrainingRsvpInputDto { Answer = "no" }, MondayNoon);
        var refused = await RacingAsync(db, s, racing: false, actor: s.Anna);
        Assert.Equal(400, refused.Status);
        Assert.Contains("Going", refused.Error);

        await using var plain = CreateDb(nameof(NotRacing_NeedsGoingAnswer_AndRaces) + "-plain");
        var p = await SeedAsync(plain, races: false);
        Assert.Equal("This training has no races.", (await RacingAsync(plain, p, racing: false, swimmerId: p.Dan)).Error);
        Assert.False((await new TrainingRsvpService(plain).GetAsync(p.GroupId, TueKey, p.Coach, true, MondayNoon))!.HasRaces);
    }

    // ── «Going» и «Needs you» у занятия с заплывами ──────────────────────────

    [Fact]
    public async Task Going_WithRaces_PlacesOnRegularLanesOnly()
    {
        await using var db = CreateDb(nameof(Going_WithRaces_PlacesOnRegularLanesOnly));
        var s = await SeedAsync(db);
        var rsvp = new TrainingRsvpService(db);

        // Dan: «Can't come» (клетка освободилась), потом снова «Going» — на обычную дорожку 2, не в клетку.
        await rsvp.SetAsync(s.GroupId, TueKey, s.Coach, true, new TrainingRsvpInputDto { Answer = "no", SwimmerId = s.Dan }, MondayNoon);
        Assert.False(await db.LanePlanSwimmers.AnyAsync(r => r.SwimmerId == s.Dan));
        var dto = (await rsvp.SetAsync(s.GroupId, TueKey, s.Coach, true, new TrainingRsvpInputDto { Answer = "yes", SwimmerId = s.Dan }, MondayNoon)).Rsvp!;

        Assert.Equal(2, dto.LaneChange!.After.LaneNo);
        Assert.Equal((2, null), await PlaceAsync(db, s.Dan));
    }

    [Fact]
    public async Task NeedsYou_RaceLanes_AreNotOverTheLimit()
    {
        await using var db = CreateDb(nameof(NeedsYou_RaceLanes_AreNotOverTheLimit));
        var s = await SeedAsync(db, maxPerLane: 1);

        var dto = (await new TrainingRsvpService(db).GetAsync(s.GroupId, TueKey, s.Coach, true, MondayNoon))!;

        // На дорожках 3 и 4 по двое, но это два заплыва, а не двое в воде сразу.
        Assert.Empty(dto.Needs!.OverLanes);
        Assert.True(dto.HasRaces);
    }

    // ── «Auto-fill» ──────────────────────────────────────────────────────────

    [Fact]
    public async Task AutoHeats_SkipsOptedOut_FastInLastHeat_NothingSaved()
    {
        await using var db = CreateDb(nameof(AutoHeats_SkipsOptedOut_FastInLastHeat_NothingSaved));
        var s = await SeedAsync(db);
        await RacingAsync(db, s, racing: false, actor: null, userId: s.Anna);
        var before = await db.LanePlanSwimmers.AsNoTracking().OrderBy(r => r.SwimmerId).Select(r => new { r.SwimmerId, r.LaneNo, r.HeatNo }).ToListAsync();

        var (result, error) = await new LanePlanService(db).AutoHeatsAsync(s.GroupId, Plan, new LanePlanAutoHeatsInputDto
        {
            Lanes = [3, 4],
            Heats = 2,
            SwimmerIds = [s.Eli, s.Dan, s.BenSwimmer, s.Gil, s.AnnaSwimmer],
        });

        Assert.Null(error);
        Assert.Equal([s.AnnaSwimmer], result!.OptedOut);
        // Gil (Fast) — последний заплыв; Ben и Dan (Slow, по порядку состава) — следом; Eli без уровня — в конце.
        Assert.Equal(
            [(s.Gil, 3, 2), (s.BenSwimmer, 4, 2), (s.Dan, 3, 1), (s.Eli, 4, 1)],
            result.Cells.Select(c => (c.SwimmerId, c.LaneNo, c.HeatNo)));
        Assert.Empty(result.LeftOut);
        Assert.Equal(before, await db.LanePlanSwimmers.AsNoTracking().OrderBy(r => r.SwimmerId).Select(r => new { r.SwimmerId, r.LaneNo, r.HeatNo }).ToListAsync());
    }

    [Fact]
    public async Task AutoHeats_BadInput_Refused()
    {
        await using var db = CreateDb(nameof(AutoHeats_BadInput_Refused));
        var s = await SeedAsync(db);
        var plans = new LanePlanService(db);

        Assert.Equal("The races stream has no lanes yet.",
            (await plans.AutoHeatsAsync(s.GroupId, Plan, new LanePlanAutoHeatsInputDto { Heats = 2 })).Error);
        Assert.Equal("Heats: from 1 to 20.",
            (await plans.AutoHeatsAsync(s.GroupId, Plan, new LanePlanAutoHeatsInputDto { Lanes = [3], Heats = 0 })).Error);
        Assert.Equal("Lanes: from 1 to 12.",
            (await plans.AutoHeatsAsync(s.GroupId, Plan, new LanePlanAutoHeatsInputDto { Lanes = [13], Heats = 2 })).Error);
    }

    // ── Вид участника ────────────────────────────────────────────────────────

    [Fact]
    public async Task Member_SeesRacesGrid_OnlyWhenPublished_OwnCellAndRaceStream()
    {
        await using var db = CreateDb(nameof(Member_SeesRacesGrid_OnlyWhenPublished_OwnCellAndRaceStream));
        var s = await SeedAsync(db);
        var rsvp = new TrainingRsvpService(db);

        // Черновик: вида по плану нет — сетки и признака заплывов у участника нет.
        var draft = (await rsvp.GetAsync(s.GroupId, TueKey, s.Anna, false, MondayNoon))!;
        Assert.Null(draft.LaneView?.Races);
        Assert.False(draft.HasRaces);

        await PublishAsync(db, s);
        var dto = (await rsvp.GetAsync(s.GroupId, TueKey, s.Anna, false, MondayNoon))!;

        Assert.True(dto.HasRaces);
        var race = Assert.Single(dto.LaneView!.Races!);
        Assert.Equal(("Races", 2), (race.Title, race.Heats));
        Assert.Equal([3, 4], race.Lanes);
        Assert.Equal(4, race.Cells.Count);
        var mine = race.Cells.Single(c => c.IsMe);
        Assert.Equal((2, 3, s.AnnaSwimmer), (mine.HeatNo, mine.LaneNo, mine.SwimmerId));
        // Своя дорожка — потока «заплывы».
        var lane = dto.LaneView.Lanes.Single(l => l.People.Any(p => p.IsMe));
        Assert.Equal((3, "race"), (lane.LaneNo, lane.Stream!.Kind));
    }
}
