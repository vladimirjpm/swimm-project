using System;
using System.Collections.Generic;
using System.Linq;
using Swimm.Application.Mapping.MultiDay;
using Swimm.Domain;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Многодневка, М1: «файл → дни, готов ли день» (docs/plans/multiday-auto-import-plan.md §3). Случаи — с
/// чемпионата 16923, 22–23.12.2026 (docs/tasks/multiday-m1-dry-run-16923.md).
/// </summary>
public class MultiDayRulesTests
{
    private static readonly DateOnly D22 = new(2026, 12, 22), D23 = new(2026, 12, 23), D24 = new(2026, 12, 24);
    private static readonly HashSet<DateOnly> None = [];

    private static MultiDayEventKey Key(string style, string len, string gender, string cat) =>
        MultiDayEventKey.Of(style, len, gender, cat);

    private static readonly MultiDayEventKey Free100G14 = Key("freestyle", "100", "female", "14");
    private static readonly MultiDayEventKey Breast50G14 = Key("breaststroke", "50", "female", "14");
    private static readonly MultiDayEventKey Free100Adult = Key("freestyle", "100", "female", "19-99");
    private static readonly MultiDayEventKey Free100Evening = Key("freestyle", "100", "female", "13-99");
    private static readonly MultiDayEventKey Relay = Key("individual_medley", "4X50", "female", "13-99");
    private static readonly MultiDayEventKey Shabbat = Key("freestyle", "400", "mix", "mix-shabbat");

    private static MultiDayRow Swam(MultiDayEventKey key, DateOnly date, int heat = 1, bool relay = false) =>
        new(key, key.ToString(), date, relay, heat, "01:02.34", false, null);

    private static MultiDayRow Ns(MultiDayEventKey key, DateOnly date, int heat = 1, bool relay = false) =>
        new(key, key.ToString(), date, relay, heat, "", true, "NS");

    private static MultiDayStartListEvent Listed(
        MultiDayEventKey key, DateOnly day, string round = ResultRounds.TimedFinal, int no = 1, bool confirmed = true) =>
        new(key, no, day, round, 10, confirmed);

    private static MultiDayVerdict Day(IReadOnlyList<MultiDayVerdict> all, DateOnly day) => all.Single(v => v.Day == day);

    [Fact]
    public void Category_is_the_same_for_pdf_and_start_list()
    {
        Assert.Equal(Key("freestyle", "1500", "female", "13-99"), Key("Freestyle", "1500", "female", "נשים 13-99"));
        Assert.Equal(Key("breaststroke", "50", "female", "14"), Key("breaststroke", "50", "female", "בנות 14"));
        // У смешанного заплыва пол в листе «none», в PDF «mix» — в ключ не идёт.
        Assert.Equal(Shabbat, Key("freestyle", "400", "none", "שומרי שבת מיקס"));
    }

    [Fact]
    public void Swum_day_is_ready_and_later_day_is_not()
    {
        var v = MultiDayRules.Evaluate(
            [Swam(Free100G14, D23), Ns(Free100G14, D23), Ns(Breast50G14, D24)],
            [Listed(Free100G14, D23), Listed(Breast50G14, D24)], None, None);

        Assert.Equal(MultiDayStates.Ready, Day(v, D23).State);
        Assert.False(Day(v, D23).Incomplete);
        Assert.True(Day(v, D23).Events.Single().Take);
        Assert.Equal(MultiDayStates.NotReady, Day(v, D24).State);
        Assert.Contains("не проплыто событий: 1 из 1", Day(v, D24).Reasons.Single());
    }

