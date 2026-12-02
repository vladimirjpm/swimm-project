using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Потоки занятия, этап 4 (docs/plans/trainings-coach-flow-plan.md §5.5) — чистые правила: старты
/// заплывов из сетов «Timed», набор времени без двоеточия, выбор сессии времён занятия.
/// Сервис — <see cref="RaceTimesServiceTests"/>, уникальность строки в Postgres — <see cref="RaceTimesPgTests"/>.
/// </summary>
public class RaceTimesRulesTests
{
    private static WorkoutLineDto Line(int reps, int? distance) => new() { Reps = reps, Distance = distance };

    private static WorkoutSetDto Set(string? stream, bool timed, params WorkoutLineDto[] lines) =>
        new() { Stream = stream, Timed = timed, Lines = [.. lines] };

    private static WorkoutDto Workout(params WorkoutSetDto[] sets) => new()
    {
        Streams =
        [
            new WorkoutStreamDto { Key = "race", Title = "Races", Kind = "race", Heats = 4, Lanes = [3, 4, 5, 6, 7] },
            new WorkoutStreamDto { Key = "regular", Title = "Regular", Lanes = [1, 2, 8] },
        ],
        Sets = [.. sets],
    };

    // ── RaceStarts ─────────────────────────────────────────────────────────

    [Fact]
    public void Starts_Of0112_FourLinesGiveTwoSets_AsInTheManualUpload()
    {
        // 01.12.2026: разминка (не Timed) и «תחרויות» — 1×100, 1×100, 1×50, 1×50.
        var workout = Workout(
            Set("race", false, Line(1, 400)),
            Set("race", true, Line(1, 100), Line(1, 100), Line(1, 50), Line(1, 50)),
            Set("regular", false, Line(4, 100)));

        var starts = RaceStarts.Of(workout, laneCount: 8);

        Assert.Equal(
            [("race", 1, 100, 1, 1), ("race", 2, 100, 1, 2), ("race", 3, 50, 2, 1), ("race", 4, 50, 2, 2)],
            starts.Select(s => (s.Stream, s.No, s.Distance, s.SetNo, s.OrderNo)));
        Assert.Equal("2x100->2x50", RaceStarts.Summary(starts));
    }

    [Fact]
    public void Starts_RepsAndSetRepeatExpand_LinesWithoutDistanceSkipped()
    {
        var set = Set("race", true, Line(2, 50), Line(1, null), Line(1, 100));
        set.Repeat = 2;

        var starts = RaceStarts.Of(Workout(set), laneCount: 8);

        // 50, 50, 100 и ещё раз 50, 50, 100: сет во временах меняется вместе с дистанцией.
        Assert.Equal([50, 50, 100, 50, 50, 100], starts.Select(s => s.Distance));
        Assert.Equal([(1, 1), (1, 2), (2, 1), (3, 1), (3, 2), (4, 1)], starts.Select(s => (s.SetNo, s.OrderNo)));
        Assert.Equal([1, 2, 3, 4, 5, 6], starts.Select(s => s.No));
    }

    [Fact]
    public void Starts_NoTimedSet_OrStreamOutOfLanes_Empty()
    {
        Assert.Empty(RaceStarts.Of(null, 8));
        Assert.Empty(RaceStarts.Of(Workout(Set("race", false, Line(1, 100))), 8));
        // Дорожек у плана стало 2 — поток «заплывы» (3–7) за их пределами.
        Assert.Empty(RaceStarts.Of(Workout(Set("race", true, Line(1, 100))), laneCount: 2));
    }

    [Fact]
    public void Starts_TwoRaceStreams_NumberSeparately_SetsDoNotCollide()
    {
        var workout = Workout(Set("race", true, Line(2, 100)), Set("sprint", true, Line(1, 100), Line(1, 50)));
        workout.Streams!.Add(new WorkoutStreamDto { Key = "sprint", Kind = "race", Heats = 2, Lanes = [9, 10] });

        var starts = RaceStarts.Of(workout, laneCount: 10);

        Assert.Equal(
            [("race", 1, 1, 1), ("race", 2, 1, 2), ("sprint", 1, 2, 1), ("sprint", 2, 3, 1)],
            starts.Select(s => (s.Stream, s.No, s.SetNo, s.OrderNo)));
    }

    [Fact]
    public void Starts_CappedAtMax()
    {
        var starts = RaceStarts.Of(Workout(Set("race", true, Line(99, 50))), 8);

        Assert.Equal(RaceStarts.MaxStarts, starts.Count);
    }

    // ── «Timed» в WorkoutRules ─────────────────────────────────────────────

