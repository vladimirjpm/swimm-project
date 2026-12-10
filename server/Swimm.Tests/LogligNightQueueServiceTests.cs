using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.LogligNight;
using Xunit;

namespace Swimm.Tests;

/// <summary>Постановка в ночную очередь :2053 — только база, без сети (этап 2б, спецификация §5).</summary>
public class LogligNightQueueServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 0, 30, 0, DateTimeKind.Utc);

    private static SwimmDbContext Db() => new(new DbContextOptionsBuilder<SwimmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static LogligNightQueueService Queue(SwimmDbContext db) =>
        new(db, new LogligRowsNightService(db), NullLogger<LogligNightQueueService>.Instance);

    private static long _rowId = 10_000;

    private static Competition Day(SwimmDbContext db, int id, int org, int importedDaysAgo, bool withPlayer = false)
    {
        var c = new Competition { Id = id, OrgCompId = org, Name = $"c{id}", Date = "01/12/2026", PoolType = "25m" };
        db.Competitions.Add(c);
        db.ImportHistory.Add(new ImportHistory { CompetitionId = id, ImportFileName = "f.json", ImportDate = Now.AddDays(-importedDaysAgo) });
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition { OrgCompId = org, Name = $"c{id}", LogligId = 40000 + org });
        db.Results.Add(new ResultRecord
        {
            Id = Interlocked.Increment(ref _rowId), CompetitionId = id, SwimmerId = 1, ClubId = 1, StyleId = 1,
            CompetitionDate = new DateTime(2026, 12, 1), Distance = "100", Gender = "male", Heat = 1, Lane = 4,
            TimeOriginal = "1:00.00", TimeMillisecond = 60000, LogligPlayerId = withPlayer ? 7 : null,
        });
        return c;
    }

    [Fact]
    public async Task Enqueue_PairPerCompetition_Once()
    {
        using var db = Db();
        Day(db, 1, 101, importedDaysAgo: 1);
        Day(db, 2, 102, importedDaysAgo: 1, withPlayer: true);       // шаг уже прошёл
        db.SaveChanges();

        var first = await Queue(db).EnqueueAsync(Now);
        var second = await Queue(db).EnqueueAsync(Now.AddHours(1));

        Assert.Equal((2, 0), (first.Added, second.Added));
        Assert.Equal([Loglig2053Rows.GenderCard, Loglig2053Rows.HeatPages],
            db.LogligNightQueue.Select(i => i.Kind).OrderBy(k => k).ToList());
        Assert.All(db.LogligNightQueue, i => Assert.Equal((101, LogligNightQueueRules.Pending, Now), (i.OrgCompId, i.State, i.QueuedAt)));
    }

    [Fact]
    public async Task Enqueue_SurvivesWindow_ItemLivesUntilDone()
    {
        using var db = Db();
        Day(db, 1, 101, importedDaysAgo: 2);
        db.SaveChanges();
        await Queue(db).EnqueueAsync(Now);

        await Queue(db).EnqueueAsync(Now.AddDays(5));                 // день выпал из окна в 3 дня
        Assert.Equal(2, db.LogligNightQueue.Count(i => i.State == LogligNightQueueRules.Pending));
    }

    [Fact]
    public async Task Enqueue_Scale_StandingWithoutRule()
    {
        using var db = Db();
        Day(db, 1, 101, importedDaysAgo: 1, withPlayer: true).HasOfficialClubStanding = true;   // ждёт шкалы
        var ruled = Day(db, 2, 102, importedDaysAgo: 1, withPlayer: true);
        ruled.HasOfficialClubStanding = true;
        db.PointRulesClubs.Add(new PointRuleClubs { Id = 9, Version = "v" });
        ruled.PointRuleClubsId = 9;                                                                 // правило уже есть
        Day(db, 3, 103, importedDaysAgo: 1, withPlayer: true).HasOfficialClubStanding = false;    // зачёта нет
        db.SaveChanges();

        await Queue(db).EnqueueAsync(Now);

        var scale = Assert.Single(db.LogligNightQueue);
        Assert.Equal((Loglig2053Rows.Scale, 101), (scale.Kind, scale.OrgCompId));
    }

    [Fact]
    public async Task Enqueue_ReimportReopensDone_PrunesOldClosed()
    {
        using var db = Db();
        Day(db, 1, 101, importedDaysAgo: 1);
        db.LogligNightQueue.Add(new LogligNightItem
        {
            Kind = Loglig2053Rows.HeatPages, OrgCompId = 101, State = LogligNightQueueRules.Done, QueuedAt = Now.AddDays(-3),
            LastRunAt = Now.AddDays(-2), PagesJson = "[]", PagesTotal = 12,
        });
        db.LogligNightQueue.Add(new LogligNightItem
        {
            Kind = Loglig2053Rows.HeatPages, OrgCompId = 999, State = LogligNightQueueRules.GaveUp, QueuedAt = Now.AddDays(-50),
            LastRunAt = Now.AddDays(-40),
        });
        db.SaveChanges();

        var report = await Queue(db).EnqueueAsync(Now);

        Assert.Equal((1, 1, 1), (report.Reopened, report.Pruned, report.Added));   // пол 101 — новый
        var heat = db.LogligNightQueue.Single(i => i.Kind == Loglig2053Rows.HeatPages);
        Assert.Equal((LogligNightQueueRules.Pending, (string?)null, 0), (heat.State, heat.PagesJson, heat.PagesTotal));
    }

    [Fact]
    public async Task Return_OnlyGaveUp()
    {
        using var db = Db();
        db.LogligNightQueue.Add(new LogligNightItem { Id = 1, Kind = Loglig2053Rows.HeatPages, OrgCompId = 1, State = LogligNightQueueRules.GaveUp, IdleNights = 3 });
        db.LogligNightQueue.Add(new LogligNightItem { Id = 2, Kind = Loglig2053Rows.HeatPages, OrgCompId = 2, State = LogligNightQueueRules.Done });
        db.SaveChanges();

        Assert.True(await Queue(db).ReturnAsync(1));
        Assert.False(await Queue(db).ReturnAsync(2));
        Assert.False(await Queue(db).ReturnAsync(3));
        Assert.Equal((LogligNightQueueRules.Pending, 0), (db.LogligNightQueue.Find(1)!.State, db.LogligNightQueue.Find(1)!.IdleNights));

        var counts = await Queue(db).CountsAsync();
        Assert.Equal((1, 0, 0, 1, 1), (counts.Live, counts.Partial, counts.GaveUp, counts.Done, counts.Unplanned));
        var list = await Queue(db).ListAsync();
        Assert.Equal([1, 2], list.Select(i => i.Id));
    }

    // Этап 3: промежуточные ставятся там, где проба ответила «есть», отрезков нет, импорт за 30 дней, loglig-id известен.
    [Fact]
    public async Task Enqueue_Splits_OnlyWantedCompetitions_Once()
    {
        using var db = Db();
        Day(db, 1, 101, importedDaysAgo: 5, withPlayer: true).LogligHasSplits = true;      // берётся
        Day(db, 2, 102, importedDaysAgo: 5, withPlayer: true).LogligHasSplits = false;     // проба: «нет»
        Day(db, 3, 103, importedDaysAgo: 5, withPlayer: true);                              // не проверяли
        Day(db, 4, 104, importedDaysAgo: 40, withPlayer: true).LogligHasSplits = true;     // вне окна
        var withSplits = Day(db, 5, 105, importedDaysAgo: 5, withPlayer: true);
        withSplits.LogligHasSplits = true;
        db.Results.Local.Single(r => r.CompetitionId == 5).TimeSplit = "31.5;34.0";       // отрезки уже лежат
        var noId = Day(db, 6, 106, importedDaysAgo: 5, withPlayer: true);
        noId.LogligHasSplits = true;
        db.DiscoveredCompetitions.Local.Single(d => d.OrgCompId == 106).LogligId = null;
        db.SaveChanges();

        await Queue(db).EnqueueAsync(Now);
        await Queue(db).EnqueueAsync(Now.AddHours(1));

        var item = db.LogligNightQueue.Single(i => i.Kind == Loglig2053Rows.Splits);
        Assert.Equal((101, (int?)null, (int?)40101, LogligNightQueueRules.Pending), (item.OrgCompId, item.DayId, item.LogligId, item.State));
    }

    [Fact]
    public async Task Enqueue_Splits_DoneItemReopensAfterReimport_PlanReset()
    {
        using var db = Db();
        Day(db, 1, 101, importedDaysAgo: 5, withPlayer: true).LogligHasSplits = true;
        db.SaveChanges();
        await Queue(db).EnqueueAsync(Now);
        var item = db.LogligNightQueue.Single(i => i.Kind == Loglig2053Rows.Splits);
        item.State = LogligNightQueueRules.Done;
        item.PagesJson = "[]";
        item.LastRunAt = Now.AddDays(-2);
        db.ImportHistory.Add(new ImportHistory { CompetitionId = 1, ImportFileName = "g.json", ImportDate = Now.AddDays(-1) });
        db.SaveChanges();

        var report = await Queue(db).EnqueueAsync(Now);

        Assert.Equal(1, report.Reopened);
        Assert.Equal((LogligNightQueueRules.Pending, null), (item.State, item.PagesJson));
    }
}
