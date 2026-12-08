using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Ночная служба loglig-rows-night (решение Влада 08.12.2026): окно ночи, кого обходить, итог строкой.
/// </summary>
public class LogligRowsNightRulesTests
{
    private static readonly DateTime At = new(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);

    // Декабрь — Израиль UTC+2: окно 01:00–06:00 местного = 23:00–04:00 UTC.
    [Theory]
    [InlineData(22, 59, false)]
    [InlineData(23, 0, true)]
    [InlineData(2, 30, true)]
    [InlineData(3, 59, true)]
    [InlineData(4, 0, false)]
    [InlineData(12, 0, false)]
    public void NightWindow_IsraelHours(int utcHour, int minute, bool expected) =>
        Assert.Equal(expected, LogligRowsNightRules.InNightWindow(At.Date.AddHours(utcHour).AddMinutes(minute)));

    [Fact]
    public void Plan_DaysOfOneCompId_BecomeOneTarget_OldestImportFirst()
    {
        var (targets, noLoglig) = LogligRowsNightRules.Plan(
        [
            new(22, null, 500, 41431, null, At.AddHours(-1)),   // день многодневки без своего штампа (И-60)
            new(21, 500, 500, 41431, null, At.AddHours(-1)),
            new(30, 777, null, 50001, null, At.AddHours(-5)),
        ]);

        Assert.Equal(0, noLoglig);
        Assert.Equal([new(777, null, null), new(500, null, null)], targets);
    }

    // Р124: день-сосед — своим днём и номером соседа; по compID события его страниц не найти.
    [Fact]
    public void Plan_SiblingDay_GoesByDayAndSiblingNumber_AndDoesNotSwallowItsEvent()
    {
        var (targets, _) = LogligRowsNightRules.Plan(
        [
            new(1911, null, 465, 9961, 9963, At),
            new(1904, 465, 465, 9961, null, At),
        ]);

        Assert.Equal([new(465, null, null), new(465, 1911, 9963)], targets);
        Assert.Equal("compID 465", targets[0].Label);
        Assert.Equal("день #1911 (loglig 9963)", targets[1].Label);
    }

    [Fact]
    public void Plan_NoLogligId_CountedNotTargeted()
    {
        var (targets, noLoglig) = LogligRowsNightRules.Plan(
        [
            new(40, 900, null, null, null, At),      // строки «Входящих» без loglig-id
            new(41, null, null, null, null, At),     // файл с /Admin/Import без compID
        ]);

        Assert.Empty(targets);
        Assert.Equal(2, noLoglig);
    }

    [Fact]
    public void Summary_NothingPending()
    {
        Assert.Equal("стартов без игроков loglig нет",
            JobRunSummaries.LogligRowsNight(new LogligRowsNightReport(0, 0, 0, 0, 0, 0, 0, 0, 0, [])));
        Assert.Equal("стартов без игроков loglig нет; без loglig-id 2 дн.",
            JobRunSummaries.LogligRowsNight(new LogligRowsNightReport(0, 2, 0, 0, 0, 0, 0, 0, 0, [])));
    }

    [Fact]
    public void Summary_WithWorkFailuresAndLeftover() =>
        Assert.Equal("к обходу 4: пройдено 2, не удалось 1, не успели 1 — следующей ночью — запросов 74, " +
                     "игрок записан 412, карточек привязано 9, пол 1",
            JobRunSummaries.LogligRowsNight(new LogligRowsNightReport(4, 0, 2, 1, 1, 74, 412, 9, 1, [])));

    [Fact]
    public void Job_IsScheduledOncePerNight_EnabledByDefault()
    {
        var job = JobNames.Get(JobNames.LogligRowsNight);
        Assert.True(job.EnabledDefault);
        Assert.Equal(20, job.DefaultIntervalHours);
        // Бюджет ночи + потолок одного старта укладываются в жизнь заявки П1.
        Assert.True(LogligRowsNightRules.RunBudget + LogligRowPlayerRules.Timeout < JobSchedule.ClaimStaleAfter);
    }
}
