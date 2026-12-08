using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>Р137: дубль пловца по игроку loglig — правило и служба склейки.</summary>
public class RowPlayerTwinMergeTests
{
    private static IReadOnlyCollection<string> T(string name) => LogligClient.NameTokens(name);

    private static RowPlayerTwinCard Dup(string name = "אלכנסדר קורילנקו", int year = 2012, string? gender = "male",
        int? logligId = null, params int[] players) =>
        new(2, logligId, null, T(name), year, gender, players.Length == 0 ? [246821] : players);

    private static RowPlayerTwinCard Holder(string name = "אלכסנדר קורילנקו", int year = 2012, string? gender = "male",
        string? status = "Verified", int? logligId = 246821, params int[] players) =>
        new(1, logligId, status, T(name), year, gender, players);

    private static RowPlayerTwinVerdict Decide(RowPlayerTwinCard dup, RowPlayerTwinCard holder, string player = "אלכסנדר קורילנקו") =>
        RowPlayerTwinRule.Decide(dup, holder, T(player));

    // ── Правило ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Typo_in_one_word_merges() => Assert.True(Decide(Dup(), Holder()).Merge);

    [Fact]
    public void Swapped_first_and_last_name_merges() =>
        Assert.True(Decide(Dup("גבאי אבינעם יצחק"), Holder("אבינעם יצחק גבאי")).Merge);

    [Fact]
    public void Shared_english_word_is_enough() =>
        Assert.True(Decide(Dup("andrew yakymiuk"), Holder("andrii yakymiuk")).Merge);

    [Fact]
    public void Nameless_holder_is_checked_against_loglig_name() =>
        Assert.True(Decide(Dup("אדם בדש"), Holder(""), "אדם בדש").Merge);

    [Fact]
    public void Nameless_holder_and_unknown_player_name_is_skipped() =>
        Assert.False(Decide(Dup("אדם בדש"), Holder(""), "").Merge);

    [Fact]
    public void No_shared_word_is_skipped() =>
        Assert.False(Decide(Dup("פלוני אלמוני"), Holder("משה כהן")).Merge);

    [Fact]
    public void Year_or_gender_mismatch_is_skipped()
    {
        Assert.False(Decide(Dup(year: 2013), Holder()).Merge);
        Assert.False(Decide(Dup(gender: "female"), Holder()).Merge);
        Assert.True(Decide(Dup(gender: null), Holder()).Merge);
    }

    [Fact]
    public void Holder_must_be_verified_and_clean()
    {
        Assert.False(Decide(Dup(), Holder(status: "Suggested")).Merge);
        Assert.False(Decide(Dup(), Holder(status: "Rejected")).Merge);
        Assert.False(Decide(Dup(), Holder(players: [246821, 999])).Merge);
        Assert.True(Decide(Dup(), Holder(players: [246821])).Merge);
    }

    [Fact]
    public void Duplicate_with_two_players_or_own_link_is_skipped()
    {
        Assert.False(Decide(Dup(players: [246821, 999]), Holder()).Merge);
        Assert.False(Decide(Dup(logligId: 5), Holder()).Merge);
        Assert.False(Decide(Dup(players: [999]), Holder()).Merge);
    }

    // ── Служба ─────────────────────────────────────────────────────────────────────────────────

