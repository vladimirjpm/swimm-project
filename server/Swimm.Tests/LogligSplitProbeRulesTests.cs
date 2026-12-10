using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Правила пробы «есть ли на loglig промежуточные» (этап 2а): кандидаты, выбор дисциплины, вердикты.</summary>
public class LogligSplitProbeRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 18, 0, 0, DateTimeKind.Utc);

    private static LogligDisciplineGridRowDto Row(int id, string distance, bool relay = false, int participants = 10) =>
        new(id, id, "", "", "freestyle", distance, "M", "", relay, null, null, participants, participants);

    private static LogligSplitProbeFacts Facts(
        bool individual = true, bool answered = false, int importedDaysAgo = 1, bool complete = true,
        bool logligId = true, int tries = 0) =>
        new(individual, answered, Now.AddDays(-importedDaysAgo), complete, logligId, tries);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    public void DisciplinesFor_ByLevel(int level, int expected) =>
        Assert.Equal(expected, LogligSplitProbeRules.DisciplinesFor(level));

    [Fact]
    public void Eligible_LongestIndividualFirst_RelaysFiftiesAndEmptyAreOut()
    {
        var grid = new[]
        {
            Row(1, "50"), Row(2, "100"), Row(3, "400", relay: true), Row(4, "200"), Row(5, "800", participants: 0), Row(6, "200"),
        };
        Assert.Equal([4, 6, 2], LogligSplitProbeRules.Eligible(grid).Select(r => r.DisciplineId));
    }

    [Fact]
    public void Eligible_GridWithoutParticipantNumbers_KeepsEveryRow()
    {
        var grid = new[] { Row(1, "100", participants: 0), Row(2, "400", participants: 0) };
        Assert.Equal([2, 1], LogligSplitProbeRules.Eligible(grid).Select(r => r.DisciplineId));
    }

    [Fact]
    public void Plan_Level2OneDiscipline_Level3Two_SecondTryTakesAnother()
    {
        var grid = new[] { Row(1, "100"), Row(2, "400"), Row(3, "200") };
        Assert.Equal([2], LogligSplitProbeRules.Plan(grid, 0, 2).Select(r => r.DisciplineId));
        Assert.Equal([2, 3], LogligSplitProbeRules.Plan(grid, 0, 3).Select(r => r.DisciplineId));
        Assert.Equal(3, LogligSplitProbeRules.Pick(grid, tries: 1)!.DisciplineId);
        Assert.Empty(LogligSplitProbeRules.Plan(grid, 0, 1));
    }

    [Fact]
    public void Pick_NothingSuitable_Null_AndSingleDisciplineSurvivesSecondTry()
    {
        Assert.Null(LogligSplitProbeRules.Pick([Row(1, "50"), Row(2, "200", relay: true)], 0));
        Assert.Equal(1, LogligSplitProbeRules.Pick([Row(1, "200")], tries: 1)!.DisciplineId);
    }

    [Fact]
    public void Verdict_ByLaps() =>
        Assert.Equal((LogligSplitProbeStep.Yes, LogligSplitProbeStep.Empty),
            (LogligSplitProbeRules.Verdict(3), LogligSplitProbeRules.Verdict(0)));

    [Fact]
    public void Decide_FirstWithLapsStops_TwoEmptyIsNo_SecondNotReachedIsNoAnswer()
    {
        var yes = LogligSplitProbeRules.Decide([LogligSplitProbeStep.Yes], 2, 0);
        Assert.Equal((true, 0), (yes.Answer, yes.Tries));

        var twoEmpty = LogligSplitProbeRules.Decide([LogligSplitProbeStep.Empty, LogligSplitProbeStep.Empty], 2, 0);
        Assert.False(twoEmpty.Answer);

        // Первая пуста, вторая не прошла (сеть / потолок) — ответа нет, Tries не растёт.
        var failedSecond = LogligSplitProbeRules.Decide([LogligSplitProbeStep.Empty, LogligSplitProbeStep.Failed], 2, 0);
        Assert.Equal((null, 0), (failedSecond.Answer, failedSecond.Tries));
        var notAsked = LogligSplitProbeRules.Decide([LogligSplitProbeStep.Empty], 2, 0);
        Assert.Null(notAsked.Answer);
    }

    [Fact]
    public void Decide_PdfMissing_CountsTries_SecondTimeIsNo_NetworkChangesNothing()
    {
        var first = LogligSplitProbeRules.Decide([LogligSplitProbeStep.PdfMissing], 1, 0);
        Assert.Equal((null, 1), (first.Answer, first.Tries));
        Assert.Contains("повтор завтра", first.Text);

        var second = LogligSplitProbeRules.Decide([LogligSplitProbeStep.PdfMissing], 1, 1);
        Assert.Equal((false, 2), (second.Answer, second.Tries));

        var network = LogligSplitProbeRules.Decide([LogligSplitProbeStep.Failed], 1, 1);
        Assert.Equal((null, 1), (network.Answer, network.Tries));
    }

    [Fact]
    public void IsCandidate_Conditions()
    {
        Assert.True(LogligSplitProbeRules.IsCandidate(Facts(), Now));
        Assert.False(LogligSplitProbeRules.IsCandidate(Facts(complete: false), Now));        // многодневка ждёт последнего дня
        Assert.False(LogligSplitProbeRules.IsCandidate(Facts(importedDaysAgo: 15), Now));    // вне окна
        Assert.True(LogligSplitProbeRules.IsCandidate(Facts(importedDaysAgo: 14), Now));
        Assert.False(LogligSplitProbeRules.IsCandidate(Facts(answered: true), Now));         // уже отвечено
        Assert.False(LogligSplitProbeRules.IsCandidate(Facts(logligId: false), Now));        // без loglig-id
        Assert.False(LogligSplitProbeRules.IsCandidate(Facts(individual: false), Now));
        Assert.False(LogligSplitProbeRules.IsCandidate(Facts(tries: 2), Now));
        Assert.False(LogligSplitProbeRules.IsCandidate(Facts() with { LastImportAt = null }, Now));
    }

    [Fact]
    public void LastDayLoaded_MultiDayWaitsForLastDate()
    {
        var d1 = new DateOnly(2026, 12, 1);
        var d2 = new DateOnly(2026, 12, 2);
        Assert.False(LogligSplitProbeRules.LastDayLoaded(d2, [d1]));
        Assert.True(LogligSplitProbeRules.LastDayLoaded(d2, [d1, d2]));
        Assert.True(LogligSplitProbeRules.LastDayLoaded(null, [d1]));
    }

    [Fact]
    public void CanStart_NeedsRequestsForAllDisciplines_ChampionshipIsFree()
    {
        Assert.False(LogligSplitProbeRules.CanStart(1, 3, championship: false));
        Assert.True(LogligSplitProbeRules.CanStart(2, 3, championship: false));
        Assert.True(LogligSplitProbeRules.CanStart(0, 3, championship: true));
    }

    [Fact]
    public void AnswerFromAttach_ByOutcome()
    {
        Assert.True(LogligSplitProbeRules.AnswerFromAttach(SplitAutoKind.Attached));
        Assert.True(LogligSplitProbeRules.AnswerFromAttach(SplitAutoKind.Partial));
        Assert.False(LogligSplitProbeRules.AnswerFromAttach(SplitAutoKind.NothingOnLoglig));
        Assert.Null(LogligSplitProbeRules.AnswerFromAttach(SplitAutoKind.NothingNew));
        Assert.Null(LogligSplitProbeRules.AnswerFromAttach(SplitAutoKind.Failed));
    }

    [Fact]
    public void Tail_Texts()
    {
        Assert.Equal("", LogligSplitProbeRules.Tail(0, 0, 0, 0));
        Assert.Equal("; проба промежуточных: есть 1, нет 2, не дошли 1", LogligSplitProbeRules.Tail(1, 2, 0, 1));
    }
}
