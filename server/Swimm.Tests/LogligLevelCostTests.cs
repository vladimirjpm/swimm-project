using Swimm.Application.Mapping;
using Xunit;
using Xunit.Abstractions;

namespace Swimm.Tests;

/// <summary>
/// «Обязательных запросов к :2053 на одно соревнование» — одна таблица на все уровни (loglig-week-budget-plan §8): числа
/// считаются прогоном вымышленного старта теми же правилами, что ведут обход, и следуют за настройками слотов.
/// results-auto — 4–6 запросов за заход (программа, регламент, зачёт; ResultsAutoRowCost), многодневку он не качает.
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
    public void Defaults_six_sl_plus_results_auto_per_one_day_competition()
    {
        var t = LogligLevelCost.PerCompetition(Defaults, daysAhead: 14, days: 3);
        Dump(t);
        Assert.Equal(new[] { "за 3 дн.", "за 2 дн.", "за 1 день", "день старта", "вечер результатов (results-auto)" },
            t.Rows.Select(r => r.Label));
        Assert.Equal(new[] { 1, 2, 2, 1, 1 }, t.Rows.Select(r => r.Checks.Max));
        Assert.Equal(new CostRange(9, 9), t.TotalOneDay);          // 6 SL + 3 results-auto
        Assert.Equal(new CostRange(18, 18), t.TotalMultiDay);      // 6 × 3 SL; многодневку results-auto не качает
        Assert.DoesNotContain(t.Rows, r => r.Label == "регламент");
    }

    [Fact]
    public void Results_auto_row_cost_is_three()
    {
        // Шаг 1д: программа и регламент — по одному запросу на заход, плюс зачёт.
        Assert.Equal(new CostRange(3, 3), LogligLevelCost.ResultsAutoRowRequests);
        Assert.Equal(new LogligMandatory(Programme: 1, Regulation: 1, Standings: 1), ResultsAutoRowCost.For(regulationStored: true));
        Assert.Equal(new LogligMandatory(Programme: 1, Regulation: 1, Standings: 1), ResultsAutoRowCost.For(regulationStored: false));
    }

    [Fact]
    public void Five_day_meet()
    {
        Assert.Equal(new CostRange(30, 30), LogligLevelCost.PerCompetition(Defaults, 14, 5).TotalMultiDay);
    }

    [Fact]
    public void Follows_slot_settings()
    {
        var o = Defaults with { L1NearSlots = "6,12,20", L1WindowDays = 4 };
        var t = LogligLevelCost.PerCompetition(o, 14, 1);
        Dump(t);
        // за 4 дня — 1, за 3 — 1, за 2 и 1 — по 3, день старта — 1, results-auto — 3.
        Assert.Equal(new CostRange(12, 12), t.TotalOneDay);
    }

    [Fact]
    public void Interval_flag_in_options_is_ignored()
    {
        // Таблица одна на все уровни и считает слоты, даже если ей передали прежние интервалы.
        Assert.Equal(LogligLevelCost.PerCompetition(Defaults, 14, 1).TotalOneDay,
            LogligLevelCost.PerCompetition(StartListSweepOptions.Standard, 14, 1).TotalOneDay);
    }

    [Fact]
    public void Notes_tell_import_cards_by_level()
    {
        var t = LogligLevelCost.PerCompetition(Defaults, 14, 1);
        Assert.Contains(t.Notes, n => n.Contains("уровень 1: не запрашиваются; уровни 2–3: до 20 за импорт, в остаток дня"));
    }
}