    [Fact]
    public void Event_printed_on_wrong_day_goes_to_start_list_day()
    {
        // №49: в PDF дата 23.12, плывут 24.12. По дате PDF 23.12 не стал бы готовым никогда.
        var v = MultiDayRules.Evaluate(
            [Swam(Free100G14, D23), Ns(Breast50G14, D23), Ns(Free100Adult, D24)],
            [Listed(Free100G14, D23), Listed(Breast50G14, D24, no: 49), Listed(Free100Adult, D24)], None, None);

        Assert.Equal(MultiDayStates.Ready, Day(v, D23).State);
        Assert.Single(Day(v, D23).Events);
        var moved = Day(v, D24).Events.Single(e => e.Key == Breast50G14);
        Assert.Equal(D23, moved.MovedFrom);
        Assert.Contains(Day(v, D24).Notes, n => n.Kind == DayTailKinds.EventMoved);
    }

    [Fact]
    public void Day_in_db_is_not_taken_again()
    {
        var v = MultiDayRules.Evaluate(
            [Swam(Free100G14, D22), Swam(Breast50G14, D23)],
            [Listed(Free100G14, D22), Listed(Breast50G14, D23)], new HashSet<DateOnly> { D22 }, None);

        Assert.Equal(MultiDayStates.InDb, Day(v, D22).State);
        Assert.Equal(MultiDayStates.Ready, Day(v, D23).State);
    }

    [Fact]
    public void Single_date_file_is_never_split()
    {
        var v = MultiDayRules.Evaluate([Swam(Free100G14, D23)], [Listed(Free100G14, D23)], None, None);
        Assert.Equal(MultiDayStates.NotReady, v.Single().State);
        Assert.Contains("одна дата", v.Single().Reasons[0]);
    }

    [Fact]
    public void Event_with_less_than_half_times_is_left_to_human()
    {
        // «400 שומרי שבת»: 2 времени из 9 в одном заплыве — «проплыто», но 7 неявок были бы ложными.
        var rows = new List<MultiDayRow> { Swam(Free100G14, D22), Swam(Shabbat, D22), Swam(Shabbat, D22), Swam(Breast50G14, D23) };
        rows.AddRange(Enumerable.Range(0, 7).Select(_ => Ns(Shabbat, D22)));

        var day = Day(MultiDayRules.Evaluate(rows,
            [Listed(Free100G14, D22), Listed(Shabbat, D22, no: 500), Listed(Breast50G14, D23)], None, None), D22);

        Assert.Equal(MultiDayStates.Ready, day.State);
        Assert.True(day.Incomplete);
        var skipped = day.Events.Single(e => e.Key == Shabbat);
        Assert.True(skipped.Finished);
        Assert.False(skipped.Take);
        Assert.Contains(day.Notes, n => n.Kind == DayTailKinds.EventSkipped && n.Reason.Contains("2 из 9"));
    }

    [Fact]
    public void Official_marks_do_not_make_an_event_doubtful()
    {
        // Одно время и три DQ: строки с отметкой судьи в «половину» не входят.
        var rows = new List<MultiDayRow>
        {
            Swam(Free100G14, D23),
            new(Free100G14, "t", D23, false, 1, "", true, "DQ / SW 7.1"),
            new(Free100G14, "t", D23, false, 1, "", true, "DQ"),
            new(Free100G14, "t", D23, false, 1, "", true, "DNS"),
            Swam(Breast50G14, D24),
        };
        var day = Day(MultiDayRules.Evaluate(rows, [Listed(Free100G14, D23), Listed(Breast50G14, D24)], None, None), D23);
        Assert.True(day.Events.Single().Take);
    }

    [Fact]
    public void Withdrawn_start_list_event_missing_in_pdf_does_not_hold_the_day()
    {
        // №56: одна заявка от прошлого забора, в PDF события нет вовсе.
        var v = MultiDayRules.Evaluate(
            [Swam(Free100G14, D23), Swam(Breast50G14, D24)],
            [Listed(Free100G14, D23), Listed(Breast50G14, D24), Listed(Free100Adult, D24, no: 56, confirmed: false)],
            None, None);

        Assert.Equal(MultiDayStates.Ready, Day(v, D24).State);
        Assert.Contains(Day(v, D24).Notes, n => n.Kind == DayTailKinds.EventMissingInPdf && n.Event.Contains("№56"));
    }

