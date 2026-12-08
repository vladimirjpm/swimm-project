using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Workout занятия (docs/plans/trainings-coach-flow-plan.md, §5.5, CF6): форма документа
/// (<see cref="WorkoutRules"/>), версия уровня участнику, хранение при плане
/// (<see cref="LanePlanService.SaveWorkoutAsync"/>) и выдача в виде по дорожкам.
/// </summary>
public class WorkoutTests
{
    /// <summary>План занятия даты: CF5 — план у занятия (слот 20:00 в тестовых расписаниях).</summary>
    private static LanePlanKey At(DateOnly date, string start = "20:00") => LanePlanKey.Session(date, start);

    private const int Adv = 11, Int = 12;
    private static readonly DateOnly Day = new(2026, 11, 17);

    private static WorkoutLineDto Line(int reps, int distance, params (int Level, string SendOff)[] cells) => new()
    {
        Reps = reps,
        Distance = distance,
        Text = "חתירה",
        PerLevel = cells.ToDictionary(c => c.Level, c => new WorkoutCellDto { SendOff = c.SendOff }),
    };

    /// <summary>Сет для всех (времена обоим уровням) и сет «только Advanced».</summary>
    private static WorkoutDto Sample() => new()
    {
        Sets =
        [
            new WorkoutSetDto { Title = "סט 1", Lines = [Line(4, 100, (Adv, "1:40"), (Int, "1:50"))] },
            new WorkoutSetDto { Title = "רק רמה 4+5", LevelIds = [Adv], Lines = [Line(2, 100, (Adv, "1:50"))] },
        ],
    };

    // ── WorkoutRules ────────────────────────────────────────────────────────

    [Fact]
    public void Normalize_TrimsAndDropsEmptyCells_EmptyDocumentIsNull()
    {
        var input = new WorkoutDto
        {
            Note = "  ",
            Sets =
            [
                new WorkoutSetDto
                {
                    Title = "  Set 1 ", Lines =
                    [
                        new WorkoutLineDto
                        {
                            Reps = 4, Distance = 0, Text = " free ",
                            PerLevel = new() { [Adv] = new() { SendOff = " 1:40 " }, [Int] = new() { SendOff = " " } },
                        },
                    ],
                },
            ],
        };

        var (w, error) = WorkoutRules.Normalize(input);

        Assert.Null(error);
        var line = Assert.Single(Assert.Single(w!.Sets).Lines);
        Assert.Equal(("Set 1", "free", (int?)null), (w.Sets[0].Title, line.Text, line.Distance));
        Assert.Equal("1:40", Assert.Single(line.PerLevel!).Value.SendOff);
        Assert.Null(w.Note);

        Assert.Equal((null, null), WorkoutRules.Normalize(new WorkoutDto { Note = " " }));
    }

    [Fact]
    public void Normalize_Rejects_OutOfRange()
    {
        var bad = new WorkoutDto { Sets = [new WorkoutSetDto { Repeat = 0 }] };
        Assert.NotNull(WorkoutRules.Normalize(bad).Error);

        bad = new WorkoutDto { Sets = [new WorkoutSetDto { Lines = [new WorkoutLineDto { Reps = 100 }] }] };
        Assert.NotNull(WorkoutRules.Normalize(bad).Error);

        bad = new WorkoutDto
        {
            Sets = [new WorkoutSetDto { Lines = [new WorkoutLineDto { PerLevel = new() { [Adv] = new() { SendOff = new string('1', 30) } } }] }],
        };
        Assert.NotNull(WorkoutRules.Normalize(bad).Error);
    }

    [Fact]
    public void SerializeParse_RoundTrip_KeepsHebrewAndLevelKeys()
    {
        var stored = WorkoutRules.Serialize(Sample());
        var back = WorkoutRules.Parse(stored)!;

        Assert.Equal("רק רמה 4+5", back.Sets[1].Title);
        Assert.Equal("1:50", back.Sets[0].Lines[0].PerLevel![Int].SendOff);
        Assert.Equal([Adv], back.Sets[1].LevelIds!);
        Assert.Null(WorkoutRules.Parse("{broken"));
    }

