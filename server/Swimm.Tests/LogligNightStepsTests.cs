using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.LogligNight;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Шаги ночи :2053 над очередью (этап 2б): страницы — план, затем страницы в пределах остатка, недочитанное остаётся в
/// плане; пол — только после страниц того же соревнования; шкала — правило подставляется. Сервисы — подставные.
/// </summary>
public class LogligNightStepsTests
{
    private static readonly DateTime Old = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static SwimmDbContext Db(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name).Options);

    private static LogligNightItem Item(string kind, int org, int minutes = 0, string state = LogligNightQueueRules.Pending,
        string? pages = null) => new()
    {
        Kind = kind, OrgCompId = org, LogligId = 9000 + org, State = state, QueuedAt = Old.AddMinutes(minutes), PagesJson = pages,
    };

    private static LogligNightHeatPagesStep Heat(SwimmDbContext db, Mock<ILogligRowPlayerService> players) =>
        new(db, players.Object, NullLogger<LogligNightHeatPagesStep>.Instance);

    [Fact]
    public async Task HeatPages_PlanThenPagesWithinRoom_RestStaysInPlan_NextItemNotReached()
    {
        await using var db = Db(nameof(HeatPages_PlanThenPagesWithinRoom_RestStaysInPlan_NextItemNotReached));
        db.LogligNightQueue.AddRange(Item(Loglig2053Rows.HeatPages, 1505), Item(Loglig2053Rows.HeatPages, 1506, minutes: 5));
        await db.SaveChangesAsync();
        var players = new Mock<ILogligRowPlayerService>();
        players.Setup(p => p.PlanPagesAsync(It.Is<LogligRowsNightTarget>(t => t.OrgCompId == 1505), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogligRowPlayerPagePlan(true, "план", 40, [11, 12, 13, 14, 15], 1));
        players.Setup(p => p.StampPagesAsync(It.IsAny<LogligRowsNightTarget>(), It.IsAny<IReadOnlyList<int>>(), 4,
                LogligRowsNightRules.Trigger, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogligRowPlayerPagesReport(true, "записано 30", 4, 4, [15]));

        var report = await Heat(db, players).RunAsync(5, CancellationToken.None);

        Assert.Equal(5, report.Requests);
        Assert.False(report.Stopped);
        Assert.Contains("не дошли до 1", report.Text);
        var items = await db.LogligNightQueue.AsNoTracking().OrderBy(i => i.OrgCompId).ToListAsync();
        Assert.Equal((LogligNightQueueRules.Partial, "[15]", 5, 5, 1), (items[0].State, items[0].PagesJson, items[0].PagesTotal, items[0].Requests, items[0].Nights));
        Assert.Equal((LogligNightQueueRules.Pending, 0), (items[1].State, items[1].Nights));   // не дошли — ночь не считается
        players.Verify(p => p.PlanPagesAsync(It.Is<LogligRowsNightTarget>(t => t.OrgCompId == 1506), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HeatPages_PlannedItem_LastPagesRead_Done()
    {
        await using var db = Db(nameof(HeatPages_PlannedItem_LastPagesRead_Done));
        db.LogligNightQueue.Add(Item(Loglig2053Rows.HeatPages, 1505, state: LogligNightQueueRules.Partial, pages: "[15]"));
        await db.SaveChangesAsync();
        var players = new Mock<ILogligRowPlayerService>();
        players.Setup(p => p.StampPagesAsync(It.IsAny<LogligRowsNightTarget>(), It.Is<IReadOnlyList<int>>(l => l.SequenceEqual(new[] { 15 })),
                It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogligRowPlayerPagesReport(true, "ok", 1, 1, []));

        await Heat(db, players).RunAsync(20, CancellationToken.None);

        var item = await db.LogligNightQueue.AsNoTracking().SingleAsync();
        Assert.Equal((LogligNightQueueRules.Done, "[]"), (item.State, item.PagesJson));
        players.Verify(p => p.PlanPagesAsync(It.IsAny<LogligRowsNightTarget>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task HeatPages_NobodyWithoutPlayer_Done_Refusal_StopsWithoutIdle()
    {
        await using var db = Db(nameof(HeatPages_NobodyWithoutPlayer_Done_Refusal_StopsWithoutIdle));
        db.LogligNightQueue.AddRange(Item(Loglig2053Rows.HeatPages, 1), Item(Loglig2053Rows.HeatPages, 2, minutes: 1),
            Item(Loglig2053Rows.HeatPages, 3, minutes: 2));
        await db.SaveChangesAsync();
        var players = new Mock<ILogligRowPlayerService>();
        players.Setup(p => p.PlanPagesAsync(It.Is<LogligRowsNightTarget>(t => t.OrgCompId == 1), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogligRowPlayerPagePlan(true, "все с игроком", 0, [], 0));
        players.Setup(p => p.PlanPagesAsync(It.Is<LogligRowsNightTarget>(t => t.OrgCompId == 2), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogligRowPlayerPagePlan(false, "потолок", 10, [], 0, Stopped: true));

        var report = await Heat(db, players).RunAsync(20, CancellationToken.None);

        Assert.True(report.Stopped);
        var items = await db.LogligNightQueue.AsNoTracking().OrderBy(i => i.OrgCompId).ToListAsync();
        Assert.Equal(LogligNightQueueRules.Done, items[0].State);
        Assert.Equal((LogligNightQueueRules.Pending, 0, 1), (items[1].State, items[1].IdleNights, items[1].Nights));
        Assert.Equal(0, items[2].Nights);   // после стопа не трогается
    }

    [Fact]
    public async Task Gender_WaitsForHeatPages_ThenRunsWithRoom()
    {
        await using var db = Db(nameof(Gender_WaitsForHeatPages_ThenRunsWithRoom));
        db.LogligNightQueue.AddRange(
            Item(Loglig2053Rows.HeatPages, 1, state: LogligNightQueueRules.Partial),
            Item(Loglig2053Rows.GenderCard, 1),
            Item(Loglig2053Rows.HeatPages, 2, state: LogligNightQueueRules.Done),
            Item(Loglig2053Rows.GenderCard, 2));
        await db.SaveChangesAsync();
        var genders = new Mock<ILogligCardGenderService>();
        genders.Setup(g => g.FillAfterImportAsync(2, It.IsAny<CancellationToken>(), 10))
            .ReturnsAsync(new LogligCardGenderReport(3, 3, 6, 0, 0, 0, 0, 0, 3, 0, 0, "пол 3", []));

        var report = await new LogligNightGenderStep(db, genders.Object, NullLogger<LogligNightGenderStep>.Instance)
            .RunAsync(10, CancellationToken.None);

        Assert.Equal((3, "пол 3, ждут страниц 1"), (report.Requests, report.Text));
        genders.Verify(g => g.FillAfterImportAsync(1, It.IsAny<CancellationToken>(), It.IsAny<int?>()), Times.Never);
        var g2 = await db.LogligNightQueue.AsNoTracking().SingleAsync(i => i.Kind == Loglig2053Rows.GenderCard && i.OrgCompId == 2);
        Assert.Equal(LogligNightQueueRules.Done, g2.State);
    }

    [Fact]
    public async Task Scale_MatchedRule_Assigned_Done()
    {
        await using var db = Db(nameof(Scale_MatchedRule_Assigned_Done));
        db.Competitions.AddRange(
            new Competition { Id = 10, Name = "גביע", Date = "01/12/2026", PoolType = "50m", OrgCompId = 1600, HasOfficialClubStanding = true },
            new Competition { Id = 11, Name = "גביע 2", Date = "02/12/2026", PoolType = "50m", OrgCompId = 1600, HasOfficialClubStanding = true });
        db.LogligNightQueue.Add(Item(Loglig2053Rows.Scale, 1600));
        await db.SaveChangesAsync();
        var standing = new Mock<IOfficialClubStandingService>();
        standing.Setup(s => s.ProbeAsync(10600, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OfficialClubStandingProbe(true, new Dictionary<int, int> { [1] = 20 }, 7, "v7", "совпало"));
        var rules = new Mock<IPointRulesAdminRepository>();
        rules.Setup(r => r.ReassignCompetitionsAsync(PointRuleKind.Clubs, It.IsAny<IReadOnlyList<PointRuleReassignItem>>()))
            .ReturnsAsync(new PointRuleSaveResult(true, 1, null));

        var report = await new LogligNightScaleStep(db, standing.Object, rules.Object, NullLogger<LogligNightScaleStep>.Instance)
            .RunAsync(24, CancellationToken.None);

        Assert.Contains("правило подставлено 1", report.Text);
        rules.Verify(r => r.ReassignCompetitionsAsync(PointRuleKind.Clubs,
            It.Is<IReadOnlyList<PointRuleReassignItem>>(l => l.Single() == new PointRuleReassignItem(10, 7))), Times.Once);
        Assert.Equal(LogligNightQueueRules.Done, (await db.LogligNightQueue.AsNoTracking().SingleAsync()).State);
    }

    [Fact]
    public async Task ClubNew_PassesRoom_TextSaysHowMany()
    {
        var check = new Mock<ISwimmerClubLogligCheckService>();
        check.Setup(c => c.CheckPendingAsync(SwimmerClubCheckScope.Unchecked, It.IsAny<CancellationToken>(), 2))
            .ReturnsAsync(new SwimmerClubCheckReport(6, 2, 1, 1, new Dictionary<string, int>(), [], OverLimit: 3));

        var report = await new LogligNightClubNewStep(check.Object).RunAsync(2, CancellationToken.None);

        Assert.Equal((2, "клуб 2 из 5, применено 1, из кэша 1", false), (report.Requests, report.Text, report.Stopped));
    }
}