    [Fact]
    public void Fresh_start_list_event_missing_in_pdf_means_file_is_incomplete()
    {
        var v = MultiDayRules.Evaluate(
            [Swam(Free100G14, D23), Swam(Breast50G14, D24)],
            [Listed(Free100G14, D23), Listed(Breast50G14, D24), Listed(Free100Adult, D24, no: 56)], None, None);

        Assert.Equal(MultiDayStates.NotReady, Day(v, D24).State);
        Assert.Contains("нет в PDF", Day(v, D24).Reasons.Single());
    }

    [Fact]
    public void Morning_start_list_holds_the_day_until_evening_finals_arrive()
    {
        var rows = new[] { Swam(Free100Adult, D23), Swam(Free100Evening, D23), Swam(Breast50G14, D24) };
        var list = new[] { Listed(Free100Adult, D23, ResultRounds.Prelim), Listed(Breast50G14, D24) };

        var morning = Day(MultiDayRules.Evaluate(rows, list, None, new HashSet<DateOnly> { D23 }), D23);
        Assert.Equal(MultiDayStates.NotReady, morning.State);
        Assert.Contains("вечерний лист", morning.Reasons.Single());

        var evening = Day(MultiDayRules.Evaluate(rows,
            [.. list, Listed(Free100Evening, D23, ResultRounds.Final, no: 803)], None, None), D23);
        Assert.Equal(MultiDayStates.Ready, evening.State);
        Assert.All(evening.Events, e => Assert.True(e.Take));
    }

    [Fact]
    public void Relay_absent_from_start_list_is_taken_and_unswum_relay_marks_day_incomplete()
    {
        var swum = Day(MultiDayRules.Evaluate(
            [Swam(Free100G14, D23), Swam(Relay, D23, relay: true), Swam(Breast50G14, D24)],
            [Listed(Free100G14, D23), Listed(Breast50G14, D24)], None, None), D23);
        Assert.True(swum.Events.Single(e => e.IsRelay).Take);
        Assert.False(swum.Incomplete);

        var pending = Day(MultiDayRules.Evaluate(
            [Swam(Free100G14, D23), Ns(Relay, D23, relay: true), Swam(Breast50G14, D24)],
            [Listed(Free100G14, D23), Listed(Breast50G14, D24)], None, None), D23);
        Assert.Equal(MultiDayStates.Ready, pending.State);
        Assert.True(pending.Incomplete);
        Assert.False(pending.Events.Single(e => e.IsRelay).Take);
    }

    [Fact]
    public void Individual_event_outside_start_list_is_not_taken()
    {
        var day = Day(MultiDayRules.Evaluate(
            [Swam(Free100G14, D23), Swam(Free100Adult, D23), Swam(Breast50G14, D24)],
            [Listed(Free100G14, D23), Listed(Breast50G14, D24)], None, None), D23);
        Assert.False(day.Events.Single(e => e.Key == Free100Adult).Take);
        Assert.True(day.Incomplete);
    }

    [Theory]
    [InlineData(ResultRounds.TimedFinal, "final")] // юниоры и взрослые без вечернего финала (800, 1500)
    [InlineData(ResultRounds.Final, "final")]
    [InlineData(ResultRounds.Prelim, "prelim")]
    public void Heat_type_follows_start_list_round(string round, string heatType) =>
        Assert.Equal((round, heatType), MultiDayRules.RoundFor(round));

    [Fact]
    public void Rows_are_read_from_parser_json()
    {
        const string json = """
            [{"event":"100 חופשי - בנות 14","date":"23/12/2026","event_style_name":"freestyle","event_style_len":"100",
              "event_style_gender":"female","event_category":"14","heat":2,"time":"01:00.68","time_fail":false,"is_relay":false},
             {"event":"x","date":"","event_style_name":"freestyle","event_style_len":"100"}]
            """;
        var row = Assert.Single(MultiDayRules.RowsFromJson(json));
        Assert.Equal(Free100G14, row.Key);
        Assert.Equal(D23, row.Date);
        Assert.Equal(2, row.Heat);
    }
}
