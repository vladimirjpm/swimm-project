using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Сверка кандидатов на смену клуба с loglig (Р98): подтверждённая смена записывается с журналом
/// «loglig», прочие ждут со своим вердиктом, ответ loglig кэшируется на сутки, dry-run ничего не
/// пишет, закреплённого не трогаем. Сеть — подставной <see cref="ILogligClient"/>.
/// </summary>
public class SwimmerClubLogligCheckServiceTests
{
    private const int Dolphin = 438, Raanana = 449, Shoham = 446;

    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private sealed class FakeLoglig(Dictionary<int, string?> clubs) : ILogligClient
    {
        public List<int> Calls { get; } = [];
        public Action<int>? OnCall { get; set; }

        public Task<LogligPlayerCard?> GetPlayerCardAsync(int logligId, int? seasonId = null, CancellationToken ct = default)
        {
            Calls.Add(logligId);
            OnCall?.Invoke(logligId);
            return Task.FromResult(clubs.TryGetValue(logligId, out var club)
                ? new LogligPlayerCard("X", 2012, "F", club, [])
                : null);
        }

        public string BuildPublicProfileUrl(int logligId, int? seasonId = null, bool resultsTab = false) => "";
        public Task<int?> GetCompetitionSeasonIdAsync(int competitionLogligId, CancellationToken ct = default) => Task.FromResult<int?>(null);
        public Task<LogligCompetitionStanding?> GetCompetitionStandingAsync(int logligId, int scaleSampleEvents = 12, CancellationToken ct = default) =>
            Task.FromResult<LogligCompetitionStanding?>(null);
        public Task<LogligRegulationDoc?> GetRegulationAsync(int logligId, CancellationToken ct = default) =>
            Task.FromResult<LogligRegulationDoc?>(null);
        public Task<IReadOnlyList<LogligParticipant>> GetCompetitionParticipantsAsync(int competitionLogligId,
            IReadOnlyCollection<string>? wanted = null, int maxEvents = 60, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LogligParticipant>>([]);
    }

    private static SwimmerClubLogligCheckService Service(SwimmDbContext db, FakeLoglig loglig) =>
        new(db, loglig, NullLogger<SwimmerClubLogligCheckService>.Instance, TimeSpan.Zero);

    /// <summary>
    /// Пятеро кандидатов «Дельфин → Раанана»: loglig у 1 — Раанана, у 2 — Дельфин, у 3 — архив,
    /// у 4 — Шохам, у 5 карточка не открывается; 6 — без loglig-id, 7 — loglig-id только предложен.
    /// </summary>
    private static async Task SeedAsync(SwimmDbContext db, bool lockFirst = false)
    {
        db.Clubs.AddRange(
            new Club { Id = Dolphin, Name = "הפועל דולפין נתניה" },
            new Club { Id = Raanana, Name = "ע.ל.ה עצמה רעננה" },
            new Club { Id = Shoham, Name = "מכבי שוהם" });
        for (var i = 1; i <= 7; i++)
        {
            db.Swimmers.Add(new Swimmer
            {
                Id = i, LastName = $"S{i}", ClubId = Dolphin, ClubLocked = lockFirst && i == 1,
                LogligId = i == 6 ? null : 100 + i,
                LogligIdStatus = i == 6 ? null : i == 7 ? "Suggested" : "Verified",
            });
            db.SwimmerClubCandidates.Add(new SwimmerClubCandidate
            {
                SwimmerId = i, FromClubId = Dolphin, ToClubId = Raanana, Source = "import",
                LastSwimDate = new DateOnly(2026, 11, 5),
            });
        }
        await db.SaveChangesAsync();
    }

    private static FakeLoglig Loglig() => new(new()
    {
        [101] = "ע.ל.ה עצמה רעננה",
        [102] = "הפועל דולפין נתניה",
        [103] = "ארכיון איגוד",
        [104] = "מכבי שוהם",
        [107] = "ע.ל.ה עצמה רעננה",
    });

    [Fact]
    public async Task CheckPending_AppliesOnlyConfirmed_OthersWaitWithVerdict()
    {
        await using var db = CreateDb(nameof(CheckPending_AppliesOnlyConfirmed_OthersWaitWithVerdict));
        await SeedAsync(db);
        var loglig = Loglig();

        var report = await Service(db, loglig).CheckPendingAsync(SwimmerClubCheckScope.AllPending);

        Assert.Equal((7, 1), (report.Checked, report.Applied));
        Assert.Equal(5, report.Requests); // без loglig-id и с непроверенным id — в сеть не ходим
        var cards = await db.Swimmers.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.ClubId);
        Assert.Equal(Raanana, cards[1]);
        Assert.All(Enumerable.Range(2, 6), i => Assert.Equal(Dolphin, cards[i]));

        var log = Assert.Single(db.SwimmerClubChanges);
        Assert.Equal((1, (int?)Dolphin, (int?)Raanana, "loglig"), (log.SwimmerId, log.FromClubId, log.ToClubId, log.Source));
        Assert.Equal(new DateOnly(2026, 11, 5), log.LastSwimDate);

        var left = await db.SwimmerClubCandidates.AsNoTracking().ToDictionaryAsync(c => c.SwimmerId);
        Assert.False(left.ContainsKey(1)); // применённый кандидат удалён
        Assert.Equal(SwimmerClubLogligVerdicts.StillOld, left[2].Verdict);
        Assert.Equal(SwimmerClubLogligVerdicts.Archive, left[3].Verdict);
        Assert.Equal(SwimmerClubLogligVerdicts.OtherClub, left[4].Verdict);
        Assert.Equal("מכבי שוהם", left[4].LogligClubName);
        Assert.Equal(SwimmerClubLogligVerdicts.Unavailable, left[5].Verdict);
        Assert.Null(left[5].CheckedAt);
        Assert.Equal(SwimmerClubLogligVerdicts.NoLogligId, left[6].Verdict);
        Assert.Equal(SwimmerClubLogligVerdicts.NoLogligId, left[7].Verdict); // Suggested — не подтверждён
    }