    [Fact]
    public void ForLevel_Intermediate_OwnTimesOnly_NoAdvancedOnlySet()
    {
        var mine = WorkoutRules.ForLevel(Sample(), Int)!;

        var set = Assert.Single(mine.Sets);
        Assert.Equal("סט 1", set.Title);
        var cell = Assert.Single(set.Lines[0].PerLevel!);
        Assert.Equal((Int, "1:50"), (cell.Key, cell.Value.SendOff));

        Assert.Equal(2, WorkoutRules.ForLevel(Sample(), Adv)!.Sets.Count);
        // Дорожка без уровня — только сеты для всех и без времён.
        var none = WorkoutRules.ForLevel(Sample(), null)!;
        Assert.Null(Assert.Single(none.Sets).Lines[0].PerLevel);
    }

    [Fact]
    public void ForLevel_UntitledSet_NumberedLikeCoachSheet()
    {
        WorkoutSetDto Plain(List<int>? levels) => new()
        {
            Repeat = 1, LevelIds = levels,
            Lines = [new WorkoutLineDto { Reps = 1, Distance = 100, Text = "x" }],
        };
        var workout = new WorkoutDto { Sets = [Plain(null), Plain([Adv]), Plain(null)] };

        Assert.Equal(["Set 1", "Set 3"], WorkoutRules.ForLevel(workout, Int)!.Sets.Select(s => s.Title));
        Assert.Equal(["Set 1", "Set 2", "Set 3"], WorkoutRules.ForLevel(workout, Adv)!.Sets.Select(s => s.Title));
    }

    /// <summary>
    /// Решение Влада 08.12.2026: «мы плаваем параллельно, сеты должны совпадать». Лист колонками по
    /// уровням: сеты разных уровней, идущие подряд, — один сет занятия и один номер.
    /// </summary>
    [Fact]
    public void SetNumbers_ParallelSetsOfDifferentLevels_ShareNumber()
    {
        WorkoutSetDto Plain(List<int>? levels, string? stream = null) => new()
        {
            Repeat = 1, LevelIds = levels, Stream = stream,
            Lines = [new WorkoutLineDto { Reps = 1, Distance = 100, Text = "x" }],
        };

        // Три колонки: разминка у каждого уровня своя, заминка — тоже.
        var columns = new WorkoutDto { Sets = [Plain([Adv]), Plain([Int]), Plain(null), Plain([Adv]), Plain([Int])] };
        Assert.Equal([1, 1, 2, 3, 3], WorkoutRules.SetNumbers(columns.Sets));
        Assert.Equal(["Set 1", "Set 2", "Set 3"], WorkoutRules.ForLevel(columns, Adv)!.Sets.Select(s => s.Title));
        Assert.Equal(["Set 1", "Set 2", "Set 3"], WorkoutRules.ForLevel(columns, Int)!.Sets.Select(s => s.Title));

        // Сет «для всех» ни с кем не параллелен; номер — сразу после последнего сета той же дорожки.
        Assert.Equal([1, 2, 3], WorkoutRules.SetNumbers([Plain(null), Plain([Adv]), Plain(null)]));
        Assert.Equal([1, 2, 2], WorkoutRules.SetNumbers([Plain([Adv, Int]), Plain([Int]), Plain([Adv])]));
        Assert.Equal([1, 1, 2], WorkoutRules.SetNumbers([Plain([Adv]), Plain([Int]), Plain([Adv])]));
        Assert.Equal([1, 2, 1, 2], WorkoutRules.SetNumbers([Plain([Adv]), Plain([Adv]), Plain([Int]), Plain([Int])]));
        Assert.Empty(WorkoutRules.SetNumbers([]));

        // Потоки: сеты разных потоков параллельны, сет «всем потокам» — нет.
        Assert.Equal([1, 2, 2], WorkoutRules.SetNumbers([Plain(null), Plain(null, "race"), Plain(null, "regular")]));
        Assert.Equal([1, 2, 1, 2], WorkoutRules.SetNumbers([Plain(null, "race"), Plain(null, "race"), Plain(null, "regular"), Plain(null, "regular")]));
    }

    // ── Метка «главный сет» (docs/plans/workout-print-plan.md, §3.1) ───────

    /// <summary>Два сета для всех (первый главный) и сет «только Advanced», тоже главный.</summary>
    private static WorkoutDto WithMain() => new()
    {
        Sets =
        [
            new WorkoutSetDto { Title = "מרכזי", Main = true, Lines = [Line(4, 100, (Adv, "1:40"), (Int, "1:50"))] },
            new WorkoutSetDto { Title = "חימום", Lines = [Line(2, 100, (Adv, "1:50"), (Int, "2:00"))] },
            new WorkoutSetDto { Title = "רק רמה 4+5", LevelIds = [Adv], Main = true, Lines = [Line(2, 100, (Adv, "1:50"))] },
        ],
    };

