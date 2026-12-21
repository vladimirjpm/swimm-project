using Swimm.Parsing.Parsers.SplashMeetManager;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Самопроверки и отчёт сверки протокола Splash Meet Manager (docs/plans/swim4you-parser-plan.md, шаг 2).
/// Модель собрана руками, фамилии выдуманы — настоящих протоколов в репозитории нет.
/// </summary>
public class SplashMeetCheckTests
{
    private static SplashMeet Meet(params SplashEvent[] events)
    {
        var meet = new SplashMeet { SplashVersion = "11.62141", PoolLengthMeters = 25, PageCount = 3 };
        meet.Events.AddRange(events);
        return meet;
    }

    private static SplashEvent Event(int number = 1, int? relayLegs = null, params SplashResultBase[] rows)
    {
        var ev = new SplashEvent
        {
            Number = number, Gender = "Девочки", DistanceMeters = 50, RelayLegs = relayLegs,
            Stroke = "Баттерфляй", AgeGroup = "Девушки 11-12 лет", FirstPage = 1,
        };
        ev.Results.AddRange(rows.OfType<SplashResult>());
        ev.Relays.AddRange(rows.OfType<SplashRelayResult>());
        return ev;
    }

    private static SplashResult Row(int? place, string lastName, string time, string? status = null, bool shared = false, int page = 1)
    {
        var r = new SplashResult
        {
            Place = place, Status = status, PlaceShared = shared, Page = page,
            LastName = lastName, FirstName = "Анна", FullName = lastName.Length == 0 ? "" : lastName + " Анна",
            Team = "СШ \"Проба\"", BirthYear = 2008,
        };
        if (time.Length > 0)
        {
            r.Time = time;
            r.TimeCentis = SplashResultsParser.Centis(time);
        }
        return r;
    }

    private static SplashSplit Split(int meters, string cumulative) =>
        new(meters, cumulative, SplashResultsParser.Centis(cumulative), null, null);

    [Fact]
    public void CleanMeet_NoFindings_CountersAdded()
    {
        var first = Row(1, "ПЕРВАЯ", "31.81");
        first.Splits.AddRange([Split(25, "14.35"), Split(50, "31.81")]);
        first.SeriesRecord = true;
        var relay = new SplashRelayResult { Place = 1, EntryName = "СШ \"Проба\" 1", Team = "СШ \"Проба\"", Time = "2:08.51", TimeCentis = 12851, Page = 3 };
        for (var i = 1; i <= 4; i++) relay.Legs.Add(new SplashRelayLeg(i, "УЧАСТНИЦА " + i, 2008, null, "32.00", 3200));
        relay.Splits.Add(Split(200, "2:08.51"));

        var report = SplashMeetCheck.Run(Meet(
            Event(1, null,
                first,
                Row(2, "ВТОРАЯ", "32.00", shared: true),
                Row(2, "ТРЕТЬЯ", "32.00", shared: true),
                Row(4, "ЧЕТВЁРТАЯ", "32.40"),
                Row(null, "ПЯТАЯ", "", status: "DSQ"),
                Row(null, "ШЕСТАЯ", "", status: "DNS"),
                Row(null, "СЕДЬМАЯ", "", status: "DNS"),
                Row(null, "ВОСЬМАЯ", "33.00", status: "EXH")),
            Event(2, 4, relay)));

        Assert.Empty(report.Findings);
        Assert.True(report.IsClean);
        Assert.Equal((2, 8, 1, 3), (report.Events, report.Results, report.Relays, report.Splits));
        Assert.Equal((2, 1), (report.SharedPlaceRows, report.SeriesRecords));
        Assert.Equal((1, 2, 1), (report.StatusCount("DSQ"), report.StatusCount("DNS"), report.StatusCount("EXH")));
        Assert.Equal(("11.62141", 25, 3), (report.SplashVersion, report.PoolLengthMeters, report.PageCount));
    }