    /// <summary>
    /// :2053 закрыт настройкой (09.12.2026): карточки не открываются, вердикты без свежего кэша остаются
    /// прежними — раньше отказ до сети затирал old/archive в unavailable у всех кандидатов.
    /// </summary>
    [Fact]
    public async Task Port2053Off_NoFetch_VerdictsKept_ReportSaysSkipped()
    {
        await using var db = CreateDb(nameof(Port2053Off_NoFetch_VerdictsKept_ReportSaysSkipped));
        await SeedAsync(db);
        await Service(db, Loglig()).CheckPendingAsync(SwimmerClubCheckScope.AllPending);
        foreach (var c in db.SwimmerClubCandidates) c.CheckedAt = DateTime.UtcNow.AddDays(-3); // кэш протух
        await db.SaveChangesAsync();
        var before = await db.SwimmerClubCandidates.AsNoTracking().ToDictionaryAsync(c => c.SwimmerId, c => c.Verdict);

        var settings = new AdminSettingsService(new Microsoft.Extensions.Caching.Memory.MemoryCache(
            Microsoft.Extensions.Options.Options.Create(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())));
        settings.Update(Swimm.Application.Mapping.OutboundPaceRules.Loglig2053ManualKey, "false");
        var loglig = Loglig();
        var report = await new SwimmerClubLogligCheckService(db, loglig,
            NullLogger<SwimmerClubLogligCheckService>.Instance, TimeSpan.Zero, settings).CheckPendingAsync(SwimmerClubCheckScope.AllPending);

        Assert.Empty(loglig.Calls);
        Assert.Equal(0, report.Requests);
        Assert.NotNull(report.Skipped);
        Assert.Contains("Loglig2053ManualEnabled", report.Skipped);
        var after = await db.SwimmerClubCandidates.AsNoTracking().ToDictionaryAsync(c => c.SwimmerId, c => c.Verdict);
        Assert.Equal(before, after);
        Assert.Equal(SwimmerClubLogligVerdicts.StillOld, after[2]);
        Assert.Equal(SwimmerClubLogligVerdicts.Archive, after[3]);
        Assert.Contains("Loglig2053ManualEnabled", Swimm.Application.Mapping.JobRunSummaries.SwimmerClubCheck(report));
    }

    [Fact]
    public async Task SecondRunSameDay_UsesCache_RetriesOnlyFailed()
    {
        await using var db = CreateDb(nameof(SecondRunSameDay_UsesCache_RetriesOnlyFailed));
        await SeedAsync(db);
        var loglig = Loglig();
        var svc = Service(db, loglig);
        await svc.CheckPendingAsync(SwimmerClubCheckScope.AllPending);
        loglig.Calls.Clear();

        var again = await svc.CheckPendingAsync(SwimmerClubCheckScope.AllPending);

        Assert.Equal([105], loglig.Calls);      // только та, что не открылась
        Assert.Equal(3, again.FromCache);       // 102, 103, 104 — из кэша
        Assert.Equal(0, again.Applied);
    }

    [Fact]
    public async Task UncheckedScope_SkipsAlreadyChecked()
    {
        await using var db = CreateDb(nameof(UncheckedScope_SkipsAlreadyChecked));
        await SeedAsync(db);
        (await db.SwimmerClubCandidates.SingleAsync(c => c.SwimmerId == 2)).Verdict = SwimmerClubLogligVerdicts.StillOld;
        await db.SaveChangesAsync();

        var report = await Service(db, Loglig()).CheckPendingAsync(SwimmerClubCheckScope.Unchecked);

        Assert.Equal(6, report.Checked);
        Assert.DoesNotContain(report.Verdicts, v => v.SwimmerId == 2);
    }