    [Fact]
    public void Normalize_KeepsMain_SeveralAllowed()
    {
        var (w, error) = WorkoutRules.Normalize(WithMain());

        Assert.Null(error);
        Assert.Equal([true, false, true], w!.Sets.Select(s => s.Main));
    }

    [Fact]
    public void ForLevel_CarriesMainToLevelVersion_LevelWithoutMainSetGetsNone()
    {
        // Advanced плывёт оба главных сета, Intermediate — только первый.
        Assert.Equal([true, false, true], WorkoutRules.ForLevel(WithMain(), Adv)!.Sets.Select(s => s.Main));
        Assert.Equal([true, false], WorkoutRules.ForLevel(WithMain(), Int)!.Sets.Select(s => s.Main));

        // Дорожка без уровня: главный сет виден (он для всех), метка доезжает.
        Assert.Equal([true, false], WorkoutRules.ForLevel(WithMain(), null)!.Sets.Select(s => s.Main));

        // Уровень, не плывущий ни одного главного сета, видит версию без главного.
        var onlyAdvMain = new WorkoutDto
        {
            Sets =
            [
                new WorkoutSetDto { Title = "обычный", Lines = [Line(1, 100, (Adv, "1:40"), (Int, "1:50"))] },
                new WorkoutSetDto { Title = "главный Adv", LevelIds = [Adv], Main = true, Lines = [Line(1, 100, (Adv, "1:40"))] },
            ],
        };
        Assert.All(WorkoutRules.ForLevel(onlyAdvMain, Int)!.Sets, s => Assert.False(s.Main));
    }

    [Fact]
    public void Main_FalseNotWritten_OldJsonReadsAsFalse_TrueRoundTrips()
    {
        var plain = WorkoutRules.Serialize(Sample());
        Assert.DoesNotContain("\"main\"", plain);

        // Документ, сохранённый до появления поля, читается как «не главный».
        var old = """{"note":null,"sets":[{"title":"סט","repeat":1,"level_ids":null,"lines":[]}]}""";
        Assert.False(WorkoutRules.Parse(old)!.Sets[0].Main);

        var stored = WorkoutRules.Serialize(WithMain());
        Assert.Contains("\"main\":true", stored);
        Assert.Equal([true, false, true], WorkoutRules.Parse(stored)!.Sets.Select(s => s.Main));
    }

    // ── Подпись повторов для печати (reps_print, 08.12.2026) ────────────────

    private static WorkoutDto WithRepsPrint(string? repsPrint, int? ownReps = null) => new()
    {
        Sets =
        [
            new WorkoutSetDto
            {
                Lines =
                [
                    new WorkoutLineDto
                    {
                        Reps = 3, Distance = 200, RepsPrint = repsPrint,
                        PerLevel = new() { [Int] = new() { SendOff = "3:30", Reps = ownReps } },
                    },
                ],
            },
        ],
    };

    [Theory]
    [InlineData(" 2-3 ", "2-3")]
    [InlineData("6–8", "6–8")]
    [InlineData("10 - 12", "10 - 12")]
    [InlineData("  ", null)]
    [InlineData(null, null)]
    public void RepsPrint_Normalize_TrimsAndEmptyIsNull(string? input, string? expected)
    {
        var (w, error) = WorkoutRules.Normalize(WithRepsPrint(input));

        Assert.Null(error);
        var line = w!.Sets[0].Lines[0];
        Assert.Equal(expected, line.RepsPrint);
        // Число повторов подпись не трогает: метры считаются по нему.
        Assert.Equal(3, line.Reps);
    }

    [Theory]
    [InlineData("2-3x")]
    [InlineData("(2-3)")]
    [InlineData("2—3")]          // длинное тире — не из разрешённых
    [InlineData("2/3")]
    [InlineData("1234567890123")] // 13 знаков
    public void RepsPrint_Normalize_RejectsOtherCharsAndTooLong(string input)
    {
        var (w, error) = WorkoutRules.Normalize(WithRepsPrint(input));

        Assert.Null(w);
        Assert.StartsWith("Set 1: \"print as\"", error);
    }