    [Fact]
    public void LastSplit_DiffersFromTime_IsFound()
    {
        var r = Row(1, "ПЕРВАЯ", "31.81", page: 7);
        r.Splits.AddRange([Split(25, "14.35"), Split(50, "31.80")]);

        var f = Assert.Single(SplashMeetCheck.Run(Meet(Event(5, null, r))).Findings);

        Assert.Equal((SplashMeetCheck.LastSplit, 7, 5), (f.Check, f.Page, f.EventNumber));
        Assert.Contains("ПЕРВАЯ Анна", f.Row);
        Assert.Contains("31.80 ≠ результат 31.81", f.Message);
    }

    /// <summary>Руза 2021/2022: отрезки не сошлись, итог отсечки пустой — сравнивать нечего, это уже замечание парсера.</summary>
    [Fact]
    public void LastSplit_WithoutCumulative_IsNotCompared()
    {
        var r = Row(1, "ПЕРВАЯ", "33.33");
        r.Splits.AddRange([new SplashSplit(25, null, null, "15.38", 1538), new SplashSplit(50, null, null, "17.00", 1700)]);

        Assert.Empty(SplashMeetCheck.Run(Meet(Event(1, null, r))).Findings);
    }

    [Fact]
    public void SkippedPlace_IsFound_SharedPlaceIsNot()
    {
        var report = SplashMeetCheck.Run(Meet(
            // делёж: 1, 2, 2, 4 — номер 3 пропущен законно
            Event(1, null, Row(1, "ПЕРВАЯ", "31.00"), Row(2, "ВТОРАЯ", "32.00", shared: true), Row(2, "ТРЕТЬЯ", "32.00", shared: true), Row(4, "ЧЕТВЁРТАЯ", "33.00")),
            // пропуск: 1, 3 — строку парсер потерял
            Event(2, null, Row(1, "ПЯТАЯ", "31.00"), Row(3, "ШЕСТАЯ", "33.00", page: 2))));

        var f = Assert.Single(report.Findings);
        Assert.Equal((SplashMeetCheck.PlaceOrder, 2, 2), (f.Check, f.Page, f.EventNumber));
        Assert.Contains("ждали место 2, стоит 3", f.Message);
    }

    /// <summary>В каждой возрастной подгруппе места свои, с первого.</summary>
    [Fact]
    public void Places_AreCheckedPerSubgroup()
    {
        var a1 = Row(1, "ПЕРВАЯ", "35.00"); a1.AgeSubgroup = "Девушки (9-10 лет)";
        var a2 = Row(2, "ВТОРАЯ", "36.00"); a2.AgeSubgroup = "Девушки (9-10 лет)";
        var b1 = Row(1, "ТРЕТЬЯ", "31.00"); b1.AgeSubgroup = "Девушки (11-13 лет)";

        Assert.Empty(SplashMeetCheck.Run(Meet(Event(1, null, a1, a2, b1))).Findings);
    }

    [Fact]
    public void ResultWithoutLastName_OrTeam_IsFound()
    {
        var noTeam = Row(2, "ВТОРАЯ", "32.00");
        noTeam.Team = "";

        var report = SplashMeetCheck.Run(Meet(Event(1, null, Row(1, "", "31.81"), noTeam)));

        Assert.Equal([SplashMeetCheck.NameOrTeam, SplashMeetCheck.NameOrTeam], report.Findings.Select(f => f.Check));
        Assert.False(report.IsClean);
    }

    [Fact]
    public void TimeWithoutPlaceAndStatus_IsFound()
    {
        var f = Assert.Single(SplashMeetCheck.Run(Meet(Event(1, null, Row(null, "ПЕРВАЯ", "31.81")))).Findings);
        Assert.Equal(SplashMeetCheck.TimeWithoutPlace, f.Check);
    }

    [Fact]
    public void RelayWithTime_WrongLegCount_IsFound_DsqRelayIsNot()
    {
        var short3 = new SplashRelayResult { Place = 1, EntryName = "СШ \"Проба\" 1", Team = "СШ \"Проба\"", Time = "2:08.51", TimeCentis = 12851 };
        for (var i = 1; i <= 3; i++) short3.Legs.Add(new SplashRelayLeg(i, "УЧАСТНИЦА " + i, 2008, null, null, null));
        var dsq = new SplashRelayResult { Status = "DSQ", EntryName = "СШ \"Проба\" 2", Team = "СШ \"Проба\"" };

        var f = Assert.Single(SplashMeetCheck.Run(Meet(Event(25, 4, short3, dsq))).Findings);

        Assert.Equal(SplashMeetCheck.RelayLegs, f.Check);
        Assert.Contains("участников 3, этапов 4", f.Message);
    }

