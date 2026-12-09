using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Прогноз обращений расписаний к loglig на 24 ч (решение Влада 09.12.2026).</summary>
public class LogligForecastRulesTests
{
    // 09.12.2026 14:00 UTC = 16:00 в Израиле (зима, UTC+2).
    private static readonly DateTime Now = new(2026, 12, 9, 14, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void RunTimes_HourlyFromNow_24Runs()
    {
        var runs = LogligForecastRules.RunTimes(Now, Now.AddHours(-3), TimeSpan.FromHours(1));
        Assert.Equal(24, runs.Count);
        Assert.Equal(Now, runs[0]);                                  // пора уже сейчас
    }

    [Fact]
    public void RunTimes_NextDueLater_CountsFromThere()
    {
        var runs = LogligForecastRules.RunTimes(Now, Now.AddHours(-1), TimeSpan.FromHours(3));
        Assert.Equal(Now.AddHours(2), runs[0]);
        Assert.Equal(8, runs.Count);                                 // 16, 19, 22, 01, 04, 07, 10, 13 (UTC+2)
    }

    /// <summary>results-auto только вечером: с 20:00 до полуночи — 4 захода.</summary>
    [Fact]
    public void RunTimes_ResultsAutoEveningWindow_FourRuns()
    {
        var runs = LogligForecastRules.RunTimes(Now, Now.AddHours(-5), TimeSpan.FromHours(1),
            at => ResultsAutoTickWindow.NextOpenUtc(at, 20));
        Assert.Equal(4, runs.Count);
        Assert.Equal(new DateTime(2026, 12, 9, 18, 0, 0, DateTimeKind.Utc), runs[0]);   // 20:00 IL
    }

    [Fact]
    public void ResultsAutoPulls_DataAvailable_EachRowOnce_NoData_Rechecks()
    {
        var runs = LogligForecastRules.RunTimes(Now, null, TimeSpan.FromHours(1),
            at => ResultsAutoTickWindow.NextOpenUtc(at, 20));
        ResultsAutoCandidate[] rows = [Candidate(1, Now.Date), Candidate(2, Now.Date.AddDays(-3))];

        // Есть данные: каждую строку берут один раз — 2 захода из 4 с работой.
        Assert.Equal(2, LogligForecastRules.ResultsAutoPulls(rows, runs, dataAvailable: true));
        // Нет данных: «ещё идёт» перепроверяют через 2 ч — 20:00 (1), 21:00 (2), 22:00 (1), 23:00 (2).
        Assert.Equal(4, LogligForecastRules.ResultsAutoPulls(rows, runs, dataAvailable: false));
    }

    [Fact]
    public void ResultsAutoPulls_NoCandidates_Zero()
    {
        var runs = LogligForecastRules.RunTimes(Now, null, TimeSpan.FromHours(1));
        Assert.Equal(0, LogligForecastRules.ResultsAutoPulls([], runs, dataAvailable: false));
    }

    [Fact]
    public void Row_Port2053Off_ZeroTo2053_PdfStays()
    {
        var cost = new LogligPaceJobCost(JobNames.ResultsAuto, "prod", 42, 2, 2, 0, 6);
        var on = LogligForecastRules.Row(JobNames.ResultsAuto, true, 2, 4, cost, port2053On: true);
        Assert.Equal(new LogligForecastRequests(16, 12), on.WithData);   // 2 × (2 PDF + 6 :2053)
        Assert.Equal(new LogligForecastRequests(8, 0), on.NoData);       // 4 × (2 PDF + 0)
        Assert.Equal("прод", on.Where);

        var off = LogligForecastRules.Row(JobNames.ResultsAuto, true, 2, 4, cost, port2053On: false);
        Assert.Equal(new LogligForecastRequests(4, 0), off.WithData);
        Assert.Contains("Loglig2053JobsEnabled", off.Note);
    }

    [Fact]
    public void Row_DisabledOrNoCost()
    {
        var disabled = LogligForecastRules.Row(JobNames.StartList, false, 8, 8, null, true);
        Assert.Equal(0, disabled.RunsWithData);
        Assert.Equal(new LogligForecastRequests(0, 0), disabled.NoData);

        var unmeasured = LogligForecastRules.Row(JobNames.LogligVerify, true, 1, 1, null, true);
        Assert.Null(unmeasured.WithData);
        Assert.Contains("не замерены", unmeasured.Note);
    }

    [Fact]
    public void CostOf_PicksRoleWithMoreRuns()
    {
        LogligPaceJobCost[] costs =
        [
            new(JobNames.StartList, "prodadmin", 2, 0, 0, 1, 5),
            new(JobNames.StartList, "prod", 60, 0, 0, 1, 243),
        ];
        Assert.Equal("prod", LogligForecastRules.CostOf(costs, JobNames.StartList)!.Role);
        Assert.Null(LogligForecastRules.CostOf(costs, JobNames.ResultsAuto));
    }

    private static ResultsAutoCandidate Candidate(int id, DateTime endDay) => new(
        id, $"Лига {id}", "new", "swimming", 1000 + id, endDay, endDay,
        AlreadyInDb: false, ManualEmpty: false, MissingSince: null, CheckedAt: null, Verdict: null);
}