    [Fact]
    public async Task LockedSwimmer_NotChanged_EvenIfConfirmed()
    {
        await using var db = CreateDb(nameof(LockedSwimmer_NotChanged_EvenIfConfirmed));
        await SeedAsync(db, lockFirst: true);

        var report = await Service(db, Loglig()).CheckPendingAsync(SwimmerClubCheckScope.AllPending);

        Assert.Equal(0, report.Applied);
        Assert.Equal(Dolphin, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);
        Assert.Empty(db.SwimmerClubChanges);
        Assert.DoesNotContain(db.SwimmerClubCandidates, c => c.SwimmerId == 1);
    }

    [Fact]
    public async Task CardEditedMeanwhile_NotOverwritten()
    {
        await using var db = CreateDb(nameof(CardEditedMeanwhile_NotOverwritten));
        await SeedAsync(db);
        (await db.Swimmers.SingleAsync(s => s.Id == 1)).ClubId = Shoham; // админ поправил после заведения кандидата
        await db.SaveChangesAsync();

        var report = await Service(db, Loglig()).CheckPendingAsync(SwimmerClubCheckScope.AllPending);

        Assert.Equal(0, report.Applied);
        Assert.Equal(Shoham, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);
    }

    [Fact]
    public async Task Preview_ReportsVerdicts_WritesNothing()
    {
        await using var db = CreateDb(nameof(Preview_ReportsVerdicts_WritesNothing));
        await SeedAsync(db);
        db.SwimmerClubCandidates.RemoveRange(db.SwimmerClubCandidates);
        await db.SaveChangesAsync();
        var plans = Enumerable.Range(1, 3)
            .Select(i => new SwimmerClubChangePlan(i, $"S{i}", Dolphin, "D", Raanana, "R", new DateOnly(2026, 11, 5), false))
            .ToList();
        var progress = 0;

        var report = await Service(db, Loglig()).PreviewAsync(plans, (done, _) => progress = done);

        Assert.Equal(
            [SwimmerClubLogligVerdicts.Confirmed, SwimmerClubLogligVerdicts.StillOld, SwimmerClubLogligVerdicts.Archive],
            report.Verdicts.Select(v => v.Verdict));
        Assert.Equal(3, progress);
        Assert.All(report.Verdicts, v => Assert.False(v.Applied));
        Assert.Equal(Dolphin, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);
        Assert.Empty(db.SwimmerClubChanges);
        Assert.Empty(db.SwimmerClubCandidates);
    }

    [Fact]
    public async Task CheckSwimmer_IgnoresCache_AndApplies()
    {
        await using var db = CreateDb(nameof(CheckSwimmer_IgnoresCache_AndApplies));
        await SeedAsync(db);
        // В кэше вчерашний ответ «Дельфин», а сегодня loglig уже перевёл пловца в Раанану.
        var c = await db.SwimmerClubCandidates.SingleAsync(x => x.SwimmerId == 1);
        (c.Verdict, c.LogligId, c.LogligClubName, c.CheckedAt) =
            (SwimmerClubLogligVerdicts.StillOld, 101, "הפועל דולפין נתניה", DateTime.UtcNow.AddHours(-1));
        await db.SaveChangesAsync();
        var loglig = Loglig();

        var verdict = await Service(db, loglig).CheckSwimmerAsync(1);

        Assert.Equal([101], loglig.Calls);
        Assert.Equal((SwimmerClubLogligVerdicts.Confirmed, true, false), (verdict!.Verdict, verdict.Applied, verdict.FromCache));
        Assert.Equal(Raanana, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);
        Assert.Null(await Service(db, loglig).CheckSwimmerAsync(999));
    }

    // ── Этап 2б: ночной лимит ──────────────────────────────────────────────

    /// <summary>Лимит 2: старые кандидаты первыми (по дате появления), остальные с сетью — без вердикта до следующей ночи.</summary>
    [Fact]
    public async Task NightLimit_OldestFirst_RestUntouched()
    {
        await using var db = CreateDb(nameof(NightLimit_OldestFirst_RestUntouched));
        await SeedAsync(db);
        foreach (var c in db.SwimmerClubCandidates) c.CreatedAt = new DateTime(2026, 12, 1).AddDays(-c.SwimmerId); // 7 — старший
        await db.SaveChangesAsync();
        var loglig = Loglig();

        var report = await Service(db, loglig).CheckPendingAsync(SwimmerClubCheckScope.Unchecked, maxRequests: 2);

        Assert.Equal([105, 104], loglig.Calls);                        // 7 и 6 — без сети, затем 5, 4
        Assert.Equal((2, 3, (string?)null), (report.Requests, report.OverLimit, report.Stopped));
        var left = await db.SwimmerClubCandidates.AsNoTracking().ToDictionaryAsync(c => c.SwimmerId, c => c.Verdict);
        Assert.All(new[] { 1, 2, 3 }, i => Assert.Null(left[i]));
        Assert.Equal(SwimmerClubLogligVerdicts.OtherClub, left[4]);
        Assert.Equal(SwimmerClubLogligVerdicts.NoLogligId, left[7]);
    }

