using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Xunit;
using static Swimm.Application.Mapping.LanePlanPlacement;

namespace Swimm.Tests;

/// <summary>
/// Потоки занятия, этап 3 (docs/plans/trainings-coach-flow-plan.md §5.5) — чистые правила без БД:
/// вид потока «заплывы» в документе workout, клетка в плане дорожек, раскладка «Auto-fill»
/// (<see cref="HeatAllocation"/>), постановка отказавшегося на обычную дорожку
/// (<see cref="LanePlanPlacement.ForNotRacing"/>) и сетка заплывов в виде участника.
/// </summary>
public class RaceHeatsRulesTests
{
    // ── Поток вида «заплывы» в workout ───────────────────────────────────────

    private static WorkoutDto WithStreams(params WorkoutStreamDto[] streams) => new()
    {
        Streams = [.. streams],
        Sets = [new WorkoutSetDto { Title = "Races", Lines = [new WorkoutLineDto { Reps = 1, Distance = 50 }] }],
    };

    private static WorkoutStreamDto Race(int heats, params int[] lanes) =>
        new() { Key = "race", Title = "תחרויות", Kind = "race", Heats = heats, Lanes = [.. lanes] };

    private static WorkoutStreamDto Regular(params int[] lanes) => new() { Key = "regular", Lanes = [.. lanes] };

    [Fact]
    public void Normalize_RaceStream_KeepsKindAndHeats_RegularDropsHeats()
    {
        var regular = Regular(1, 2);
        regular.Heats = 4;                                   // у обычного потока число заплывов не хранится
        var (workout, error) = WorkoutRules.Normalize(WithStreams(Race(3, 5, 3, 4), regular));

        Assert.Null(error);
        Assert.Equal("race", workout!.Streams![0].Kind);
        Assert.Equal(3, workout.Streams[0].Heats);
        Assert.Equal([3, 4, 5], workout.Streams[0].Lanes);
        Assert.Null(workout.Streams[1].Kind);
        Assert.Null(workout.Streams[1].Heats);

        // Через хранение: вид и число заплывов переживают JSON; у обычного потока полей нет вовсе.
        var json = WorkoutRules.Serialize(workout);
        Assert.Contains("\"kind\":\"race\"", json);
        Assert.Equal(1, json.Split("\"heats\"").Length - 1);
        Assert.Equal(3, WorkoutRules.Parse(json)!.Streams![0].Heats);
    }

    [Fact]
    public void Normalize_StreamsWithoutSets_IsNotAnEmptyDocument()
    {
        // Тренер пометил поток заплывами, а сеты допишет позже: сетка заплывов уже должна работать.
        var (workout, error) = WorkoutRules.Normalize(new WorkoutDto { Streams = [Race(3, 3, 4)] });

        Assert.Null(error);
        Assert.Equal(3, Assert.Single(workout!.Streams!).Heats);
        Assert.Empty(workout.Sets);
        // Ни заметки, ни сетов, ни потоков — по-прежнему «workout нет».
        Assert.Null(WorkoutRules.Normalize(new WorkoutDto { Streams = [] }).Workout);
    }

    [Theory]
    [InlineData("sprint", 3, "unknown kind")]
    [InlineData("race", 0, "heats from 1 to 20")]
    [InlineData("race", 21, "heats from 1 to 20")]
    [InlineData("race", null, "heats from 1 to 20")]
    public void Normalize_BadRaceStream_Refused(string kind, int? heats, string expected)
    {
        var stream = new WorkoutStreamDto { Key = "race", Kind = kind, Heats = heats, Lanes = [3] };
        var (workout, error) = WorkoutRules.Normalize(WithStreams(stream));

        Assert.Null(workout);
        Assert.Contains(expected, error);
    }

