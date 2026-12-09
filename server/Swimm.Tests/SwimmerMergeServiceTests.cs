using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Тесты склейки пловцов-дублей (SwimmerMergeService, дедуп A2/A3).
/// EF InMemory; каждая БД — с именем теста.
/// </summary>
public class SwimmerMergeServiceTests
{
    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static Swimmer NewSwimmer(string last, string first, int year = 2015) =>
        new() { LastName = last, FirstName = first, BirthYear = year };

    private static Competition NewCompetition(string name = "Meet") =>
        new() { Name = name, Date = "01/06/2026", PoolType = "25m" };

    private static Style NewStyle(string name = "Freestyle") => new() { Name = name };

    private static ResultRecord NewResult(Swimmer s, Competition c, Style st, string distance = "50") =>
        new()
        {
            Swimmer = s, Competition = c, Style = st, Distance = distance,
            Club = new Club { Name = "Club" }, Gender = "male",
            CompetitionDate = new DateTime(2026, 6, 1)
        };

    // ── Перенос всех связей на канонического + удаление дубля ────────────────

    [Fact]
    public async Task Merge_MovesResultsAndLinks_DeletesDuplicate()
    {
        await using var db = CreateDb(nameof(Merge_MovesResultsAndLinks_DeletesDuplicate));
        var canon = NewSwimmer("סמוזיץ'", "נדב");
        var dup = NewSwimmer("סמוזיץ׳", "נדב");
        var comp1 = NewCompetition("Meet A");
        var comp2 = NewCompetition("Meet B");
        var style = NewStyle();
        var user = new AppUser { Email = "u@x.com", DisplayName = "U", SecurityStamp = "s", Swimmer = dup };
        var group = new HubGroup { Name = "G", Slug = "g" };
        db.AddRange(canon, dup, comp1, comp2, style, user, group);
        db.Results.Add(NewResult(canon, comp1, style));
        db.Results.Add(NewResult(dup, comp2, style));
        db.UserFavorites.Add(new UserFavorite { User = user, TargetType = "swimmer", Swimmer = dup });
        db.HubGroupMembers.Add(new HubGroupMember { HubGroup = group, Swimmer = dup });
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        Assert.Null(await db.Swimmers.FindAsync(dup.Id));
        Assert.All(await db.Results.ToListAsync(), r => Assert.Equal(canon.Id, r.SwimmerId));
        Assert.Equal(canon.Id, (await db.UserFavorites.SingleAsync()).SwimmerId);
        Assert.Equal(canon.Id, (await db.HubGroupMembers.SingleAsync()).SwimmerId);
        Assert.Equal(canon.Id, (await db.AppUsers.SingleAsync()).SwimmerId);
    }

    // ── Конфликт: общий заплыв → отказ, ничего не меняется ──────────────────

    [Fact]
    public async Task Merge_SharedRace_ConflictAndNoChanges()
    {
        await using var db = CreateDb(nameof(Merge_SharedRace_ConflictAndNoChanges));
        var canon = NewSwimmer("A", "X");
        var dup = NewSwimmer("B", "X");
        var comp = NewCompetition();
        var style = NewStyle();
        db.AddRange(canon, dup, comp, style);
        db.Results.Add(NewResult(canon, comp, style, "100"));
        db.Results.Add(NewResult(dup, comp, style, "100"));
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("conflict", report.Pairs.Single().Status);
        Assert.NotEmpty(report.Pairs.Single().Conflicts);
        Assert.NotNull(await db.Swimmers.FindAsync(dup.Id));
        Assert.Equal(1, await db.Results.CountAsync(r => r.SwimmerId == dup.Id));
    }

    // ── Dry-run: план есть, БД не изменена ───────────────────────────────────