    /// <summary>Ответ из суточной памяти запроса не тратит и в лимит не идёт.</summary>
    [Fact]
    public async Task NightLimit_CacheNotCounted()
    {
        await using var db = CreateDb(nameof(NightLimit_CacheNotCounted));
        await SeedAsync(db);
        await Service(db, Loglig()).CheckPendingAsync(SwimmerClubCheckScope.AllPending);   // кэш на сутки у 2, 3, 4
        var loglig = Loglig();

        var report = await Service(db, loglig).CheckPendingAsync(SwimmerClubCheckScope.AllPending, maxRequests: 1);

        Assert.Equal([105], loglig.Calls);
        Assert.Equal((1, 3, 0), (report.Requests, report.FromCache, report.OverLimit));
    }

    /// <summary>Отказ :2053 (потолок / 429) — не «карточка не открылась»: вердикт не затирается, остальные ждут.</summary>
    [Fact]
    public async Task NightRefusal_NoUnavailable_RestWait()
    {
        await using var db = CreateDb(nameof(NightRefusal_NoUnavailable_RestWait));
        await SeedAsync(db);
        var loglig = new FakeLoglig(new() { [101] = "ע.ל.ה עצמה רעננה" });     // 102 «не открывается» — это отказ
        loglig.OnCall = id => { if (id == 102) Loglig2053Stop.Note("потолок дня"); };

        SwimmerClubCheckReport report;
        using (Loglig2053Stop.Watch())
            report = await Service(db, loglig).CheckPendingAsync(SwimmerClubCheckScope.Unchecked, maxRequests: 10);

        Assert.Equal([101, 102], loglig.Calls);
        Assert.Equal((1, 1, "потолок дня"), (report.Applied, report.Requests, report.Stopped));
        Assert.Equal(4, report.OverLimit);                                  // 102–105
        var left = await db.SwimmerClubCandidates.AsNoTracking().ToDictionaryAsync(c => c.SwimmerId, c => c.Verdict);
        Assert.All(new[] { 2, 3, 4, 5 }, i => Assert.Null(left[i]));
    }

    // Этап 3: повторная сверка — только сверенные старше 7 дней, старейшая сверка первой, не больше maxRequests.
    [Fact]
    public async Task Repeat_OnlyCheckedOlderThanWeek_OldestFirst_RespectsMaxRequests()
    {
        await using var db = CreateDb(nameof(Repeat_OnlyCheckedOlderThanWeek_OldestFirst_RespectsMaxRequests));
        await SeedAsync(db);
        void Set(int id, string? verdict, int? daysAgo)
        {
            var c = db.SwimmerClubCandidates.Single(x => x.SwimmerId == id);
            c.Verdict = verdict;
            c.CheckedAt = daysAgo is int d ? DateTime.UtcNow.AddDays(-d) : null;
            c.LogligClubName = "ארכיון איגוד";
        }
        Set(1, SwimmerClubLogligVerdicts.StillOld, 20);   // самая старая сверка — первая
        Set(2, SwimmerClubLogligVerdicts.StillOld, 10);
        Set(3, SwimmerClubLogligVerdicts.Archive, 9);     // за лимитом
        Set(4, SwimmerClubLogligVerdicts.OtherClub, 3);   // свежая — не берётся
        Set(5, null, null);                               // без вердикта — работа club-new
        await db.SaveChangesAsync();
        var loglig = Loglig();

        var report = await Service(db, loglig).CheckPendingAsync(SwimmerClubCheckScope.Repeat, maxRequests: 2);

        Assert.Equal([101, 102], loglig.Calls);
        Assert.Equal((2, 2, 1), (report.Checked + report.OverLimit - 1, report.Requests, report.OverLimit));
        Assert.Equal(Raanana, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);   // подтвердилась
        var left = await db.SwimmerClubCandidates.AsNoTracking().ToDictionaryAsync(c => c.SwimmerId, c => c.Verdict);
        Assert.Null(left[5]);
        Assert.Equal(SwimmerClubLogligVerdicts.OtherClub, left[4]);
    }
}
