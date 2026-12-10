using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Правила ночных промежуточных (этап 3, спецификация §4–5): кого ставить, как читать, когда «нет».</summary>
public class LogligSplitsNightRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 0, 30, 0, DateTimeKind.Utc);

    private static LogligSplitsNightFacts Facts(bool? has = true, bool loglig = true, bool missing = true, int importedDaysAgo = 3) =>
        new(has, loglig, missing, Now.AddDays(-importedDaysAgo));

    [Fact]
    public void Wanted_OnlyWhenAnsweredYes_WithLogligId_MissingSplits_InWindow()
    {
        Assert.True(LogligSplitsNightRules.Wanted(Facts(), Now));
        Assert.False(LogligSplitsNightRules.Wanted(Facts(has: false), Now));           // проба сказала «нет»
        Assert.False(LogligSplitsNightRules.Wanted(Facts(has: null), Now));            // не проверяли
        Assert.False(LogligSplitsNightRules.Wanted(Facts(missing: false), Now));       // отрезки уже лежат
        Assert.False(LogligSplitsNightRules.Wanted(Facts(loglig: false), Now));
        Assert.False(LogligSplitsNightRules.Wanted(Facts(importedDaysAgo: 31), Now));  // вне окна 30 дней
        Assert.True(LogligSplitsNightRules.Wanted(Facts(importedDaysAgo: 29), Now));
        Assert.False(LogligSplitsNightRules.Wanted(new(true, true, true, null), Now));
    }

    private static LogligDisciplineGridRowDto Row(int id, string distance, bool relay) =>
        new(id, id, $"{distance}", "cat", "freestyle", distance, "male", "21-99", relay, null, Now, 0, 0);

    [Fact]
    public void Plan_IndividualOver50InProgrammeOrder_ThenRelays()
    {
        var plan = LogligSplitsNightRules.Plan(
            [Row(1, "4X50", true), Row(2, "50", false), Row(3, "200", false), Row(4, "100", false), Row(5, "4X100", true)]);

        Assert.Equal([3, 4, 1, 5], plan.Select(d => d.DisciplineId));
    }

    [Fact]
    public void RemainingAndAfter_KeepPlanOrder()
    {
        var plan = LogligSplitsNightRules.Plan([Row(1, "100", false), Row(2, "200", false), Row(3, "400", false)]);

        Assert.Equal([1, 2, 3], LogligSplitsNightRules.Remaining(plan, null).Select(d => d.DisciplineId));
        Assert.Equal([2, 3], LogligSplitsNightRules.Remaining(plan, [3, 2]).Select(d => d.DisciplineId));
        Assert.Equal([3], LogligSplitsNightRules.After([2, 3], [2]));
    }

    [Fact]
    public void NothingFound_AllReadAndNoSplitsStored_ButNotWhenAllPdfsMissingTonight()
    {
        Assert.True(LogligSplitsNightRules.NothingFound(true, anySplitsStored: false, plannedTotal: 5, missingThisNight: 1, readThisNight: 3));
        Assert.False(LogligSplitsNightRules.NothingFound(false, false, 5, 0, 3));   // не дочитали
        Assert.False(LogligSplitsNightRules.NothingFound(true, true, 5, 0, 3));     // отрезки есть
        Assert.False(LogligSplitsNightRules.NothingFound(true, false, 5, 3, 3));    // все PDF «нет» — рано делать вывод
    }

    [Fact]
    public void Text_Line()
    {
        Assert.Equal("compID 1505 — 38 из 92, осталось 54", LogligSplitsNightRules.Line(1505, 38, 92, 54));
        Assert.Equal("промежуточные: в очереди ночи, 38 из 92", LogligSplitsNightRules.Caption(38, 92));
    }

    [Fact]
    public void Splits_IsNightKind_NoStageMarkAnyMore()
    {
        Assert.Contains(Loglig2053Rows.Splits, LogligNightQueueRules.Kinds);
        Assert.Null(Loglig2053Rows.Get(Loglig2053Rows.Splits).Stage);
        Assert.Null(Loglig2053Rows.Get(Loglig2053Rows.ClubRepeat).Stage);
        var s = Loglig2053Rows.Get(Loglig2053Rows.Splits);
        var c = Loglig2053Rows.Get(Loglig2053Rows.ClubRepeat);
        Assert.Equal([0, 0, 40, 0, 0, 2], [s.L1, s.L2, s.L3, c.L1, c.L2, c.L3]);   // числа таблицы не менялись
    }

    [Fact]
    public void StepNineCaption_PendingImportFirst_ThenNightQueue_ThenLastAttach()
    {
        var note = new SplitAttachNote(Now, false, SplitAutoKind.Failed, 0, 0, "x");

        var pending = SplitAutoAttachRules.Caption(note, false, pending: true, nightQueue: (38, 92));
        var night = SplitAutoAttachRules.Caption(note, false, pending: false, nightQueue: (38, 92));
        var last = SplitAutoAttachRules.Caption(note, false, pending: false);

        Assert.StartsWith("промежуточные доклеиваются сами", pending!.Value.Text);
        Assert.Equal("промежуточные: в очереди ночи, 38 из 92", night!.Value.Text);
        Assert.DoesNotContain("в очереди ночи", last!.Value.Text);
    }
}
