using Microsoft.Extensions.Caching.Memory;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>Таблица «вид запроса × уровень» (docs/plans/loglig-week-budget-plan.md §15): разбор, умолчания, виды, решение.</summary>
public class Loglig2053TableTests
{
    private static Uri U(string path) => new("https://loglig.com:2053" + path);

    [Fact]
    public void Default_text_round_trips_and_keys_fit_the_counter_column()
    {
        Assert.True(Loglig2053Table.TryParse(Loglig2053Table.DefaultText, out var table));
        Assert.Equal(Loglig2053Table.DefaultText, table.Format());
        Assert.All(Loglig2053Rows.All, r => Assert.True(r.Key.Length <= 16, r.Key));
        Assert.Equal(Loglig2053Rows.All.Count, Loglig2053Rows.All.Select(r => r.Key).Distinct().Count());
    }

    [Fact]
    public void Defaults_follow_the_levels()
    {
        var t = Loglig2053Table.Default;
        Assert.Equal(30, t.Quota(Loglig2053Rows.StartList, 1));
        Assert.Equal(0, t.Quota(Loglig2053Rows.ImportCard, 1));
        Assert.Equal(20, t.Quota(Loglig2053Rows.ImportCard, 2));
        Assert.Equal(0, t.Quota(Loglig2053Rows.Splits, 2));
        Assert.Equal(40, t.Quota(Loglig2053Rows.Splits, 3));
        Assert.Equal(2, t.Quota(Loglig2053Rows.ClubRepeat, 3));
    }

    [Fact]
    public void Partial_text_keeps_defaults_for_missing_rows()
    {
        Assert.True(Loglig2053Table.TryParse("scale=1:3/4/5", out var t));
        Assert.Equal(4, t.Quota(Loglig2053Rows.Scale, 2));
        Assert.Equal(30, t.Quota(Loglig2053Rows.StartList, 1));
        Assert.Equal(1, t.Priority(Loglig2053Rows.Scale));
        Assert.Equal(Loglig2053Rows.StartList, t.Ordered()[0].Key);   // при равном приоритете — порядок строк
        Assert.Equal(Loglig2053Rows.Scale, t.Ordered()[1].Key);
    }

    [Theory]
    [InlineData("nope=1:1/1/1")]
    [InlineData("sl=0:1/1/1")]
    [InlineData("sl=100:1/1/1")]
    [InlineData("sl=1:1/1")]
    [InlineData("sl=1:1/1/501")]
    [InlineData("sl=1:-1/1/1")]
    [InlineData("sl=1:1/1/1;sl=1:1/1/1")]
    [InlineData("sl")]
    public void Bad_text_is_rejected(string text)
    {
        Assert.False(Loglig2053Table.IsValid(text));
        var s = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        Assert.False(s.Update(Loglig2053Table.SettingKey, text));
    }

    [Fact]
    public void Row_is_the_purpose_when_tagged_else_by_address()
    {
        Assert.Equal(Loglig2053Rows.HeatPages, Loglig2053Rows.Of(U("/LeagueTable/AthleticsDisciplineResults/5"), null));
        Assert.Equal(Loglig2053Rows.Scale, Loglig2053Rows.Of(U("/LeagueTable/AthleticsDisciplineResults/5"), Loglig2053Rows.Scale));
        Assert.Equal(Loglig2053Rows.Other, Loglig2053Rows.Of(U("/Players/Details/7"), null));
        Assert.Equal(Loglig2053Rows.ImportCard, Loglig2053Rows.Of(U("/Players/Details/7"), Loglig2053Rows.ImportCard));
        Assert.Equal(Loglig2053Rows.StartList, Loglig2053Rows.Of(U("/LeagueTable/StartList/5"), "мусор"));
        Assert.Null(Loglig2053Rows.Of(new Uri("https://loglig.com/x.pdf"), Loglig2053Rows.Scale));

        using (Loglig2053Purpose.Begin(Loglig2053Rows.Scale))
        {
            Assert.Equal(Loglig2053Rows.Scale, Loglig2053Purpose.Current);
            using (Loglig2053Purpose.Begin(Loglig2053Rows.ImportCard)) { }
            Assert.Equal(Loglig2053Rows.Scale, Loglig2053Purpose.Current);
        }
        Assert.Null(Loglig2053Purpose.Current);
    }

    [Theory]
    // background, pull, quota, usedRow, used, reserve, cap
    [InlineData(true, false, 0, 0, 0, 0, 30, Loglig2053Verdict.RowOff)]
    [InlineData(true, false, 5, 5, 5, 0, 30, Loglig2053Verdict.RowQuotaReached)]
    [InlineData(true, false, 5, 4, 10, 0, 30, Loglig2053Verdict.Go)]
    [InlineData(true, false, 5, 0, 10, 20, 30, Loglig2053Verdict.LeftForPulls)]
    [InlineData(true, true, 30, 0, 10, 20, 30, Loglig2053Verdict.Go)]            // забор резерву не уступает
    [InlineData(true, true, 30, 0, 30, 0, 30, Loglig2053Verdict.CapReached)]
    [InlineData(false, false, 0, 0, 10, 0, 30, Loglig2053Verdict.Go)]            // ручную работу числа не держат
    [InlineData(false, false, 0, 0, 30, 0, 30, Loglig2053Verdict.CapReached)]
    public void Decide_with_the_table(bool background, bool pull, int quota, int usedRow, int used, int reserve, int cap,
        Loglig2053Verdict expected) =>
        Assert.Equal(expected, Loglig2053BudgetRules.Decide(background, pull, quota, usedRow, used, reserve, cap));
}