    [Fact]
    public void RepsPrint_NullNotWritten_OldJsonReadsAsNull_ValueRoundTrips()
    {
        Assert.DoesNotContain("reps_print", WorkoutRules.Serialize(Sample()));

        // Документ, сохранённый до появления поля, читается без подписи.
        var old = """{"note":null,"sets":[{"title":"סט","repeat":1,"level_ids":null,"lines":[{"reps":3,"distance":200,"text":null,"intensity":null,"per_level":null}]}]}""";
        Assert.Null(WorkoutRules.Parse(old)!.Sets[0].Lines[0].RepsPrint);

        // Путь сохранения целиком: тело запроса → Normalize → строка в базе → чтение.
        var body = JsonSerializer.Deserialize<WorkoutDto>(
            """{"sets":[{"repeat":1,"lines":[{"reps":3,"distance":200,"reps_print":" 2-3 "}]}]}""")!;
        var (clean, error) = WorkoutRules.Normalize(body);
        Assert.Null(error);
        var stored = WorkoutRules.Serialize(clean!);
        Assert.Contains("\"reps_print\":\"2-3\"", stored);
        Assert.Equal("2-3", WorkoutRules.Parse(stored)!.Sets[0].Lines[0].RepsPrint);
    }

    [Fact]
    public void RepsPrint_ForLevel_KeepsLabel_AlsoWithOwnReps()
    {
        // Версия уровня (то, что получает участник и печать): подпись общая у строки.
        var mine = WorkoutRules.ForLevel(WithRepsPrint("2-3"), Int)!.Sets[0].Lines[0];
        Assert.Equal(("2-3", 3), (mine.RepsPrint, mine.Reps));

        // Своё число повторов уровня подпись не отменяет.
        var own = WorkoutRules.ForLevel(WithRepsPrint("2-3", ownReps: 2), Int)!.Sets[0].Lines[0];
        Assert.Equal(("2-3", (int?)2), (own.RepsPrint, own.PerLevel![Int].Reps));

        // Дорожка без уровня и уровень без своей ячейки — подпись тоже на месте.
        Assert.Equal("2-3", WorkoutRules.ForLevel(WithRepsPrint("2-3"), null)!.Sets[0].Lines[0].RepsPrint);
        Assert.Equal("2-3", WorkoutRules.ForLevel(WithRepsPrint("2-3"), Adv)!.Sets[0].Lines[0].RepsPrint);
    }

    [Fact]
    public void LaneView_LevelWorkout_OnlyOnViewersLane()
    {
        var levels = new TrainingLaneView.LevelInfo[] { new(Adv, 1, "Advanced", null), new(Int, 2, "Intermediate", null) };
        var plan = new TrainingLaneView.Plan(2,
            [new TrainingLaneView.PlanLane(1, Adv, null), new TrainingLaneView.PlanLane(2, Int, null)],
            new Dictionary<int, (int? LaneNo, int OrderNo)> { [101] = (1, 0), [102] = (2, 0) },
            Sample());
        var pool = new[]
        {
            new TrainingLaneView.Person(1, 101, "A", null, "yes", null, Adv, 1, 1),
            new TrainingLaneView.Person(2, 102, "B", null, "yes", null, Int, 2, 1),
        };

        var dto = TrainingLaneView.Build(GroupLaneView.Plan, plan, null, null, levels, pool, viewerUserId: 2, namesVisible: true)!;

        Assert.Null(dto.Lanes[0].LevelWorkout);
        var mine = dto.Lanes[1].LevelWorkout!;
        Assert.Single(mine.Sets);
        Assert.Equal("1:50", mine.Sets[0].Lines[0].PerLevel![Int].SendOff);

        // Управляющему — версия уровня на каждой дорожке (режим «View» страницы группы).
        var coach = TrainingLaneView.Build(GroupLaneView.Plan, plan, null, null, levels, pool, viewerUserId: 99,
            namesVisible: true, workoutOnEveryLane: true)!;
        Assert.Equal(2, coach.Lanes[0].LevelWorkout!.Sets.Count);
        Assert.Equal("1:50", coach.Lanes[1].LevelWorkout!.Sets[0].Lines[0].PerLevel![Int].SendOff);
    }

    // ── Потоки занятия (01.12.2026, «אימון תחרויות») ───────────────────────

