using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Р132: loglig-id карточки — из игрока у её строк протокола (<c>Results.LogligPlayerId</c>), если имя и
/// год игрока совпали. Живой случай 03.12.2026: comp 1923 «מאסטר פאסטר» (compID 1505) — у 8 пловцов без
/// пола игрок стоял у всех строк, имя и год совпадали, а карточка была не привязана, и пол с loglig
/// их пропускал («без подтверждённого loglig-id — 9»).
/// </summary>
public class LogligRowPlayerLinkTests
{
    private static IReadOnlyCollection<string> T(string name) => LogligClient.NameTokens(name);

    private static RowPlayerLinkSwimmer Swimmer(int? logligId = null, int year = 2002, params int[] players) =>
        new(1, logligId, T("זיו קורולקר"), year, players);

    private static (RowPlayerLinkVerdict, int?) Decide(RowPlayerLinkSwimmer s, string name = "זיו קורולקר", int? year = 2002) =>
        LogligRowPlayerLinkRule.Decide(s, _ => new RowPlayerLinkPlayer(T(name), year));

    [Fact]
    public void Rule_LinksSinglePlayer_WhenNameAndYearMatch() =>
        Assert.Equal((RowPlayerLinkVerdict.Link, 247870), Decide(Swimmer(players: 247870)));

    [Fact]
    public void Rule_GereshVariantsMatch() =>
        // На loglig «קרצ'ב» с апострофом, у нас «קרצ׳ב» с гершем — один человек (comp 1923, #65932).
        Assert.Equal(RowPlayerLinkVerdict.Link, LogligRowPlayerLinkRule.Decide(
            new RowPlayerLinkSwimmer(1, null, T("אלכסיי קרצ׳ב"), 1975, [247871]),
            _ => new RowPlayerLinkPlayer(T("אלכסיי קרצ'ב"), 1975)).Verdict);

    [Fact]
    public void Rule_FullerNameOnOneSide_StillMatches() =>
        Assert.Equal(RowPlayerLinkVerdict.Link, Decide(Swimmer(players: 247870), "זיו אברהם קורולקר").Item1);

    [Fact]
    public void Rule_NeverOverridesExistingLink() =>
        // Verified, Suggested и Rejected — чьё-то решение: правило его не перебивает.
        Assert.Equal(RowPlayerLinkVerdict.AlreadyLinked, Decide(Swimmer(logligId: 111, players: 247870)).Item1);

    [Fact]
    public void Rule_TwoPlayersAcrossRows_GoesToHuman() =>
        Assert.Equal(RowPlayerLinkVerdict.TwoPlayers, Decide(Swimmer(players: [247870, 247871])).Item1);

    [Fact]
    public void Rule_YearMismatchOrMissing_NoLink()
    {
        Assert.Equal(RowPlayerLinkVerdict.YearMismatch, Decide(Swimmer(players: 247870), year: 2003).Item1);
        Assert.Equal(RowPlayerLinkVerdict.YearMismatch, Decide(Swimmer(players: 247870), year: null).Item1);
    }

    [Fact]
    public void Rule_OtherName_NoLink() =>
        // Строка с игроком без имени — ровно то, что ловит Р122: у карточки чужой заплыв.
        Assert.Equal(RowPlayerLinkVerdict.NameMismatch, Decide(Swimmer(players: 247870), "רועי רביד").Item1);

    [Fact]
    public void Rule_UnknownPlayer_NoLink() =>
        Assert.Equal(RowPlayerLinkVerdict.PlayerUnknown,
            LogligRowPlayerLinkRule.Decide(Swimmer(players: 247870), _ => null).Verdict);

    // ── Сервис: запись, занятый id, сухой прогон ───────────────────────────────

