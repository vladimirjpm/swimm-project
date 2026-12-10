using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>Дневной потолок :2053 — чистые правила (docs/plans/loglig-week-budget-plan.md §3, §12).</summary>
public class Loglig2053BudgetRulesTests
{
    private static AdminSettingsService Settings() => new(new MemoryCache(Options.Create(new MemoryCacheOptions())));

    [Theory]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData(" 3 ", 3)]
    [InlineData("4", 1)]
    [InlineData("", 1)]
    [InlineData("бережный", 1)]
    [InlineData(null, 1)]
    public void ParseLevel_OneTwoThree_RestIsOne(string? value, int level) =>
        Assert.Equal(level, Loglig2053BudgetRules.ParseLevel(value));

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 80)]
    public void CapFor_DefaultsByLevel(int level, int cap) =>
        Assert.Equal(cap, Loglig2053BudgetRules.CapFor(level, Settings()));

    [Fact]
    public void CapFor_FromSettings_PerLevelKey()
    {
        var settings = Settings();
        Assert.True(settings.Update(Loglig2053BudgetRules.CapL2Key, "45"));
        Assert.True(settings.Update(LogligLevels.SettingKey, "2"));

        Assert.Equal(2, Loglig2053BudgetRules.CurrentLevel(settings));
        Assert.Equal(45, Loglig2053BudgetRules.CapFor(2, settings));
        Assert.Equal(30, Loglig2053BudgetRules.CapFor(1, settings));
    }

    [Theory]
    [InlineData(-1, 30)]
    [InlineData(501, 30)]
    [InlineData(0, 0)]
    [InlineData(500, 500)]
    [InlineData(null, 30)]
    public void CapFor_OutOfBounds_FallsBackToDefault(int? stored, int cap) =>
        Assert.Equal(cap, Loglig2053BudgetRules.CapFor(1, stored));

    [Fact]
    public void Settings_RejectCapOutOfBounds()
    {
        var settings = Settings();
        Assert.Equal("30", settings.Get(Loglig2053BudgetRules.CapL1Key)!.Value);
        Assert.Equal("60", settings.Get(Loglig2053BudgetRules.CapL2Key)!.Value);
        Assert.Equal("80", settings.Get(Loglig2053BudgetRules.CapL3Key)!.Value);
        Assert.False(settings.Update(Loglig2053BudgetRules.CapL1Key, "-1"));
        Assert.False(settings.Update(Loglig2053BudgetRules.CapL3Key, "501"));
        Assert.True(settings.Update(Loglig2053BudgetRules.CapL3Key, "0"));
    }

    [Theory]
    // обязательный — до потолка, резерв не смотрит
    [InlineData(true, 29, 25, 30, Loglig2053Verdict.Go)]
    [InlineData(true, 30, 0, 30, Loglig2053Verdict.CapReached)]
    // необязательный — до потолок − резерв
    [InlineData(false, 4, 25, 30, Loglig2053Verdict.Go)]
    [InlineData(false, 5, 25, 30, Loglig2053Verdict.LeftForPulls)]
    [InlineData(false, 29, 0, 30, Loglig2053Verdict.Go)]
    [InlineData(false, 30, 0, 30, Loglig2053Verdict.CapReached)]
    [InlineData(false, 0, 30, 30, Loglig2053Verdict.LeftForPulls)]   // прогноз упал → резерв = потолок
    // потолок 0 — не идёт ничего
    [InlineData(true, 0, 0, 0, Loglig2053Verdict.CapReached)]
    [InlineData(false, 0, 0, 0, Loglig2053Verdict.CapReached)]
    public void Decide_RequiredToCap_OptionalToCapMinusReserve(bool required, int used, int reserve, int cap, Loglig2053Verdict verdict) =>
        Assert.Equal(verdict, Loglig2053BudgetRules.Decide(required, used, reserve, cap));

    [Fact]
    public void RefusalText_NamesNumbersAndKey()
    {
        Assert.Equal("loglig.com:2053: дневной потолок :2053 выбран (30 из 30, уровень 1) — поднять: Loglig2053DayCapL1",
            Loglig2053BudgetRules.RefusalText(Loglig2053Verdict.CapReached, 30, 0, 30, 1));
        Assert.Equal("loglig.com:2053: остаток дня оставлен заборам (ушло 12, заборам 18, потолок 30)",
            Loglig2053BudgetRules.RefusalText(Loglig2053Verdict.LeftForPulls, 12, 18, 30, 1));
        Assert.Contains("Loglig2053DayCapL3", Loglig2053BudgetRules.RefusalText(Loglig2053Verdict.CapReached, 0, 0, 0, 3));
    }

    [Fact]
    public void Day_IsIsraelCalendarDay()
    {
        // Зима: Израиль = UTC+2. 21:59 UTC — ещё 10.12, 22:00 UTC — уже 11.12.
        Assert.Equal(new DateOnly(2026, 12, 10),
            Loglig2053BudgetRules.Day(new DateTimeOffset(2026, 12, 10, 21, 59, 0, TimeSpan.Zero)));
        Assert.Equal(new DateOnly(2026, 12, 11),
            Loglig2053BudgetRules.Day(new DateTimeOffset(2026, 12, 10, 22, 0, 0, TimeSpan.Zero)));
    }

    [Theory]
    [InlineData("Production", "prod")]
    [InlineData("ProdAdmin", "prodadmin")]
    [InlineData("Development", "local")]
    [InlineData("Staging", "local")]
    public void Process_NameByEnvironment(string environment, string name) =>
        Assert.Equal(name, Loglig2053Process.NameFor(environment));

    [Theory]
    // число вида меньше остатка дня
    [InlineData(20, 0, 10, 0, 60, false, 20)]
    [InlineData(20, 15, 10, 0, 60, false, 5)]
    // остаток дня меньше числа вида
    [InlineData(20, 0, 50, 0, 60, false, 10)]
    // резерв заборам вычитается у необязательного
    [InlineData(20, 0, 10, 45, 60, false, 5)]
    // забору резерв не вычитается
    [InlineData(60, 0, 10, 45, 60, true, 50)]
    // нули: вид выключен, число выбрано (и перебрано), потолок выбран, резерв съел остаток, потолок 0
    [InlineData(0, 0, 0, 0, 60, false, 0)]
    [InlineData(20, 20, 0, 0, 60, false, 0)]
    [InlineData(20, 25, 0, 0, 60, false, 0)]
    [InlineData(20, 0, 60, 0, 60, false, 0)]
    [InlineData(20, 0, 10, 60, 60, false, 0)]
    [InlineData(20, 0, 0, 0, 0, false, 0)]
    public void Room_MinOfRowAndDayLeft_NotBelowZero(int quota, int usedRow, int used, int reserve, int cap, bool pull, int room) =>
        Assert.Equal(room, Loglig2053BudgetRules.Room(quota, usedRow, used, reserve, cap, pull));
}