    [Fact]
    public void MissingVersion_AndEventWithoutStroke_AreFound()
    {
        var meet = new SplashMeet { PoolLengthMeters = 25 };
        meet.Events.Add(new SplashEvent { Number = 9, Gender = "Девочки", DistanceMeters = 50, Stroke = "", FirstPage = 4 });

        var report = SplashMeetCheck.Run(meet);

        Assert.Equal([SplashMeetCheck.Version, SplashMeetCheck.EventHeader], report.Findings.Select(f => f.Check));
        Assert.Equal((4, 9), (report.Findings[1].Page, report.Findings[1].EventNumber));
    }

    // ── отчёт текстом ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Writer_PrintsCounters_UnparsedText_GroupedWarnings_Findings_AndFailedFile()
    {
        var bad = Row(1, "ПЕРВАЯ", "31.81", page: 7);
        bad.Splits.Add(Split(50, "31.80"));
        var meet = Meet(Event(5, null, bad, Row(null, "ВТОРАЯ", "", status: "DSQ")));
        meet.Unparsed.Add(new SplashNote(2, "что-то постороннее", "в таблице: не результат, не отсечки, не подзаголовок"));
        meet.Warnings.Add(new SplashNote(3, "— ТРЕТЬЯ Анна 35.09", "место без номера при другом времени, чем строкой выше (35.08 / 35.09)"));
        meet.Warnings.Add(new SplashNote(4, "— ЧЕТВЁРТАЯ Анна 47.70", "место без номера при другом времени, чем строкой выше (47.65 / 47.70)"));

        var text = SplashReportWriter.Write(
        [
            new SplashFileReport("2020/test.pdf", SplashMeetCheck.Run(meet), null),
            new SplashFileReport("2020/broken.pdf", null, "InvalidOperationException: не PDF"),
        ], examples: 1);

        Assert.Contains("Файлов: 2, не прочитано: 1, непонятых строк: 1, замечаний парсера: 2, расхождений самопроверок: 1.", text);
        // строка сводной таблицы: стр., дистанций, личных, эстафет, отсечек, делёж, РС, DSQ, DNS, EXH, непонятых, замечаний, расхождений
        Assert.Contains("| 2020/test.pdf | 3 | 1 | 2 | 0 | 1 | 0 | 0 | 1 | 0 | 0 | 1 | 2 | 1 |", text);
        Assert.Contains("| 2020/broken.pdf | **не прочитан**", text);
        Assert.Contains("- стр. 2: `что-то постороннее` — в таблице", text);
        Assert.Contains("- 2 × место без номера при другом времени, чем строкой выше", text);
        Assert.Contains("(35.08 / 35.09)", text);
        Assert.DoesNotContain("(47.65 / 47.70)", text);     // примеров просили один
        Assert.Contains("… ещё 1", text);
        Assert.Contains("- 1 × последняя отсечка не равна результату", text);
        Assert.Contains("стр. 7, дистанция 5:", text);
        Assert.Contains("**Не прочитан:** InvalidOperationException: не PDF", text);
    }

    [Theory]
    [InlineData("место без номера при другом времени, чем строкой выше (35.08 / 35.09)", "место без номера при другом времени, чем строкой выше")]
    [InlineData("в хвосте строки — «XYZ»", "в хвосте строки")]
    [InlineData("отрезки в сумме не дают итоговое время (пропущены отсечки)", "отрезки в сумме не дают итоговое время")]
    [InlineData("результат без фамилии", "результат без фамилии")]
    public void ReasonKind_DropsRowDetails(string reason, string expected) =>
        Assert.Equal(expected, SplashReportWriter.ReasonKind(reason));
}