    private static SwimmDbContext Db()
    {
        var db = new SwimmDbContext(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Swimmers.Add(new Swimmer { Id = 1, FirstName = "זיו", LastName = "קורולקר", BirthYear = 2002 });
        db.Swimmers.Add(new Swimmer { Id = 2, FirstName = "רועי", LastName = "רביד", BirthYear = 1981 });
        db.Swimmers.Add(new Swimmer { Id = 3, FirstName = "טל", LastName = "סמרה", BirthYear = 1990 });
        // Карточка #9 уже держит игрока 237453 — дубль пловца, перехватывать нельзя.
        db.Swimmers.Add(new Swimmer { Id = 9, FirstName = "טל", LastName = "סמרה", BirthYear = 1990,
            LogligId = 237453, LogligIdStatus = "Verified", LogligIdSource = "admin" });
        db.Results.Add(new ResultRecord { Id = 10, SwimmerId = 1, CompetitionId = 1923, LogligPlayerId = 247870 });
        db.Results.Add(new ResultRecord { Id = 11, SwimmerId = 1, CompetitionId = 1923, LogligPlayerId = 247870 });
        db.Results.Add(new ResultRecord { Id = 12, SwimmerId = 2, CompetitionId = 1923, LogligPlayerId = 999 });
        db.Results.Add(new ResultRecord { Id = 13, SwimmerId = 3, CompetitionId = 1923, LogligPlayerId = 237453 });
        db.LogligPlayers.Add(new LogligPlayer { LogligId = 247870, FullName = "זיו קורולקר", BirthYear = 2002 });
        db.LogligPlayers.Add(new LogligPlayer { LogligId = 999, FullName = "משה כהן", BirthYear = 1981 });
        db.LogligPlayers.Add(new LogligPlayer { LogligId = 237453, FullName = "טל סמרה", BirthYear = 1990 });
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return db;
    }

    private static (LogligLinkService Service, List<string> Audit) Build(SwimmDbContext db)
    {
        var audit = new List<string>();
        var auditSvc = new Mock<IAdminAuditService>();
        auditSvc.Setup(a => a.LogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback((string action, string _, string? id, string? _, object? _, CancellationToken _) => audit.Add($"{action}:{id}"))
            .Returns(Task.CompletedTask);
        return (new LogligLinkService(db, Mock.Of<ICandidateSearchProvider>(), Mock.Of<ILogligClient>(),
            Mock.Of<ILogligMatchService>(), NullLogger<LogligLinkService>.Instance, auditSvc.Object), audit);
    }

    [Fact]
    public async Task Service_LinksMatching_SkipsMismatchAndTaken()
    {
        using var db = Db();
        var (service, audit) = Build(db);

        var report = await service.LinkFromRowPlayersAsync(null, apply: true, CancellationToken.None);

        Assert.Equal(3, report.Candidates);
        Assert.Equal(1, report.Linked);
        Assert.Equal(1, report.Mismatch);
        Assert.Equal(1, report.Taken);
        Assert.Equal([1], report.LinkedSwimmerIds);

        var linked = await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1);
        Assert.Equal(247870, linked.LogligId);
        Assert.Equal("Verified", linked.LogligIdStatus);
        Assert.Equal(LogligRowPlayerLinkRule.Source, linked.LogligIdSource);
        Assert.Null((await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 2)).LogligId);
        Assert.Null((await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 3)).LogligId);
        Assert.Equal(237453, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 9)).LogligId);
        Assert.Equal([$"{LogligRowPlayerLinkRule.AuditAction}:1"], audit);
    }

    [Fact]
    public async Task Service_DryRun_WritesNothing()
    {
        using var db = Db();
        var (service, audit) = Build(db);

        var report = await service.LinkFromRowPlayersAsync(null, apply: false, CancellationToken.None);

        Assert.Equal(1, report.Linked);
        Assert.Null((await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).LogligId);
        Assert.Empty(audit);
    }

    [Fact]
    public async Task Service_ScopeLimitsToGivenSwimmers()
    {
        using var db = Db();
        var (service, _) = Build(db);

        var report = await service.LinkFromRowPlayersAsync([2, 3], apply: true, CancellationToken.None);

        Assert.Equal(2, report.Candidates);
        Assert.Equal(0, report.Linked);
        Assert.Null((await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).LogligId);
    }
}
