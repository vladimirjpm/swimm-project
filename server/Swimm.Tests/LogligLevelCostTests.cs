using Swimm.Application.Mapping;
using Xunit;
using Xunit.Abstractions;

namespace Swimm.Tests;

/// <summary>
/// «Запросов к :2053 на одно соревнование» по уровням (loglig-request-levels-plan §5.5, §6.2-бис, В15): числа
/// считаются прогоном вымышленного старта теми же правилами, что ведут обход, и следуют за настройками.
/// </summary>
public class LogligLevelCostTests(ITestOutputHelper output)
{
    private static readonly StartListSweepOptions Defaults = StartListSweepOptions.Default;

    private void Dump(LogligLevelCostTable t)
    {
        foreach (var r in t.Rows) output.WriteLine($"{r.Label,-36} checks {r.Checks,-6} 1d {r.OneDay,-8} {t.Days}d {r.MultiDay,-8} {r.When}");
        output.WriteLine($"итого 1d {t.TotalOneDay}  {t.Days}d {t.TotalMultiDay}");
    }

    [Fact]
    public void Level_one_defaults_nine_per_one_day_competition()
    {
        var t = LogligLevelCost.PerCompetition(1, Defaults, daysAhead: 14, days: 3);
        Dump(t);
        Assert.Equal(new[] { "за 3 дн.", "за 2 дн.", "за 1 день", "день старта", "вечер результатов (results-auto)" },
            t.Rows.Select(r => r.Label));
        Assert.Equal(new[] { 1, 2, 2, 1, 1 }, t.Rows.Select(r => r.Checks.Max));
        Assert.Equal(new CostRange(9, 9), t.TotalOneDay);
        Assert.Equal(new CostRange(21, 21), t.TotalMultiDay);      // 6 × 3 + 3
    }

    [Fact]
    public void Five_day_meet_on_level_one()
    {
        Assert.Equal(new CostRange(33, 33), LogligLevelCost.PerCompetition(1, Defaults, 14, 5).TotalMultiDay);
    }

    [Fact]
    public void Level_one_follows_its_settings()
    {
        var o = Defaults with { L1NearSlots = "6,12,20", L1WindowDays = 4 };
        var t = LogligLevelCost.PerCompetition(1, o, 14, 1);
        Dump(t);
        // за 4 дня — 1, за 3 — 1, за 2 и 1 — по 3, день старта — 1, results-auto — 3.
        Assert.Equal(new CostRange(12, 12), t.TotalOneDay);
    }

    [Fact]
    public void Level_two_is_a_range_and_far_above_level_one()
    {
        var t = LogligLevelCost.PerCompetition(2, Defaults, 14, 3);
        Dump(t);
        Assert.True(t.TotalOneDay.Min < t.TotalOneDay.Max);
        Assert.InRange(t.TotalOneDay.Min, 35, 60);
        Assert.InRange(t.TotalOneDay.Max, 60, 100);
        Assert.Contains(t.Rows, r => r.Label == "регламент");
        // За 14…4 дня — раз в сутки, 11 дней.
        Assert.Equal(new CostRange(11, 11), t.Rows[0].Checks);
    }

    [Fact]
    public void Level_two_interval_setting_changes_the_numbers()
    {
        var slower = Defaults with { NearNoSeedIntervalHours = 12, NearSeededIntervalHours = 12 };
        Assert.True(LogligLevelCost.PerCompetition(2, slower, 14, 1).TotalOneDay.Max
                    < LogligLevelCost.PerCompetition(2, Defaults, 14, 1).TotalOneDay.Max);
    }
}