    [Fact]
    public async Task DryRun_ReportsPlan_ChangesNothing()
    {
        await using var db = CreateDb(nameof(DryRun_ReportsPlan_ChangesNothing));
        var canon = NewSwimmer("A", "X");
        var dup = NewSwimmer("B", "X");
        var comp = NewCompetition();
        var style = NewStyle();
        db.AddRange(canon, dup, comp, style);
        db.Results.Add(NewResult(dup, comp, style));
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)]); // dryRun по умолчанию

        var pair = report.Pairs.Single();
        Assert.True(report.DryRun);
        Assert.Equal("dry-run", pair.Status);
        Assert.Contains(pair.Actions, a => a.StartsWith("Results: 1"));
        Assert.NotNull(await db.Swimmers.FindAsync(dup.Id));
        Assert.Equal(dup.Id, (await db.Results.SingleAsync()).SwimmerId);
    }

    // ── Дубль-членство/фаворит у канонического → строка дубля удаляется ─────

    [Fact]
    public async Task Merge_DuplicateMembershipAndFavorite_RowsRemoved()
    {
        await using var db = CreateDb(nameof(Merge_DuplicateMembershipAndFavorite_RowsRemoved));
        var canon = NewSwimmer("A", "X");
        var dup = NewSwimmer("B", "X");
        var user = new AppUser { Email = "u@x.com", DisplayName = "U", SecurityStamp = "s" };
        var group = new HubGroup { Name = "G", Slug = "g" };
        db.AddRange(canon, dup, user, group);
        db.UserFavorites.Add(new UserFavorite { User = user, TargetType = "swimmer", Swimmer = canon });
        db.UserFavorites.Add(new UserFavorite { User = user, TargetType = "swimmer", Swimmer = dup });
        db.HubGroupMembers.Add(new HubGroupMember { HubGroup = group, Swimmer = canon });
        db.HubGroupMembers.Add(new HubGroupMember { HubGroup = group, Swimmer = dup });
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        Assert.Equal(canon.Id, (await db.UserFavorites.SingleAsync()).SwimmerId);
        Assert.Equal(canon.Id, (await db.HubGroupMembers.SingleAsync()).SwimmerId);
    }

    // ── Ноги эстафет: перенос на канонического (иначе FK Restrict роняет удаление) ──

    [Fact]
    public async Task Merge_MovesRelayLegs_ToCanonical()
    {
        await using var db = CreateDb(nameof(Merge_MovesRelayLegs_ToCanonical));
        var canon = NewSwimmer("A", "X");
        var dup = NewSwimmer("B", "X");
        var relay = new Relay { TeamName = "Team" };
        db.AddRange(canon, dup, relay);
        db.RelayMembers.Add(new RelayMember { Relay = relay, Swimmer = dup, LegOrder = 2 });
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        Assert.Null(await db.Swimmers.FindAsync(dup.Id));
        Assert.Equal(canon.Id, (await db.RelayMembers.SingleAsync()).SwimmerId);
    }

    [Fact]
    public async Task Merge_DuplicateRelayLegOnSameRelay_RowRemoved()
    {
        await using var db = CreateDb(nameof(Merge_DuplicateRelayLegOnSameRelay_RowRemoved));
        var canon = NewSwimmer("A", "X");
        var dup = NewSwimmer("B", "X");
        var relay = new Relay { TeamName = "Team" };
        db.AddRange(canon, dup, relay);
        db.RelayMembers.Add(new RelayMember { Relay = relay, Swimmer = canon, LegOrder = 1 });
        db.RelayMembers.Add(new RelayMember { Relay = relay, Swimmer = dup, LegOrder = 2 });
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        var leg = await db.RelayMembers.SingleAsync();   // строка дубля удалена, осталась одна
        Assert.Equal(canon.Id, leg.SwimmerId);
    }

    // ── Ошибки: синтетика, отсутствующий пловец, self-merge ──────────────────

    [Fact]
    public async Task Merge_SyntheticOrMissingOrSelf_Errors()
    {
        await using var db = CreateDb(nameof(Merge_SyntheticOrMissingOrSelf_Errors));
        var synth = NewSwimmer("Synth", "S");
        synth.SwimmerOrgId = "SYNTH-1";
        // A2: у каждой пары свои Id — иначе сработает новая проверка пересекающихся пар
        // (один и тот же canonical/duplicate в нескольких парах), которая тестируется отдельно.
        var real1 = NewSwimmer("Real1", "R");
        var real2 = NewSwimmer("Real2", "R");
        var real3 = NewSwimmer("Real3", "R");
        db.AddRange(synth, real1, real2, real3);
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db).MergeAsync(
        [
            new SwimmerMergePair(real1.Id, synth.Id),
            new SwimmerMergePair(real2.Id, 424242),
            new SwimmerMergePair(real3.Id, real3.Id),
        ], dryRun: false);

        Assert.All(report.Pairs, p => Assert.Equal("error", p.Status));
        Assert.Equal(4, await db.Swimmers.CountAsync());
    }

    // ── Дозаполнение пустых полей канонического из дубля ─────────────────────

    [Fact]
    public async Task Merge_FillsEmptyCanonicalFieldsFromDuplicate()
    {
        await using var db = CreateDb(nameof(Merge_FillsEmptyCanonicalFieldsFromDuplicate));
        var club = new Club { Name = "Club" };
        var canon = NewSwimmer("A", "X");
        var dup = NewSwimmer("B", "X");
        dup.Gender = "male";
        dup.Club = club;
        dup.LastNameEn = "Last";
        dup.FirstNameEn = "First";
        dup.SwimmerOrgId = "12345";
        db.AddRange(canon, dup, club);
        await db.SaveChangesAsync();

        await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        var merged = await db.Swimmers.SingleAsync(s => s.Id == canon.Id);
        Assert.Equal("male", merged.Gender);
        Assert.Equal(club.Id, merged.ClubId);
        Assert.Equal("Last", merged.LastNameEn);
        Assert.Equal("12345", merged.SwimmerOrgId);
    }

    [Fact]
    public async Task Merge_FillsHebrewName_OnlyWhenCanonicalHasNone()
    {
        await using var db = CreateDb(nameof(Merge_FillsHebrewName_OnlyWhenCanonicalHasNone));
        var nameless = NewSwimmer("", "");
        var dup = NewSwimmer("בדש", "אדם");
        var named = NewSwimmer("קורילנקו", "אלכסנדר");
        var typo = NewSwimmer("קורילנקו", "אלכנסדר");
        db.AddRange(nameless, dup, named, typo);
        await db.SaveChangesAsync();

        await new SwimmerMergeService(db).MergeAsync(
            [new SwimmerMergePair(nameless.Id, dup.Id), new SwimmerMergePair(named.Id, typo.Id)], dryRun: false);

        var a = await db.Swimmers.SingleAsync(s => s.Id == nameless.Id);
        Assert.Equal(("אדם", "בדש"), (a.FirstName, a.LastName));
        var b = await db.Swimmers.SingleAsync(s => s.Id == named.Id);
        Assert.Equal(("אלכסנדר", "קורילנקו"), (b.FirstName, b.LastName)); // своё имя канонический не меняет
    }

    // ── Уровни и планы дорожек: ключ содержит SwimmerId — строки пересоздаются ──

    [Fact]
    public async Task Merge_MovesLevelsAndLanePlaces_CanonicalWinsOnConflict()
    {
        await using var db = CreateDb(nameof(Merge_MovesLevelsAndLanePlaces_CanonicalWinsOnConflict));
        var canon = NewSwimmer("כהן", "דן");
        var dup = NewSwimmer("כהן", "דן");
        var g1 = new HubGroup { Name = "G1", Slug = "g1" };
        var g2 = new HubGroup { Name = "G2", Slug = "g2" };
        db.AddRange(canon, dup, g1, g2);
        await db.SaveChangesAsync();

        var fast1 = new HubGroupLevel { HubGroupId = g1.Id, Rank = 1, Name = "Fast" };
        var slow1 = new HubGroupLevel { HubGroupId = g1.Id, Rank = 2, Name = "Slow" };
        var fast2 = new HubGroupLevel { HubGroupId = g2.Id, Rank = 1, Name = "Fast" };
        var plan1 = new LanePlan { HubGroupId = g1.Id, Date = new DateOnly(2026, 9, 27), LaneCount = 3 };
        var plan2 = new LanePlan { HubGroupId = g1.Id, Date = new DateOnly(2026, 9, 28), LaneCount = 3 };
        db.AddRange(fast1, slow1, fast2, plan1, plan2);
        await db.SaveChangesAsync();

        db.HubGroupSwimmerLevels.AddRange(
            new HubGroupSwimmerLevel { HubGroupId = g1.Id, SwimmerId = canon.Id, LevelId = fast1.Id },
            new HubGroupSwimmerLevel { HubGroupId = g1.Id, SwimmerId = dup.Id, LevelId = slow1.Id },   // конфликт
            new HubGroupSwimmerLevel { HubGroupId = g2.Id, SwimmerId = dup.Id, LevelId = fast2.Id });  // переносится
        db.LanePlanSwimmers.AddRange(
            new LanePlanSwimmer { PlanId = plan1.Id, SwimmerId = canon.Id, LaneNo = 1, OrderNo = 0 },
            new LanePlanSwimmer { PlanId = plan1.Id, SwimmerId = dup.Id, LaneNo = 2, OrderNo = 0 },     // конфликт
            new LanePlanSwimmer { PlanId = plan2.Id, SwimmerId = dup.Id, LaneNo = 3, OrderNo = 1 });    // переносится
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        var levels = await db.HubGroupSwimmerLevels.OrderBy(l => l.HubGroupId).ToListAsync();
        Assert.Equal([(g1.Id, canon.Id, fast1.Id), (g2.Id, canon.Id, fast2.Id)],
            levels.Select(l => (l.HubGroupId, l.SwimmerId, l.LevelId)));
        var places = await db.LanePlanSwimmers.OrderBy(p => p.PlanId).ToListAsync();
        Assert.Equal([(plan1.Id, canon.Id, (int?)1, 0), (plan2.Id, canon.Id, (int?)3, 1)],
            places.Select(p => (p.PlanId, p.SwimmerId, p.LaneNo, p.OrderNo)));
    }

    [Fact]
    public async Task Merge_MovesTrainingRsvps_CanonicalAnswerWinsOnSameSession()
    {
        // FK ответов на пловца — каскад: без переноса удаление дубля молча уносило ответы (И-49).
        await using var db = CreateDb(nameof(Merge_MovesTrainingRsvps_CanonicalAnswerWinsOnSameSession));
        var canon = NewSwimmer("כהן", "דן");
        var dup = NewSwimmer("כהן", "דן");
        var g = new HubGroup { Name = "G", Slug = "g" };
        db.AddRange(canon, dup, g);
        await db.SaveChangesAsync();

        var mon = new DateOnly(2026, 10, 12);
        var tue = new DateOnly(2026, 10, 13);
        db.HubGroupTrainingRsvps.AddRange(
            new HubGroupTrainingRsvp { HubGroupId = g.Id, SessionDate = mon, SessionStart = "17:00", SwimmerId = canon.Id, Answer = "yes" },
            new HubGroupTrainingRsvp { HubGroupId = g.Id, SessionDate = mon, SessionStart = "17:00", SwimmerId = dup.Id, Answer = "no" },  // то же занятие
            new HubGroupTrainingRsvp { HubGroupId = g.Id, SessionDate = tue, SessionStart = "17:00", SwimmerId = dup.Id, Answer = "maybe" }); // переносится
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        var rsvps = await db.HubGroupTrainingRsvps.OrderBy(r => r.SessionDate).ToListAsync();
        Assert.Equal([(mon, canon.Id, "yes"), (tue, canon.Id, "maybe")],
            rsvps.Select(r => (r.SessionDate, r.SwimmerId!.Value, r.Answer)));
    }

    // ── A2: пересекающиеся пары отклоняются целиком, до любых изменений в БД ────

    [Fact]
    public async Task Merge_ThrowsOnOverlappingPairs()
    {
        await using var db = CreateDb(nameof(Merge_ThrowsOnOverlappingPairs));
        var a = NewSwimmer("A", "X");
        var b = NewSwimmer("B", "X");
        var c = NewSwimmer("C", "X");
        db.AddRange(a, b, c);
        await db.SaveChangesAsync();

        var service = new SwimmerMergeService(db);
        await Assert.ThrowsAsync<ArgumentException>(() => service.MergeAsync(
        [
            new SwimmerMergePair(a.Id, b.Id),
            new SwimmerMergePair(c.Id, b.Id),
        ], dryRun: false));

        Assert.Equal(3, await db.Swimmers.CountAsync());
        Assert.NotNull(await db.Swimmers.FindAsync(a.Id));
        Assert.NotNull(await db.Swimmers.FindAsync(b.Id));
        Assert.NotNull(await db.Swimmers.FindAsync(c.Id));
    }

    [Fact]
    public async Task Merge_ThrowsWhenSameCanonicalIdUsedTwice()
    {
        await using var db = CreateDb(nameof(Merge_ThrowsWhenSameCanonicalIdUsedTwice));
        var a = NewSwimmer("A", "X");
        var b = NewSwimmer("B", "X");
        var c = NewSwimmer("C", "X");
        db.AddRange(a, b, c);
        await db.SaveChangesAsync();

        var service = new SwimmerMergeService(db);
        await Assert.ThrowsAsync<ArgumentException>(() => service.MergeAsync(
        [
            new SwimmerMergePair(a.Id, b.Id),
            new SwimmerMergePair(a.Id, c.Id),
        ], dryRun: false));

        Assert.Equal(3, await db.Swimmers.CountAsync());
    }

    // ── Привязка к loglig (02.10.2026: подтверждённая привязка жила на обрезанной тени) ──

    private static Swimmer Linked(string last, string first, int logligId, string status = "Verified") => new()
    {
        LastName = last, FirstName = first, BirthYear = 2009,
        LogligId = logligId, LogligIdStatus = status, LogligIdSource = "auto",
        LogligIdSuggestedByUserId = 7, LogligIdSuggestedAt = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
        LogligIdVerifiedAt = new DateTime(2026, 9, 2, 0, 0, 0, DateTimeKind.Utc),
    };

    [Fact]
    public async Task Merge_DuplicateHasLoglig_CanonicalNot_MovesTheWholeLink()
    {
        // #7915 «רותם עין» (265495) → #8058 «רותם עין גל»: раньше привязка исчезала с дублем.
        await using var db = CreateDb(nameof(Merge_DuplicateHasLoglig_CanonicalNot_MovesTheWholeLink));
        var canon = NewSwimmer("עין גל", "רותם", 2009);
        var dup = Linked("עין", "רותם", 265495);
        db.AddRange(canon, dup);
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db).MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        Assert.Contains(report.Pairs.Single().Actions, a => a.StartsWith("Swimmer.LogligId ← дубль (265495"));
        var c = await db.Swimmers.AsNoTracking().SingleAsync();
        Assert.Equal((265495, "Verified", "auto", (int?)7), (c.LogligId, c.LogligIdStatus, c.LogligIdSource, c.LogligIdSuggestedByUserId));
        Assert.Equal(new DateTime(2026, 9, 2, 0, 0, 0, DateTimeKind.Utc), c.LogligIdVerifiedAt);
    }

    [Fact]
    public async Task Merge_BothLiveLogligIds_Conflict_NothingMerged()
    {
        await using var db = CreateDb(nameof(Merge_BothLiveLogligIds_Conflict_NothingMerged));
        var canon = Linked("כהן", "דנה", 111);
        var dup = Linked("כהן", "דנה", 222, "Suggested");
        db.AddRange(canon, dup);
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db).MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        var pair = report.Pairs.Single();
        Assert.Equal("conflict", pair.Status);
        Assert.Contains(pair.Conflicts, c => c.Contains("111") && c.Contains("222"));
        Assert.Equal(2, await db.Swimmers.CountAsync());
    }

    [Fact]
    public async Task Merge_CanonicalRejected_DuplicateVerified_LiveLinkWins()
    {
        // Rejected — метка «не он», а не привязка: как в LogligLinkService, живая её вытесняет.
        await using var db = CreateDb(nameof(Merge_CanonicalRejected_DuplicateVerified_LiveLinkWins));
        var canon = Linked("לוי", "נועה", 333, "Rejected");
        var dup = Linked("לוי", "נועה", 444);
        db.AddRange(canon, dup);
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db).MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        var c = await db.Swimmers.AsNoTracking().SingleAsync();
        Assert.Equal((444, "Verified"), (c.LogligId, c.LogligIdStatus));
    }

    [Fact]
    public async Task Merge_DuplicateRejected_CanonicalKeepsItsLink()
    {
        await using var db = CreateDb(nameof(Merge_DuplicateRejected_CanonicalKeepsItsLink));
        var canon = Linked("מזרחי", "עידו", 555);
        var dup = Linked("מזרחי", "עידו", 666, "Rejected");
        db.AddRange(canon, dup);
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db).MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        Assert.Contains(report.Pairs.Single().Actions, a => a.Contains("не перенесён"));
        Assert.Equal((555, "Verified"), await db.Swimmers.AsNoTracking().Select(s => new ValueTuple<int?, string?>(s.LogligId, s.LogligIdStatus)).SingleAsync());
    }

    [Fact]
    public async Task Merge_DryRun_LogligPlanReported_NothingWritten()
    {
        await using var db = CreateDb(nameof(Merge_DryRun_LogligPlanReported_NothingWritten));
        var canon = NewSwimmer("שחר בית און", "שחר", 2009);
        var dup = Linked("בית", "שחר", 277224);
        db.AddRange(canon, dup);
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db).MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)]);

        Assert.Contains(report.Pairs.Single().Actions, a => a.StartsWith("Swimmer.LogligId ← дубль (277224"));
        Assert.Null((await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == canon.Id)).LogligId);
        Assert.Equal(277224, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == dup.Id)).LogligId);
    }

    // ── Клуб пловца (Р95/Р98): таблицы без FK, склейка обязана их перенести ─────

    [Fact]
    public async Task Merge_NoFkSwimmerRefs_JournalAndVerificationMoved_DuplicateCandidateDeleted()
    {
        // 18.11.2026: после склеек на проде кандидат #64566 остался без пловца.
        await using var db = CreateDb(nameof(Merge_NoFkSwimmerRefs_JournalAndVerificationMoved_DuplicateCandidateDeleted));
        var canon = NewSwimmer("A", "X");
        var dup = NewSwimmer("A", "X");
        db.AddRange(canon, dup);
        await db.SaveChangesAsync();
        db.SwimmerClubChanges.Add(new SwimmerClubChange { SwimmerId = dup.Id, FromClubId = 1, ToClubId = 2, Source = "loglig" });
        db.SwimmerClubCandidates.AddRange(
            new SwimmerClubCandidate { SwimmerId = dup.Id, FromClubId = 2, ToClubId = 3 },
            new SwimmerClubCandidate { SwimmerId = canon.Id, FromClubId = 5, ToClubId = 6 });
        db.RecordVerifications.Add(new RecordVerification { RecordId = 1, Found = true, SwimmerId = dup.Id });
        db.SwimmerLogligClubs.AddRange(
            new SwimmerLogligClub { SwimmerId = dup.Id, LogligId = 7, ClubName = "X", CheckedAt = DateTime.UtcNow },
            new SwimmerLogligClub { SwimmerId = canon.Id, LogligId = 8, ClubName = "Y", CheckedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var report = await new SwimmerMergeService(db)
            .MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal("merged", report.Pairs.Single().Status);
        Assert.Equal(canon.Id, (await db.SwimmerClubChanges.AsNoTracking().SingleAsync()).SwimmerId);
        var candidate = await db.SwimmerClubCandidates.AsNoTracking().SingleAsync();
        Assert.Equal((canon.Id, 6), (candidate.SwimmerId, candidate.ToClubId));
        Assert.Equal(canon.Id, (await db.RecordVerifications.AsNoTracking().SingleAsync()).SwimmerId);
        // Ответ loglig дубля (Р112) — кэш его карточки: удаляется, у канона свой.
        Assert.Equal((canon.Id, 8), await db.SwimmerLogligClubs.AsNoTracking().Select(x => ValueTuple.Create(x.SwimmerId, x.LogligId)).SingleAsync());
    }

    /// <summary>
    /// Сторож без FK. <c>OrphanQuery_CoversEveryTableReferencingSwimmer</c> видит только таблицы с
    /// внешним ключом на Swimmers, а журнал и кандидаты смены клуба FK не имеют намеренно — и
    /// склейка их пропускала. Новая сущность со свойством SwimmerId должна попасть сюда, а в
    /// SwimmerMergeService — получить свой шаг переноса.
    /// </summary>
    [Fact]
    public void Merge_CoversEveryEntityWithSwimmerIdProperty()
    {
        using var db = CreateDb(nameof(Merge_CoversEveryEntityWithSwimmerIdProperty));
        Type[] covered =
        [
            typeof(ResultRecord), typeof(RelayMember), typeof(HubGroupMember), typeof(HubGroupUserMember),
            typeof(UserFavorite), typeof(UserMedia), typeof(HubGroupMedia), typeof(TrainingResult),
            typeof(CompetitionEntry), typeof(AppUser), typeof(HubGroupSwimmerLevel), typeof(LanePlanSwimmer),
            typeof(HubGroupBreak), typeof(HubGroupTrainingRsvp), typeof(LanePlanEvent),
            typeof(SwimmerClubChange), typeof(SwimmerClubCandidate), typeof(RecordVerification),
            typeof(SwimmerLogligClub),
        ];

        var withSwimmerId = db.Model.GetEntityTypes()
            .Where(t => t.FindProperty("SwimmerId") is not null)
            .Select(t => t.ClrType)
            .ToList();

        Assert.Empty(withSwimmerId.Except(covered).Select(t => t.Name));
    }
}
