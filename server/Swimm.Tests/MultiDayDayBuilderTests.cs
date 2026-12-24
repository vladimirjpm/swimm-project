using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Swimm.Application.Mapping.MultiDay;
using Swimm.Domain;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Многодневка, М1: строки одного дня из накопительного PDF — раунды, промежуточные, имена и «хвосты дня»
/// (docs/tasks/multiday-m1-dry-run-16923.md). Имена в тестах вымышленные.
/// </summary>
public class MultiDayDayBuilderTests
{
    private static readonly DateOnly D23 = new(2026, 12, 23), D24 = new(2026, 12, 24);
    private static readonly MultiDayEventKey Free100 = MultiDayEventKey.Of("freestyle", "100", "female", "14");
    private static readonly MultiDayEventKey Im100 = MultiDayEventKey.Of("individual_medley", "100", "female", "14");
    private static readonly MultiDayEventKey Free100Evening = MultiDayEventKey.Of("freestyle", "100", "female", "13-99");

    private static string Row(
        string title, string style, string cat, int heat, int lane, string last, string first, int year,
        string? time, string date = "23/12/2026", string len = "100", string? note = null) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["event"] = title, ["date"] = date, ["event_style_name"] = style, ["event_style_len"] = len,
            ["event_style_gender"] = "female", ["event_category"] = cat, ["heat"] = heat, ["lane"] = lane,
            ["last_name"] = last, ["first_name"] = first, ["birth_year"] = year,
            ["time"] = time ?? "", ["time_fail"] = time is null, ["time_fail_note"] = time is null ? note ?? "NS" : null,
            ["is_relay"] = false, ["heat_type"] = "prelim", ["round"] = null,
        });

    private static string Json(params string[] rows) => "[" + string.Join(",", rows) + "]";

    private static MultiDayVerdict Verdict(string json, params MultiDayStartListEvent[] list) =>
        MultiDayRules.Evaluate(MultiDayRules.RowsFromJson(json), list, new HashSet<DateOnly>(), new HashSet<DateOnly>())
            .Single(v => v.Day == D23);

    private static MultiDayStartListEvent Listed(MultiDayEventKey key, DateOnly day, string round = ResultRounds.TimedFinal) =>
        new(key, 1, day, round, 10, true);

    private static List<JsonElement> Rows(DayBuild build) =>
        JsonDocument.Parse(build.RowsJson).RootElement.EnumerateArray().ToList();

    private static string? Str(JsonElement row, string name) =>
        row.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact]
    public void Ns_of_unswum_event_is_dropped_and_ns_inside_swum_event_stays()
    {
        var json = Json(
            Row("100 free", "freestyle", "14", 1, 4, "A", "A", 2012, "01:00.68"),
            Row("100 free", "freestyle", "14", 1, 5, "B", "B", 2012, null),
            Row("100 im", "individual_medley", "14", 1, 4, "A", "A", 2012, null, date: "24/12/2026"));
        var build = MultiDayDayBuilder.Build(json,
            Verdict(json, Listed(Free100, D23), Listed(Im100, D24)), [], []);

        Assert.Equal(2, build.Rows);
        Assert.Equal(1, build.Timed);
        Assert.All(Rows(build), r => Assert.Equal("100 free", Str(r, "event")));
    }

    [Fact]
    public void Round_and_heat_type_come_from_start_list()
    {
        var json = Json(
            Row("100 free", "freestyle", "14", 1, 4, "A", "A", 2012, "01:00.68"),
            Row("100 free F", "freestyle", "13-99", 1, 4, "A", "A", 2012, "01:00.10"),
            Row("100 im", "individual_medley", "14", 1, 4, "A", "A", 2012, "01:10.00"));
        var rows = Rows(MultiDayDayBuilder.Build(json, Verdict(json,
            Listed(Free100, D23), Listed(Free100Evening, D23, ResultRounds.Final), Listed(Im100, D23, ResultRounds.Prelim)), [], []));

        Assert.Equal(("timed-final", "final"), (Str(rows[0], "round"), Str(rows[0], "heat_type")));
        Assert.Equal(("final", "final"), (Str(rows[1], "round"), Str(rows[1], "heat_type")));
        Assert.Equal(("prelim", "prelim"), (Str(rows[2], "round"), Str(rows[2], "heat_type")));
    }

    [Fact]
    public void Event_moved_by_start_list_gets_the_day_date()
    {
        var json = Json(
            Row("100 free", "freestyle", "14", 1, 4, "A", "A", 2012, "01:00.68", date: "22/12/2026"),
            Row("100 im", "individual_medley", "14", 1, 4, "A", "A", 2012, "01:10.00"));
        var rows = Rows(MultiDayDayBuilder.Build(json, Verdict(json, Listed(Free100, D23), Listed(Im100, D23)), [], []));
        Assert.All(rows, r => Assert.Equal("23/12/2026", Str(r, "date")));
    }

    [Fact]
    public void Unique_split_is_attached_with_or_without_leading_zero_minutes()
    {
        var json = Json(
            Row("100 free", "freestyle", "14", 1, 4, "A", "A", 2012, "00:59.10"),
            Row("100 free", "freestyle", "14", 1, 5, "B", "B", 2012, "01:00.68"),
            Row("50 free", "freestyle", "14", 1, 5, "B", "B", 2012, "00:28.00", date: "24/12/2026", len: "50"));
        var build = MultiDayDayBuilder.Build(json, Verdict(json, Listed(Free100, D23)), [],
            [new("59.10", 2012, ["28.10", "31.00"]), new("01:00.68", 2012, ["29.25", "31.43"])]);

        Assert.Equal((2, 2), (build.SplitsWanted, build.SplitsAttached));
        Assert.Equal("28.10;31.00", Str(Rows(build)[0], "time_split"));
        Assert.Equal("29.25;31.43", Str(Rows(build)[1], "time_split"));
    }

    [Fact]
    public void Same_time_and_year_is_ambiguous_without_heat_and_lane_and_goes_to_tails()
    {
        var json = Json(
            Row("100 free", "freestyle", "14", 3, 1, "A", "A", 2012, "01:00.04"),
            Row("100 im", "individual_medley", "14", 2, 6, "B", "B", 2012, "01:00.04"));
        var build = MultiDayDayBuilder.Build(json, Verdict(json, Listed(Free100, D23), Listed(Im100, D23)), [],
            [new("01:00.04", 2012, ["29.00", "31.04"]), new("01:00.04", 2012, ["28.00", "32.04"])]);

        Assert.Equal(0, build.SplitsAttached);
        Assert.Equal(2, build.Tails.Count(t => t.Kind == DayTailKinds.SplitAmbiguous));
        Assert.All(Rows(build), r => Assert.Null(Str(r, "time_split")));
        var tail = build.Tails.First(t => t.Kind == DayTailKinds.SplitAmbiguous);
        Assert.Equal((3, 1, "01:00.04"), (tail.Heat, tail.Lane, tail.Time));
    }

    [Fact]
    public void Heat_and_lane_or_event_title_resolve_the_ambiguity()
    {
        var json = Json(
            Row("100 free", "freestyle", "14", 3, 1, "A", "A", 2012, "01:00.04"),
            Row("100 im", "individual_medley", "14", 2, 6, "B", "B", 2012, "01:00.04"));
        var verdict = Verdict(json, Listed(Free100, D23), Listed(Im100, D23));

        var byLane = MultiDayDayBuilder.Build(json, verdict, [],
            [new("01:00.04", 2012, ["29.00", "31.04"], Heat: 3, Lane: 1), new("01:00.04", 2012, ["28.00", "32.04"], Heat: 2, Lane: 6)]);
        Assert.Equal("29.00;31.04", Str(Rows(byLane)[0], "time_split"));
        Assert.Equal("28.00;32.04", Str(Rows(byLane)[1], "time_split"));
        Assert.DoesNotContain(byLane.Tails, t => t.Kind == DayTailKinds.SplitAmbiguous);

        var byTitle = MultiDayDayBuilder.Build(json, verdict, [],
            [new("01:00.04", 2012, ["29.00", "31.04"], Event: "100  free"), new("01:00.04", 2012, ["28.00", "32.04"], Event: "100 im")]);
        Assert.Equal("29.00;31.04", Str(Rows(byTitle)[0], "time_split"));
        Assert.Equal("28.00;32.04", Str(Rows(byTitle)[1], "time_split"));
    }

    [Fact]
    public void Missing_split_goes_to_tails_and_fifty_metres_wants_none()
    {
        var json = Json(
            Row("100 free", "freestyle", "14", 4, 4, "A", "A", 2012, "00:54.97"),
            Row("50 free", "freestyle", "14", 1, 4, "A", "A", 2012, "00:25.00", len: "50"));
        var build = MultiDayDayBuilder.Build(json,
            Verdict(json, Listed(Free100, D23), Listed(MultiDayEventKey.Of("freestyle", "50", "female", "14"), D23)), [], []);

        Assert.Equal(1, build.SplitsWanted);
        var tail = Assert.Single(build.Tails, t => t.Kind == DayTailKinds.SplitMissing);
        Assert.Equal((4, 4), (tail.Heat, tail.Lane));
    }

    [Fact]
    public void Name_follows_start_list_card_in_rows_without_a_pair_too()
    {
        // Утро сшивается с листом по дорожке; вечерний финал того же пловца пары в листе не имеет.
        var json = Json(
            Row("100 free", "freestyle", "14", 1, 4, "Smit", "Ann", 2012, "01:00.68"),
            Row("100 free F", "freestyle", "13-99", 2, 3, "Smit", "Ann", 2012, "01:00.10"),
            Row("100 free F", "freestyle", "13-99", 2, 4, "Smit", "Ann", 2010, "01:01.10"));
        var build = MultiDayDayBuilder.Build(json,
            Verdict(json, Listed(Free100, D23), Listed(Free100Evening, D23, ResultRounds.Final)),
            [new(Free100, 1, 4, 77, "Smith", "Ann", 2012)], []);

        var rows = Rows(build);
        Assert.Equal("Smith", Str(rows[0], "last_name"));
        Assert.Equal("Smith", Str(rows[1], "last_name"));
        Assert.Equal("Smit", Str(rows[2], "last_name")); // тёзка другого года — другой человек
        Assert.Equal(1, build.NamesChanged);
        Assert.Contains("#77", Assert.Single(build.Tails, t => t.Kind == DayTailKinds.NameChanged).Reason);
    }

    [Fact]
    public void Different_birth_year_on_the_lane_keeps_the_protocol_name()
    {
        var json = Json(Row("100 free", "freestyle", "14", 1, 4, "Smit", "Ann", 2012, "01:00.68"),
            Row("100 im", "individual_medley", "14", 1, 4, "A", "A", 2012, "01:10.00", date: "24/12/2026"));
        var build = MultiDayDayBuilder.Build(json, Verdict(json, Listed(Free100, D23), Listed(Im100, D24)),
            [new(Free100, 1, 4, 77, "Jones", "Eve", 2011)], []);

        Assert.Equal("Smit", Str(Rows(build).Single(), "last_name"));
        Assert.Equal(0, build.NamesChanged);
        Assert.Single(build.Tails, t => t.Kind == DayTailKinds.YearMismatch);
    }

    [Fact]
    public void Relay_gets_the_card_name_in_all_three_places()
    {
        var relay = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["event"] = "4X50", ["date"] = "23/12/2026", ["event_style_name"] = "individual_medley",
            ["event_style_len"] = "4X50", ["event_style_gender"] = "female", ["event_category"] = "13-99",
            ["heat"] = 1, ["lane"] = 4, ["last_name"] = "Smit", ["first_name"] = "Ann", ["birth_year"] = 2012,
            ["time"] = "01:46.43", ["time_fail"] = false, ["is_relay"] = true,
            ["relay_swimmers_name"] = "Ann Smit, Eve Jones",
            ["relay_swimmers"] = new object[]
            {
                new Dictionary<string, object?> { ["order"] = 1, ["last_name"] = "Smit", ["first_name"] = "Ann", ["birth_year"] = 2012 },
                new Dictionary<string, object?> { ["order"] = 2, ["last_name"] = "Jones", ["first_name"] = "Eve", ["birth_year"] = 2011 },
            },
        });
        var json = Json(Row("100 free", "freestyle", "14", 1, 4, "Smit", "Ann", 2012, "01:00.68"), relay,
            Row("100 im", "individual_medley", "14", 1, 4, "A", "A", 2012, "01:10.00", date: "24/12/2026"));
        var build = MultiDayDayBuilder.Build(json, Verdict(json, Listed(Free100, D23), Listed(Im100, D24)),
            [new(Free100, 1, 4, 77, "Smith", "Ann", 2012)], []);

        var row = Rows(build).Single(r => r.GetProperty("is_relay").GetBoolean());
        Assert.Equal("Smith", Str(row, "last_name"));
        Assert.Equal("Smith", Str(row.GetProperty("relay_swimmers")[0], "last_name"));
        Assert.Equal("Jones", Str(row.GetProperty("relay_swimmers")[1], "last_name"));
        Assert.Equal("Ann Smith, Eve Jones", Str(row, "relay_swimmers_name"));
        Assert.Null(Str(row, "round")); // эстафете раунд не ставим
    }

    [Fact]
    public void Tail_reads_as_one_line_for_the_next_day_check() =>
        Assert.Equal("[split-missing] 100 free, заплыв 4, дорожка 4, 00:54.97: в файле промежуточных пары нет",
            new DayTail(DayTailKinds.SplitMissing, "100 free", "в файле промежуточных пары нет", 4, 4, "00:54.97").ToString());
}
