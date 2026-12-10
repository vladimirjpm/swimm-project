using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Чистые правила ночи :2053 (этап 2б): почему ночь не идёт, минимальный остаток шага, прогноз, итог строкой.</summary>
public class LogligNightRulesTests
{
    [Fact]
    public void NotRunning_Level1_Switch_Block_InThatOrder()
    {
        var until = new DateTime(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(LogligNightRules.LevelOneText, LogligNightRules.NotRunning(1, false, until));
        Assert.Contains("выключен", LogligNightRules.NotRunning(2, false, until));
        Assert.Equal("loglig.com:2053 закрыт до 16.12 02:00 (Израиль)", LogligNightRules.NotRunning(2, true, until));
        Assert.Null(LogligNightRules.NotRunning(3, true, null));
    }

    [Theory]
    [InlineData(Loglig2053Rows.Verify, 3)]
    [InlineData(Loglig2053Rows.Scale, 24)]
    [InlineData(Loglig2053Rows.HeatPages, 1)]
    [InlineData(Loglig2053Rows.ClubNew, 1)]
    public void MinRoom(string row, int expected) => Assert.Equal(expected, LogligNightRules.MinRoom(row));

    [Fact]
    public void Table_DefaultsForNightRows_NoStage_Scale24()
    {
        foreach (var row in LogligNightRules.Rows) Assert.Null(Loglig2053Rows.Get(row).Stage);
        var scale = Loglig2053Rows.Get(Loglig2053Rows.Scale);
        Assert.Equal((0, 24, 24), (scale.L1, scale.L2, scale.L3));
    }

    [Fact]
    public void Forecast_MinOfRoomAndWork_Level1Zero()
    {
        var counts = new LogligNightQueueCounts(Live: 3, Partial: 1, GaveUp: 0, Done: 0, PagesPlanned: 10, Unplanned: 1,
            LiveScale: 0, LiveGender: 1, Candidates: 4, Suggestions: 2);
        Assert.Equal(10 + 16 + 4 + 2, LogligForecastRules.NightWork(counts));
        Assert.Equal(32, LogligForecastRules.NightRequests(2, Loglig2053Table.Default, 60, counts));   // работы меньше остатка
        Assert.Equal(20, LogligForecastRules.NightRequests(2, Loglig2053Table.Default, 20, counts));   // потолок дня меньше
        Assert.Equal(0, LogligForecastRules.NightRequests(1, Loglig2053Table.Default, 30, counts));
        Assert.Equal(59, LogligForecastRules.NightRequests(2, Loglig2053Table.Default, 80,
            counts with { LiveScale = 5 }));                                                          // сумма чисел видов 2+20+10+3+24
    }

    [Fact]
    public void Summary_OneLine()
    {
        var steps = new[]
        {
            new LogligNightStepReport(Loglig2053Rows.ClubNew, 2, "клуб 2 из 5"),
            LogligNightRules.NotReached(Loglig2053Rows.Verify, "остаток 2, нужно от 3"),
        };
        var r = new LogligNightReport(new LogligNightEnqueueReport(1, 0, 0, 2), null, 2, steps, null, 4);
        Assert.Equal("запросов 2 · поставлено 1 · клуб 2 из 5 · проверка id: не дошли — остаток 2, нужно от 3 · в очереди 4 · без loglig-id 2 дн.",
            JobRunSummaries.LogligRowsNight(r));
    }
}