    /// <summary>
    /// Лист 01.12: разминка всем потокам, заплывы — дорожки 2–3, обычная — дорожка 1 (времена по
    /// уровням), дорожка 4 ни в одном потоке.
    /// </summary>
    private static WorkoutDto WithStreams() => new()
    {
        Streams =
        [
            new WorkoutStreamDto { Key = "race", Title = "תחרויות", Lanes = [3, 2] },
            new WorkoutStreamDto { Key = "regular", Title = "אימון רגיל", Lanes = [1] },
        ],
        Sets =
        [
            new WorkoutSetDto { Title = "חימום", Lines = [Line(1, 200)] },
            new WorkoutSetDto { Title = "תחרויות", Stream = "race", Lines = [Line(1, 100)] },
            new WorkoutSetDto { Title = "זומרס", Stream = "regular", Lines = [Line(4, 100, (Adv, "1:40"), (Int, "1:50"))] },
        ],
    };

    [Fact]
    public void ForLevel_Streams_LaneGetsItsStreamOnly_LevelStillPicksTimes()
    {
        // Дорожка заплывов без уровня: общий сет + заплывы, обычной тренировки нет.
        var race = WorkoutRules.ForLevel(WithStreams(), null, laneNo: 2)!;
        Assert.Equal(["חימום", "תחרויות"], race.Sets.Select(s => s.Title));

        // Дорожка обычной тренировки: общий сет + свой поток, время — своего уровня.
        var regular = WorkoutRules.ForLevel(WithStreams(), Int, laneNo: 1)!;
        Assert.Equal(["חימום", "זומרס"], regular.Sets.Select(s => s.Title));
        Assert.Equal("1:50", regular.Sets[1].Lines[0].PerLevel![Int].SendOff);

        // В версии потоков уже нет — клиент считает её метры как обычный workout.
        Assert.Null(regular.Streams);
        Assert.All(regular.Sets, s => Assert.Null(s.Stream));

        // Дорожка ни в одном потоке — только сеты «всем потокам».
        Assert.Equal(["חימום"], WorkoutRules.ForLevel(WithStreams(), Adv, laneNo: 4)!.Sets.Select(s => s.Title));
        // Дорожку не назвали — потоки не учитываются (как до потоков).
        Assert.Equal(3, WorkoutRules.ForLevel(WithStreams(), Adv)!.Sets.Count);
        // Workout без потоков от номера дорожки не зависит.
        Assert.Equal(2, WorkoutRules.ForLevel(Sample(), Adv, laneNo: 7)!.Sets.Count);
    }

    [Fact]
    public void Normalize_Streams_KeptSorted_RoundTrip_BadOnesRejected()
    {
        var (clean, error) = WorkoutRules.Normalize(WithStreams());
        Assert.Null(error);
        Assert.Equal([2, 3], clean!.Streams![0].Lanes);
        Assert.Equal("race", clean.Sets[1].Stream);

        var back = WorkoutRules.Parse(WorkoutRules.Serialize(clean))!;
        Assert.Equal("אימון רגיל", back.Streams![1].Title);
        Assert.Equal("regular", back.Sets[2].Stream);

        // Без потоков поля в JSON не пишутся — старые документы от пересохранения не меняются.
        var plain = WorkoutRules.Serialize(Sample());
        Assert.DoesNotContain("stream", plain);

        var twice = WithStreams();
        twice.Streams![1].Lanes = [1, 3];
        Assert.NotNull(WorkoutRules.Normalize(twice).Error);

        var unknown = WithStreams();
        unknown.Sets[1].Stream = "sprint";
        Assert.NotNull(WorkoutRules.Normalize(unknown).Error);

        var sameKey = WithStreams();
        sameKey.Streams![1].Key = "race";
        Assert.NotNull(WorkoutRules.Normalize(sameKey).Error);

        // Пустой список потоков — «потоков нет».
        var none = Sample();
        none.Streams = [];
        Assert.Null(WorkoutRules.Normalize(none).Workout!.Streams);
    }