    [Fact]
    public void HasRaces_OnlyRaceLanesWithinThePlan()
    {
        var workout = WithStreams(Race(3, 5, 6), Regular(1, 2));

        Assert.True(WorkoutRules.HasRaces(workout, 6));
        Assert.True(WorkoutRules.HasRaces(workout, 5));
        // Дорожек стало четыре: обе дорожки потока заплывов убраны — сетки быть не может.
        Assert.False(WorkoutRules.HasRaces(workout, 4));
        Assert.False(WorkoutRules.HasRaces(WithStreams(Regular(1, 2)), 6));
        Assert.False(WorkoutRules.HasRaces(WithStreams(Race(3)), 6));    // поток без дорожек
        Assert.False(WorkoutRules.HasRaces(null, 6));
    }

    [Fact]
    public void EffectiveHeat_OnlyOnRaceLane_WithinHeats()
    {
        var workout = WithStreams(Race(3, 3, 4), Regular(1, 2));

        Assert.Equal(2, WorkoutRules.EffectiveHeat(workout, 3, 2));
        Assert.Null(WorkoutRules.EffectiveHeat(workout, 3, 4));     // заплывов всего три
        Assert.Null(WorkoutRules.EffectiveHeat(workout, 1, 2));     // обычный поток
        Assert.Null(WorkoutRules.EffectiveHeat(workout, 8, 1));     // дорожка ни в одном потоке
        Assert.Null(WorkoutRules.EffectiveHeat(workout, null, 1));
        Assert.Null(WorkoutRules.EffectiveHeat(workout, 3, null));
        Assert.Null(WorkoutRules.EffectiveHeat(null, 3, 1));        // workout нет — планы до этапа 3
        Assert.True(WorkoutRules.IsRaceLane(workout, 4));
        Assert.False(WorkoutRules.IsRaceLane(workout, 2));
    }

    // ── Клетка в плане дорожек ───────────────────────────────────────────────

    private static LanePlanInputDto PlanInput(params LanePlanSwimmerInputDto[] swimmers) =>
        new() { LaneCount = 4, Swimmers = [.. swimmers] };

    [Fact]
    public void PlanNormalize_KeepsHeat_OnLaneOnly()
    {
        var (plan, error) = LanePlanRules.Normalize(PlanInput(
            new() { SwimmerId = 1, LaneNo = 3, HeatNo = 2 },
            new() { SwimmerId = 2, LaneNo = 3, HeatNo = 1 },
            new() { SwimmerId = 3, LaneNo = null, HeatNo = 2 },      // Unassigned — клетки нет
            new() { SwimmerId = 4, LaneNo = 1 }));

        Assert.Null(error);
        Assert.Equal([2, 1, null, null], plan!.Swimmers.Select(s => s.HeatNo));
    }

    [Fact]
    public void PlanInput_TellsMissingHeatFieldFromExplicitNull()
    {
        // Редактор до этапа 3 поля heat_no не шлёт вовсе; новый шлёт его всегда, пустую клетку — null.
        const string old = """{"lane_count":4,"swimmers":[{"swimmer_id":1,"lane_no":3},{"swimmer_id":2,"lane_no":null}]}""";
        const string current = """{"lane_count":4,"swimmers":[{"swimmer_id":1,"lane_no":3,"heat_no":null},{"swimmer_id":2,"lane_no":3,"heat_no":2}]}""";

        var oldPlan = LanePlanRules.Normalize(System.Text.Json.JsonSerializer.Deserialize<LanePlanInputDto>(old)).Plan!;
        var newPlan = LanePlanRules.Normalize(System.Text.Json.JsonSerializer.Deserialize<LanePlanInputDto>(current)).Plan!;

        Assert.False(oldPlan.HeatsSent);
        Assert.True(newPlan.HeatsSent);
        Assert.Equal([null, 2], newPlan.Swimmers.Select(s => s.HeatNo));
        // В ответ служебный признак не попадает.
        Assert.DoesNotContain("HeatNoSet", System.Text.Json.JsonSerializer.Serialize(new LanePlanSwimmerInputDto { SwimmerId = 1, HeatNo = 2 }));
    }

