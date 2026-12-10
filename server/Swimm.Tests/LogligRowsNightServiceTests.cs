using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Кого ночная служба loglig-rows-night обойдёт: дни, затянутые за 3 суток, с личными строками и без
/// единого игрока loglig у них (то же правило, что у CLI --stamp-row-players --season).
/// </summary>
public class LogligRowsNightServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 8, 1, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task PendingDays_RecentWithoutPlayers_Only()
    {
        using var db = Db();
        Day(db, 1, orgCompId: 101, importedDaysAgo: 1);                       // ждёт
        Day(db, 2, orgCompId: 102, importedDaysAgo: 1, withPlayer: true);     // шаг уже прошёл
        Day(db, 3, orgCompId: 103, importedDaysAgo: 5);                       // старше окна — CLI
        Day(db, 4, orgCompId: 104, importedDaysAgo: 1, relayOnly: true);      // личных строк нет
        Day(db, 5, orgCompId: 105, importedDaysAgo: 1, logligId: null);       // loglig-id нет
        db.SaveChanges();

        var days = await new LogligRowsNightService(db).PendingDaysAsync(Now);

        Assert.Equal([1, 5], days.Select(d => d.CompetitionId).Order());
        Assert.Equal(41000 + 101, days.Single(d => d.CompetitionId == 1).CompLogligId);
        Assert.Null(days.Single(d => d.CompetitionId == 5).CompLogligId);
    }

    // Помеченные «затянуто без :2053» (10.12.2026) ждут и вне окна — одну ночь после пометки.
    [Fact]
    public async Task PendingDays_FlaggedOutsideWindow_UntilOneNightTry()
    {
        using var db = Db();
        Day(db, 1, orgCompId: 101, importedDaysAgo: 8);                       // старше окна, не помечен — CLI
        Day(db, 2, orgCompId: 102, importedDaysAgo: 8);                       // помечен — ждёт
        Day(db, 3, orgCompId: 103, importedDaysAgo: 8);                       // помечен, ночь уже пробовала
        Day(db, 4, orgCompId: 104, importedDaysAgo: 8, withPlayer: true);     // помечен, игроки есть
        Day(db, 5, orgCompId: 105, importedDaysAgo: 8);                       // помечен, пробовала ДО пометки
        Day(db, 6, orgCompId: 106, importedDaysAgo: 8);                       // помечен, пробовал не ночной обход
        var flaggedAt = Now.AddDays(-6);
        foreach (var c in db.Competitions.Local.Where(c => c.Id >= 2)) c.Loglig2053SkippedAt = flaggedAt;
        db.AdminAudits.Add(RowsAudit(3, flaggedAt.AddDays(1)));
        db.AdminAudits.Add(RowsAudit(5, flaggedAt.AddDays(-1)));
        db.AdminAudits.Add(RowsAudit(6, flaggedAt.AddDays(1), actor: LogligRowPlayerRules.ActorName));
        db.SaveChanges();

        var days = await new LogligRowsNightService(db).PendingDaysAsync(Now);

        Assert.Equal([2, 5, 6], days.Select(d => d.CompetitionId).Order());
    }

    // Попытка по compID события засчитывается всем его дням: аудит пишется на первый день.
    [Fact]
    public async Task PendingDays_FlaggedEventDay_TriedViaHeadDay()
    {
        using var db = Db();
        db.CompetitionEvents.Add(new CompetitionEvent { Id = 68, Name = "ליגה", OrgCompId = 465 });
        Day(db, 1904, orgCompId: 465, importedDaysAgo: 8, eventId: 68);
        Day(db, 1905, orgCompId: null, importedDaysAgo: 8, eventId: 68);
        var flaggedAt = Now.AddDays(-6);
        foreach (var c in db.Competitions.Local) c.Loglig2053SkippedAt = flaggedAt;
        db.AdminAudits.Add(RowsAudit(1904, flaggedAt.AddDays(1)));
        db.SaveChanges();

        Assert.Empty(await new LogligRowsNightService(db).PendingDaysAsync(Now));
    }

    // День многодневки без своего штампа (И-60) — по compID события; день-сосед (Р124) — с номером соседа из аудита.
    [Fact]
    public async Task PendingDays_EventDayAndSiblingDay()
    {
        using var db = Db();
        db.CompetitionEvents.Add(new CompetitionEvent { Id = 68, Name = "ליגה", OrgCompId = 465 });
        Day(db, 1904, orgCompId: 465, importedDaysAgo: 1, eventId: 68);
        Day(db, 1905, orgCompId: null, importedDaysAgo: 1, eventId: 68);
        Day(db, 1911, orgCompId: null, importedDaysAgo: 1, eventId: 68);
        db.AdminAudits.Add(Audit(1904, new { Stage = "queued", OrgCompId = 465, SiblingLogligId = 9963, ExistingCompetitionId = 1904 }));
        db.AdminAudits.Add(Audit(1911, new { Stage = "imported", OrgCompId = 465, SiblingLogligId = 9963, ExistingCompetitionId = 1904, NewCompetitionId = 1911 }));
        db.SaveChanges();

        var days = (await new LogligRowsNightService(db).PendingDaysAsync(Now)).ToDictionary(d => d.CompetitionId);

        Assert.Equal((465, 41465, (int?)null), (days[1905].EventOrgCompId!.Value, days[1905].CompLogligId!.Value, days[1905].SiblingLogligId));
        Assert.Null(days[1904].SiblingLogligId);   // «queued» и лежащий день — не сосед
        Assert.Equal(9963, days[1911].SiblingLogligId);
    }

    [Theory]
    [InlineData("{\"Stage\":\"imported\",\"SiblingLogligId\":9963,\"NewCompetitionId\":1911}", 9963)]
    [InlineData("{\"Stage\":\"imported\",\"SiblingLogligId\":9963,\"NewCompetitionId\":null}", null)]
    [InlineData("{\"Stage\":\"failed\",\"SiblingLogligId\":9963,\"NewCompetitionId\":1911}", null)]
    [InlineData("не json", null)]
    [InlineData(null, null)]
    public void SiblingLogligId_FromAuditDetails(string? json, int? expected) =>
        Assert.Equal(expected, LogligRowsNightService.SiblingLogligId(json));

    private static SwimmDbContext Db() => new(new DbContextOptionsBuilder<SwimmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static long _rowId;

    private static void Day(SwimmDbContext db, int id, int? orgCompId, int importedDaysAgo,
        bool withPlayer = false, bool relayOnly = false, int? logligId = -1, int? eventId = null)
    {
        db.Competitions.Add(new Competition { Id = id, OrgCompId = orgCompId, EventId = eventId, Name = $"c{id}", Date = "01/12/2026", PoolType = "25m" });
        db.ImportHistory.Add(new ImportHistory { CompetitionId = id, ImportFileName = "f.json", ImportDate = Now.AddDays(-importedDaysAgo) });
        if (orgCompId is int org && !db.DiscoveredCompetitions.Local.Any(d => d.OrgCompId == org))
            db.DiscoveredCompetitions.Add(new DiscoveredCompetition
            {
                OrgCompId = org, Name = $"c{id}", LogligId = logligId == -1 ? 41000 + org : logligId,
            });
        db.Results.Add(new ResultRecord
        {
            Id = Interlocked.Increment(ref _rowId), CompetitionId = id, SwimmerId = 1, ClubId = 1, StyleId = 1,
            CompetitionDate = new DateTime(2026, 12, 1), Distance = "100", Gender = "male", Heat = 1, Lane = 4,
            TimeOriginal = "1:00.00", TimeMillisecond = 60000,
            RelayId = relayOnly ? 1 : null, LogligPlayerId = withPlayer ? 555 : null,
        });
    }

    private static AdminAudit RowsAudit(int headDay, DateTime at, string actor = LogligRowsNightRules.ActorName) => new()
    {
        ActorName = actor, Action = LogligRowPlayerRules.AuditAction, EntityType = "Competition",
        EntityId = headDay.ToString(), Summary = "игроки loglig по строкам", CreatedAt = at,
    };

    private static AdminAudit Audit(int entityId, object details) => new()
    {
        ActorName = "efreet", Action = SiblingDayPullService.AuditAction, EntityType = "Competition",
        EntityId = entityId.ToString(), Summary = "Затянуть этот день", DetailsJson = JsonSerializer.Serialize(details),
    };
}
