using Microsoft.EntityFrameworkCore;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.DataChecks;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Проверка данных «закончилось и не затянуто» (П6, <see cref="FinishedNotPulledRule"/>): срок, что
/// считается «в базе», какие строки не трогает.
/// </summary>
public class FinishedNotPulledCheckTests
{
    // 20.11.2026 18:00 UTC = 20:00 по Израилю.
    private static readonly DateTime Now = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc);

    private sealed class FixedTime(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc);
    }

    [Theory]
    [InlineData(18, true)]   // полдень 18.11 + 36 ч = 20.11 00:00 — срок вышел
    [InlineData(19, false)]  // срок — 21.11 00:00
    [InlineData(20, false)]  // сегодня
    public void Overdue_36h_after_noon_of_end_day(int day, bool expected) =>
        Assert.Equal(expected, FinishedNotPulledRule.IsOverdue(new DateTime(2026, 11, day), Now));

    [Fact]
    public void Older_than_lookback_ignored() =>
        Assert.False(FinishedNotPulledRule.IsOverdue(new DateTime(2026, 10, 1), Now));

    private static FinishedNotPulledRule.Row Row(string status = DiscoveredCompetitionStatus.New, string discipline = "swimming",
        int? loglig = 1, bool inDb = false, bool empty = false, DateTime? missing = null) =>
        new(status, discipline, loglig, new DateTime(2026, 11, 15), inDb, empty, missing);

    [Fact]
    public void Applies_only_to_new_swimming_with_source_not_in_db()
    {
        Assert.True(FinishedNotPulledRule.Applies(Row(), Now));
        Assert.False(FinishedNotPulledRule.Applies(Row(status: DiscoveredCompetitionStatus.Ignored), Now));
        Assert.False(FinishedNotPulledRule.Applies(Row(discipline: "artistic"), Now));
        Assert.False(FinishedNotPulledRule.Applies(Row(loglig: null), Now));
        Assert.False(FinishedNotPulledRule.Applies(Row(inDb: true), Now));
        Assert.False(FinishedNotPulledRule.Applies(Row(empty: true), Now));
        Assert.False(FinishedNotPulledRule.Applies(Row(missing: Now), Now));
    }

    private static DiscoveredCompetition Discovered(int id, DateTime end, string? verdict = null, string? reason = null) => new()
    {
        Id = id, OrgCompId = 17000 + id, Name = $"ליגה {id}", DateStart = end, DateEnd = end,
        LogligId = 16000 + id, Status = DiscoveredCompetitionStatus.New,
        AutoPullVerdict = verdict, AutoPullBlockedReason = reason,
    };

    [Fact]
    public async Task Check_finds_overdue_row_and_carries_results_auto_reason()
    {
        await using var db = new SwimmDbContext(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase("finished-not-pulled-" + Guid.NewGuid()).Options);
        var end = new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc);
        db.DiscoveredCompetitions.AddRange(
            Discovered(1, end, ResultsAutoVerdicts.Blocked, "1 рекорд(ов) в превью"),
            Discovered(2, end),                                        // затянута — в базе по OrgCompId
            Discovered(3, new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc))); // сегодня — рано
        db.Competitions.Add(new Competition { Id = 5, Name = "ליגה 2", Date = "15/11/2026", OrgCompId = 17002 });
        await db.SaveChangesAsync();

        var outcome = await new FinishedNotPulledCheck(db, new FixedTime(Now)).RunAsync();

        Assert.Equal(1, outcome.Total);
        var item = Assert.Single(outcome.Items);
        Assert.Equal(1, item.EntityId);
        Assert.Contains("15.11.2026", item.Message);
        Assert.Contains("рекорд", item.Details);
    }
}