    [Fact]
    public void PlanNormalize_TwoSwimmersInOneCell_Refused()
    {
        var (plan, error) = LanePlanRules.Normalize(PlanInput(
            new() { SwimmerId = 1, LaneNo = 3, HeatNo = 2 },
            new() { SwimmerId = 2, LaneNo = 3, HeatNo = 2 }));

        Assert.Null(plan);
        Assert.Equal("Two swimmers are in heat 2, lane 3.", error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public void PlanNormalize_HeatOutOfRange_Refused(int heat)
    {
        var (plan, error) = LanePlanRules.Normalize(PlanInput(new LanePlanSwimmerInputDto { SwimmerId = 1, LaneNo = 3, HeatNo = heat }));

        Assert.Null(plan);
        Assert.Equal("Heats: from 1 to 20.", error);
    }

    // ── «Auto-fill» ──────────────────────────────────────────────────────────

    private static HeatAllocation.Racer R(int id, int? rank, int? sub = null) => new(id, rank, sub, id);

    private static string Show(HeatAllocation.Result result) =>
        string.Join(" ", result.Cells.OrderByDescending(c => c.HeatNo).ThenBy(c => c.LaneNo)
            .Select(c => $"h{c.HeatNo}l{c.LaneNo}:{c.SwimmerId}"));

    [Fact]
    public void CenterOut_MiddleFirst_TieLowerLane()
    {
        Assert.Equal([5, 4, 6, 3, 7], HeatAllocation.CenterOut([3, 4, 5, 6, 7]));
        Assert.Equal([4, 5, 3, 6, 2, 7, 1, 8], HeatAllocation.CenterOut([1, 2, 3, 4, 5, 6, 7, 8]));
        Assert.Equal([2, 1, 8], HeatAllocation.CenterOut([8, 1, 2, 2]));   // не подряд идущие — по месту в списке
    }

    [Fact]
    public void Fill_FastestInLastHeat_FirstHeatIsThePartialOne()
    {
        // 7 человек, 3 дорожки, 3 заплыва: уровень 1 (трое) — последний заплыв, первый — неполный.
        HeatAllocation.Racer[] racers =
            [R(1, 2), R(2, 1), R(3, 3), R(4, 1), R(5, 2), R(6, 1), R(7, 3)];
        var result = HeatAllocation.Fill([3, 4, 5], 3, racers);

        // В заплыве быстрейший — на средней дорожке (4), дальше 3, потом 5.
        Assert.Equal("h3l3:4 h3l4:2 h3l5:6 h2l3:5 h2l4:1 h2l5:3 h1l4:7", Show(result));
        Assert.Empty(result.LeftOut);
    }

    [Fact]
    public void Fill_OrderIsLevelThenSubLevel_NoLevelLast_NoSubLevelAfterItsLevel()
    {
        HeatAllocation.Racer[] racers = [R(1, null), R(2, 2), R(3, 1, 2), R(4, 1), R(5, 1, 1)];
        var result = HeatAllocation.Fill([1], 5, racers);

        // Одна дорожка — порядок заплывов и есть порядок силы: 5 (ур.1/под.1), 3 (1/2), 4 (1/—), 2, 1.
        Assert.Equal("h5l1:5 h4l1:3 h3l1:4 h2l1:2 h1l1:1", Show(result));
    }

    [Fact]
    public void Fill_NotEnoughCells_SlowestLeftOut()
    {
        var result = HeatAllocation.Fill([3, 4], 1, [R(1, 3), R(2, 1), R(3, 2), R(4, null)]);

        Assert.Equal("h1l3:2 h1l4:3", Show(result));
        Assert.Equal([1, 4], result.LeftOut);
    }

    [Fact]
    public void Fill_PinnedStay_TheirCellsAreTaken_PinnedOutsideGridIgnored()
    {
        HeatAllocation.Cell[] pinned =
        [
            new(9, 4, 2),     // слабый, но тренер поставил в середину последнего заплыва — стоит
            new(8, 7, 1),     // дорожки 7 в потоке нет — не закрепление, раскладывается как все
            new(7, 3, 5),     // заплыва 5 нет — тоже
        ];
        var result = HeatAllocation.Fill([3, 4, 5], 2,
            [R(1, 1), R(2, 1), R(3, 2), R(7, 3), R(8, 3), R(9, 3)], pinned);

        // Клетка h2l4 занята закреплённым: быстрейшему — следующая от середины (3), затем 5.
        Assert.Equal("h2l3:1 h2l5:2 h1l3:7 h1l4:3 h1l5:8", Show(result));
        Assert.DoesNotContain(result.Cells, c => c.SwimmerId == 9);
        Assert.Empty(result.LeftOut);
    }

    // ── «Not racing»: дорожка обычного потока ────────────────────────────────

    private const int Fast = 1, Mid = 2, Slow = 3;

    private static readonly List<LaneAllocation.Level> Levels = [new(Fast, 1), new(Mid, 2), new(Slow, 3)];

    private static List<Lane> Lanes(params int?[] levels) => levels.Select((l, i) => new Lane(i + 1, l)).ToList();

    private static readonly HashSet<int> RegularLanes = [1, 2, 6];

    [Fact]
    public void ForGoing_WithAllowedLanes_NeverPicksRaceLane()
    {
        // Дорожки 3–5 — заплывы; на дорожке 4 стоит пловец уровня Mid, но это клетка сетки.
        var lanes = Lanes(Fast, Slow, null, null, null, Slow);
        Occupant[] on = [new(1, 4, Mid)];

        Assert.Equal(new Target(null, false), ForGoing(6, lanes, on, Levels, 100, Mid, null, null, RegularLanes));
        Assert.Equal(new Target(4, false), ForGoing(6, lanes, on, Levels, 100, Mid, null, null));   // без ограничения — как раньше
    }

    [Fact]
    public void ForNotRacing_OwnLevelLane_FewestPeople()
    {
        var lanes = Lanes(Fast, Mid, null, null, null, Mid);
        Occupant[] on = [new(1, 2, Mid), new(2, 4, Mid)];

        Assert.Equal(new Target(6, false), ForNotRacing(6, lanes, on, Levels, 100, Mid, null, null, RegularLanes));
    }

    [Fact]
    public void ForNotRacing_NoLaneOfLevel_NearestByRank_TieWeaker_LeadsOnWeakerLane()
    {
        // Обычные дорожки: Fast (1) и Slow (2, 6). Mid — посередине: при равенстве идёт к более слабым и ведёт.
        var lanes = Lanes(Fast, Slow, null, null, null, Slow);
        Occupant[] on = [new(1, 2, Slow)];

        Assert.Equal(new Target(6, true), ForNotRacing(6, lanes, on, Levels, 100, Mid, null, null, RegularLanes));
        // Slow-пловцу на своей дорожке вести незачем; Fast идёт на свою.
        Assert.Equal(new Target(1, false), ForNotRacing(6, lanes, on, Levels, 100, Fast, null, null, RegularLanes));
    }

    [Fact]
    public void ForNotRacing_NoLevelOrLanesWithoutLevel_FreestRegularLane()
    {
        var unlabelled = Lanes(null, null, null, null, null, null);
        Occupant[] on = [new(1, 1, Fast), new(2, 4, Mid)];

        // Дорожка 2 пустая; дорожка 4 — заплывы, не считается.
        Assert.Equal(new Target(2, false), ForNotRacing(6, unlabelled, on, Levels, 100, Mid, null, null, RegularLanes));
        // У человека уровня нет, а у дорожек есть — тоже самая свободная обычная.
        Assert.Equal(new Target(2, false), ForNotRacing(6, Lanes(Fast, Slow, null, null, null, Slow), on, Levels, 100, null, null, null, RegularLanes));
    }

    [Fact]
    public void ForNotRacing_NoRegularLanes_Unassigned()
    {
        var lanes = Lanes(null, null, null);
        Assert.Equal(new Target(null, false), ForNotRacing(3, lanes, [], Levels, 100, Mid, null, null, new HashSet<int>()));
        // Обычная дорожка есть, но она сверх числа дорожек плана.
        Assert.Equal(new Target(null, false), ForNotRacing(3, lanes, [], Levels, 100, Mid, null, null, new HashSet<int> { 6 }));
    }

    // ── Сетка заплывов в виде участника ──────────────────────────────────────

    private static TrainingLaneView.Person Person(int userId, int swimmerId) =>
        new(userId, swimmerId, $"S{swimmerId}", "female", "yes", null, null, swimmerId, 1);

    private static TrainingLaneView.Plan RacePlan(WorkoutDto workout, Dictionary<int, (int? LaneNo, int OrderNo)> places,
        Dictionary<int, int> heats) =>
        new(4, Enumerable.Range(1, 4).Select(no => new TrainingLaneView.PlanLane(no, null, null)).ToList(), places, workout,
            heats, places.Keys.ToDictionary(id => id, id => $"S{id}"));

    private static TrainingLaneViewDto View(TrainingLaneView.Plan plan, IReadOnlyList<TrainingLaneView.Person> pool,
        int viewer = 1, bool namesVisible = true, int? viewerSwimmer = null) =>
        TrainingLaneView.Build(GroupLaneView.Plan, plan, null, null, [], pool, viewer, namesVisible,
            viewerSwimmerId: viewerSwimmer)!;

    [Fact]
    public void LaneView_Races_CellsComeFromPlan_LastHeatFirst_MineMarked()
    {
        var workout = WithStreams(Race(2, 3, 4), Regular(1, 2));
        var plan = RacePlan(workout,
            new() { [11] = (3, 0), [12] = (4, 0), [13] = (3, 1), [14] = (1, 0), [15] = (4, 1) },
            new() { [11] = 2, [12] = 2, [13] = 1, [14] = 2, [15] = 3 });   // 14 — обычная дорожка, 15 — заплыва 3 нет

        // 12 на занятие не отвечал (его нет в бассейне), но в клетке стоит — в сетке он есть.
        var dto = View(plan, [Person(1, 11), Person(3, 13), Person(4, 14)]);

        var race = Assert.Single(dto.Races!);
        Assert.Equal(("race", "תחרויות", 2), (race.Key, race.Title, race.Heats));
        Assert.Equal([3, 4], race.Lanes);
        Assert.Equal(["h2l3 S11 me", "h2l4 S12", "h1l3 S13"],
            race.Cells.Select(c => $"h{c.HeatNo}l{c.LaneNo} {c.Name}{(c.IsMe ? " me" : "")}"));
    }

    [Fact]
    public void LaneView_Races_NamesHidden_OnlyOwnCellNamed_ViewerWithoutAnswerStillMarked()
    {
        var workout = WithStreams(Race(2, 3, 4));
        var plan = RacePlan(workout, new() { [11] = (3, 0), [12] = (4, 0) }, new() { [11] = 2, [12] = 2 });

        // Зритель (пловец 12) не отвечал — узнаём его по пловцу, а не по ответу.
        var dto = View(plan, [Person(1, 11)], viewer: 2, namesVisible: false, viewerSwimmer: 12);

        var cells = Assert.Single(dto.Races!).Cells;
        Assert.Null(cells[0].Name);
        Assert.Null(cells[0].SwimmerId);
        Assert.False(cells[0].IsMe);
        Assert.Equal("S12", cells[1].Name);
        Assert.Equal(12, cells[1].SwimmerId);
        Assert.True(cells[1].IsMe);
    }

    [Fact]
    public void LaneView_NoCells_NoRaces_LikeBeforeStage3()
    {
        var workout = WithStreams(Race(2, 3, 4));
        // Люди стоят на дорожках заплывов списком (план 01.12 на проде): сетки нет.
        var listed = RacePlan(workout, new() { [11] = (3, 0), [12] = (3, 1) }, []);
        Assert.Null(View(listed, [Person(1, 11)]).Races);

        // Клетки сохранены, а поток — обычный: тоже нет.
        var plain = RacePlan(WithStreams(Regular(3, 4)), new() { [11] = (3, 0) }, new() { [11] = 1 });
        Assert.Null(View(plain, [Person(1, 11)]).Races);
    }
}