    private static SwimmDbContext Db()
    {
        var db = new SwimmDbContext(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        void Card(int id, string first, string last, int year, int? loglig = null) =>
            db.Swimmers.Add(new Swimmer { Id = id, FirstName = first, LastName = last, BirthYear = year, Gender = "male",
                LogligId = loglig, LogligIdStatus = loglig is null ? null : "Verified", LogligIdSource = loglig is null ? null : "protocol" });
        void Row(int id, int swimmer, int comp, int? player, string distance = "50") =>
            db.Results.Add(new ResultRecord { Id = id, SwimmerId = swimmer, CompetitionId = comp, Distance = distance, LogligPlayerId = player });

        Card(1, "אלכסנדר", "קורילנקו", 2012, 246821);   // держатель
        Card(2, "אלכנסדר", "קורילנקו", 2012);           // опечатка — склеить в #1
        Row(10, 1, 100, 246821); Row(11, 1, 101, null);
        Row(20, 2, 102, 246821); Row(21, 2, 103, null);

        Card(4, "משה", "כהן", 2010, 555);
        Card(3, "פלוני", "אלמוני", 2010);               // тот же игрок, но ни одного общего слова
        Row(30, 3, 104, 555);

        Card(5, "אלכסנדר", "קורילנקו", 2013);           // тот же игрок, год другой
        Row(50, 5, 105, 246821, distance: "100");

        Card(7, "דן", "לוי", 2011, 777);
        Card(6, "דן", "לויי", 2011);                    // общий заплыв с держателем — конфликт склейки
        Row(70, 7, 200, 777); Row(60, 6, 200, 777);

        db.LogligPlayers.Add(new LogligPlayer { LogligId = 246821, FullName = "אלכסנדר קורילנקו", BirthYear = 2012 });
        db.SaveChanges();
        db.ChangeTracker.Clear();
        return db;
    }

    private static (RowPlayerTwinMergeService Service, List<string> Audit, AdminSettingsService Settings) Build(SwimmDbContext db)
    {
        var audit = new List<string>();
        var auditSvc = new Mock<IAdminAuditService>();
        auditSvc.Setup(a => a.LogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(),
                It.IsAny<object?>(), It.IsAny<CancellationToken>()))
            .Callback((string action, string _, string? id, string? _, object? _, CancellationToken _) => audit.Add($"{action}:{id}"))
            .Returns(Task.CompletedTask);
        var settings = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        return (new RowPlayerTwinMergeService(db, new SwimmerMergeService(db), auditSvc.Object, settings,
            NullLogger<RowPlayerTwinMergeService>.Instance), audit, settings);
    }

    [Fact]
    public async Task Apply_merges_typo_twin_and_reports_the_rest()
    {
        using var db = Db();
        var (service, audit, _) = Build(db);

        var report = await service.MergeAsync(null, apply: true);

        Assert.Equal(["#1 אלכסנדר קורילנקו ← #2 אלכנסדר קורילנקו (игрок 246821)"], report.Merged);
        Assert.Equal(3, report.Skipped.Count);
        Assert.Contains(report.Skipped, s => s.StartsWith("#4 ") && s.Contains("общего слова"));
        Assert.Contains(report.Skipped, s => s.StartsWith("#1 ") && s.Contains("#5") && s.Contains("год"));
        Assert.Contains(report.Skipped, s => s.StartsWith("#7 ") && s.Contains("общий заплыв"));

        Assert.False(await db.Swimmers.AnyAsync(s => s.Id == 2));
        Assert.Equal([10, 11, 20, 21], await db.Results.Where(r => r.SwimmerId == 1).Select(r => r.Id).OrderBy(x => x).ToListAsync());
        Assert.Equal([$"{RowPlayerTwinRule.AuditAction}:1"], audit);
    }

    [Fact]
    public async Task Dry_run_changes_nothing()
    {
        using var db = Db();
        var (service, audit, _) = Build(db);

        var report = await service.MergeAsync(null, apply: false);

        Assert.Single(report.Merged);
        Assert.True(await db.Swimmers.AnyAsync(s => s.Id == 2));
        Assert.Empty(audit);
    }

    [Fact]
    public async Task Switch_off_stops_apply()
    {
        using var db = Db();
        var (service, _, settings) = Build(db);
        Assert.True(settings.Update(RowPlayerTwinRule.SettingKey, "false"));

        var report = await service.MergeAsync(null, apply: true);

        Assert.Empty(report.Merged);
        Assert.True(await db.Swimmers.AnyAsync(s => s.Id == 2));
    }

    [Fact]
    public async Task Players_filter_limits_the_search()
    {
        using var db = Db();
        var (service, _, _) = Build(db);

        var report = await service.MergeAsync([555], apply: false);

        Assert.Empty(report.Merged);
        Assert.Single(report.Skipped);
        Assert.StartsWith("#4 ", report.Skipped[0]);
    }
}