    [Fact]
    public void LaneView_Streams_EachLaneGetsItsStreamVersionAndLabel()
    {
        var levels = new TrainingLaneView.LevelInfo[] { new(Adv, 1, "Advanced", null), new(Int, 2, "Intermediate", null) };
        var plan = new TrainingLaneView.Plan(3,
            [new TrainingLaneView.PlanLane(1, Int, null), new TrainingLaneView.PlanLane(2, null, null), new TrainingLaneView.PlanLane(3, null, null)],
            new Dictionary<int, (int? LaneNo, int OrderNo)> { [101] = (1, 0), [102] = (2, 0) },
            WithStreams());
        var pool = new[]
        {
            new TrainingLaneView.Person(1, 101, "A", null, "yes", null, Int, 2, 1),
            new TrainingLaneView.Person(2, 102, "B", null, "yes", null, Adv, 1, 1),
        };

        var coach = TrainingLaneView.Build(GroupLaneView.Plan, plan, null, null, levels, pool, viewerUserId: 99,
            namesVisible: true, workoutOnEveryLane: true)!;

        Assert.Equal(["חימום", "זומרס"], coach.Lanes[0].LevelWorkout!.Sets.Select(s => s.Title));
        Assert.Equal("regular", coach.Lanes[0].Stream!.Key);
        // Пловец уровня Advanced стоит на дорожке заплывов — плывёт заплывы: решает дорожка, не уровень.
        Assert.Equal(["חימום", "תחרויות"], coach.Lanes[1].LevelWorkout!.Sets.Select(s => s.Title));
        Assert.Equal("תחרויות", coach.Lanes[1].Stream!.Title);
    }

    // ── Сервис ──────────────────────────────────────────────────────────────

    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name).Options);

    private static async Task<(int GroupId, int Level, int OtherLevel)> SeedAsync(SwimmDbContext db)
    {
        var coach = new AppUser { Email = "coach@example.com", DisplayName = "coach", SecurityStamp = "s" };
        db.AppUsers.Add(coach);
        await db.SaveChangesAsync();
        var group = new HubGroup { Name = "Dolphin", Slug = "dolphin", OwnerUserId = coach.Id, IsPublic = true, TrainingSchedule = TestSchedules.EveryDay() };
        var other = new HubGroup { Name = "Other", Slug = "other", OwnerUserId = coach.Id, IsPublic = true };
        db.AddRange(group, other);
        await db.SaveChangesAsync();
        var level = new HubGroupLevel { HubGroupId = group.Id, Rank = 1, Name = "Advanced" };
        var foreign = new HubGroupLevel { HubGroupId = other.Id, Rank = 1, Name = "Fast" };
        db.HubGroupLevels.AddRange(level, foreign);
        await db.SaveChangesAsync();
        return (group.Id, level.Id, foreign.Id);
    }

    private static WorkoutDto OneSet(int levelId) => new()
    {
        Sets = [new WorkoutSetDto { Lines = [Line(4, 100, (levelId, "1:40"))] }],
    };

    [Fact]
    public async Task SaveWorkout_NeedsPlan_StoresAndPlanSaveKeepsIt()
    {
        await using var db = CreateDb(nameof(SaveWorkout_NeedsPlan_StoresAndPlanSaveKeepsIt));
        var (groupId, level, _) = await SeedAsync(db);
        var service = new LanePlanService(db);

        Assert.False((await service.SaveWorkoutAsync(groupId, At(Day), OneSet(level))).Found);

        Assert.True((await service.SaveAsync(groupId, At(Day), new LanePlanInputDto { LaneCount = 2 }, 1)).Success);
        var (found, error) = await service.SaveWorkoutAsync(groupId, At(Day), OneSet(level));
        Assert.True(found);
        Assert.Null(error);

        // PUT плана (автосохранение дорожек) workout не трогает.
        Assert.True((await service.SaveAsync(groupId, At(Day), new LanePlanInputDto { LaneCount = 3 }, 1)).Success);
        var plan = await service.GetAsync(groupId, At(Day), isManager: true);
        Assert.Equal("1:40", plan!.Workout!.Sets[0].Lines[0].PerLevel![level].SendOff);

        // Участнику целиком не отдаётся — его версия едет в lane_view.
        await service.PublishAsync(groupId, At(Day), 1);
        Assert.Null((await service.GetAsync(groupId, At(Day), isManager: false))!.Workout);

        // Пустой документ стирает.
        await service.SaveWorkoutAsync(groupId, At(Day), new WorkoutDto());
        Assert.Null((await service.GetAsync(groupId, At(Day), isManager: true))!.Workout);
    }

    [Fact]
    public async Task SaveWorkout_ForeignLevel_Rejected()
    {
        await using var db = CreateDb(nameof(SaveWorkout_ForeignLevel_Rejected));
        var (groupId, _, foreign) = await SeedAsync(db);
        var service = new LanePlanService(db);
        await service.SaveAsync(groupId, At(Day), new LanePlanInputDto { LaneCount = 2 }, 1);

        var (found, error) = await service.SaveWorkoutAsync(groupId, At(Day), OneSet(foreign));

        Assert.True(found);
        Assert.NotNull(error);
    }
}