    [Fact]
    public void Normalize_KeepsTimedOnlyOnRaceStreamSets()
    {
        var (workout, error) = WorkoutRules.Normalize(Workout(
            Set("race", true, Line(1, 100)),
            Set("regular", true, Line(1, 100)),
            Set(null, true, Line(1, 100))));

        Assert.Null(error);
        Assert.Equal([true, false, false], workout!.Sets.Select(s => s.Timed));
        // false в JSON не пишется — документы этапов 1–3 от пересохранения не меняются.
        var stored = WorkoutRules.Serialize(workout);
        Assert.Equal(1, stored.Split("\"timed\"").Length - 1);
        Assert.True(WorkoutRules.Parse(stored)!.Sets[0].Timed);
    }

    // ── RaceTimeText ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("129", 89_000, "1:29")]
    [InlineData("39", 39_000, "0:39")]
    [InlineData("111.08", 71_080, "1:11.08")]
    [InlineData("32.3", 32_300, "0:32.3")]
    [InlineData("32,3", 32_300, "0:32.3")]
    [InlineData(" 1:29 ", 89_000, "1:29")]
    [InlineData("1:11.08", 71_080, "1:11.08")]
    [InlineData("0:39", 39_000, "0:39")]
    [InlineData("2:28", 148_000, "2:28")]
    [InlineData("1005", 605_000, "10:05")]
    [InlineData("5", 5_000, "0:05")]
    [InlineData("39.90", 39_900, "0:39.90")]
    public void TimeText_Parses(string raw, int ms, string text)
    {
        Assert.True(RaceTimeText.TryParse(raw, out var actualMs, out var actualText));
        Assert.Equal((ms, text), (actualMs, actualText));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("75")]        // секунды до 59: 1:15 набирается «115»
    [InlineData("1:75")]
    [InlineData("0")]
    [InlineData("0:00")]
    [InlineData("12345")]     // длиннее часа не бывает
    [InlineData("1:2:3")]
    [InlineData("1.234")]     // доли — одна или две цифры
    [InlineData("abc")]
    [InlineData("-39")]
    public void TimeText_Rejects(string? raw)
    {
        Assert.False(RaceTimeText.TryParse(raw, out _, out _));
    }

    // ── RaceTimesRules ─────────────────────────────────────────────────────

    [Fact]
    public void Style_DefaultsToFreestyle_UnknownRefused_BackstrokeNeverDives()
    {
        Assert.Equal("freestyle", RaceTimesRules.NormalizeStyle(null));
        Assert.Equal("butterfly", RaceTimesRules.NormalizeStyle(" Butterfly "));
        Assert.Null(RaceTimesRules.NormalizeStyle("free_relay"));

        Assert.True(RaceTimesRules.Dive("freestyle", true));
        Assert.False(RaceTimesRules.Dive("backstroke", true));   // Р131
        Assert.False(RaceTimesRules.Dive("butterfly", false));
    }

    [Fact]
    public void CanEnter_FromTheSessionDay_NoAgeLimit()
    {
        var today = new DateOnly(2026, 12, 2);

        Assert.True(RaceTimesRules.CanEnter(today, today));
        Assert.True(RaceTimesRules.CanEnter(new DateOnly(2026, 1, 5), today));
        Assert.False(RaceTimesRules.CanEnter(today.AddDays(1), today));
    }

    [Fact]
    public void PickSession_SameStart_ThenNoStart_NeverAnotherStart()
    {
        var date = new DateOnly(2026, 12, 1);
        var manual = new RaceTimesRules.SessionRef(28, null, "20261201");
        var morning = new RaceTimesRules.SessionRef(30, "06:00", "ui-abc");
        var evening = new RaceTimesRules.SessionRef(31, "20:00", "ui-def");

        // Ручная заливка 01.12 начала не ставила — вечернее занятие берёт её.
        Assert.Equal(manual, RaceTimesRules.PickSession([manual, morning], date, "20:00"));
        // Есть сессия с тем же началом — она главнее сессии без начала.
        Assert.Equal(evening, RaceTimesRules.PickSession([manual, morning, evening], date, "20:00"));
        // Только сессия другого занятия дня — не годится.
        Assert.Null(RaceTimesRules.PickSession([morning], date, "20:00"));
        // Две без начала — с ключом дня.
        var other = new RaceTimesRules.SessionRef(5, null, "ui-old");
        Assert.Equal(manual, RaceTimesRules.PickSession([other, manual], date, "20:00"));
    }

    [Fact]
    public void NewExternalId_DayKey_ThenDayWithStart()
    {
        var date = new DateOnly(2026, 12, 1);

        Assert.Equal("20261201", RaceTimesRules.NewExternalId(date, "20:00", []));
        Assert.Equal("20261201-2000", RaceTimesRules.NewExternalId(date, "20:00", ["20261201"]));
        Assert.Null(RaceTimesRules.NewExternalId(date, "20:00", ["20261201", "20261201-2000"]));
    }

    [Theory]
    [InlineData("M", "male")]
    [InlineData("female", "female")]
    [InlineData(null, "")]
    [InlineData("x", "")]
    public void Gender_FromSwimmerCard(string? card, string expected)
    {
        Assert.Equal(expected, RaceTimesRules.Gender(card));
    }
}
