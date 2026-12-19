using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.Inbox;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Секция <c>cards</c> «что качать» (19.12.2026): список карточек для кандидатов смены клуба и разбор карточки,
/// уже лежащей в папке, штатной сверкой клуба. Карточка — настоящая фикстура loglig (игрок 304199).
/// </summary>
public class InboxCardServiceTests
{
    private const int Dolphin = 438, Raanana = 449;
    private static readonly DateTime Now = new(2026, 12, 19, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Day = new(2026, 12, 19);

    private static SwimmDbContext Db() =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase("inbox-cards-" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static string CardHtml() => File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "Fixtures", "Loglig", "loglig-player-304199.html"));

    private sealed class NoNetLoglig : ILogligClient
    {
        public Task<LogligPlayerCard?> GetPlayerCardAsync(int logligId, int? seasonId = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("в сеть ходить нельзя");
        public string BuildPublicProfileUrl(int logligId, int? seasonId = null, bool resultsTab = false) =>
            $"https://loglig.test/Players/Details/{logligId}";
        public Task<int?> GetCompetitionSeasonIdAsync(int competitionLogligId, CancellationToken ct = default) => Task.FromResult<int?>(null);
        public Task<LogligCompetitionStanding?> GetCompetitionStandingAsync(int logligId, int scaleSampleEvents = 12, CancellationToken ct = default) =>
            Task.FromResult<LogligCompetitionStanding?>(null);
        public Task<LogligRegulationDoc?> GetRegulationAsync(int logligId, CancellationToken ct = default) =>
            Task.FromResult<LogligRegulationDoc?>(null);
        public Task<IReadOnlyList<LogligParticipant>> GetCompetitionParticipantsAsync(int competitionLogligId,
            IReadOnlyCollection<string>? wanted = null, int maxEvents = 60, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<LogligParticipant>>([]);
    }

    private sealed class Store(Dictionary<string, string> files) : IInboxBlobStore
    {
        public bool IsConfigured => true;
        public IReadOnlyList<InboxBlob> Blobs => files.Select(f => new InboxBlob(f.Key, "etag-" + f.Value.Length, f.Value.Length, Now)).ToList();
        public Task<IReadOnlyList<InboxBlob>> ListAsync(string prefix, CancellationToken ct) => Task.FromResult(Blobs);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct) =>
            Task.FromResult<Stream>(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(files[path])));
    }

    private static InboxCardService Service(SwimmDbContext db, Store store)
    {
        var loglig = new NoNetLoglig();
        var check = new SwimmerClubLogligCheckService(db, loglig, NullLogger<SwimmerClubLogligCheckService>.Instance, TimeSpan.Zero);
        return new InboxCardService(db, loglig, check, store, NullLogger<InboxCardService>.Instance);
    }

    /// <summary>Сабина (304199, 2017) — кандидат «from → to»; второй пловец без подтверждённого loglig-id.</summary>
    private static async Task SeedAsync(SwimmDbContext db, int from, int to, string? verdict = null, int loglig = 304199)
    {
        db.Clubs.AddRange(
            new Club { Id = Dolphin, Name = "הפועל דולפין נתניה" },
            new Club { Id = Raanana, Name = "ע.ל.ה עצמה רעננה" });
        db.Swimmers.AddRange(
            new Swimmer { Id = 1, FirstName = "סבינה", LastName = "ברנצב", BirthYear = 2017, ClubId = from, LogligId = loglig, LogligIdStatus = "Verified" },
            new Swimmer { Id = 2, FirstName = "א", LastName = "ב", BirthYear = 2010, ClubId = from, LogligId = 555, LogligIdStatus = "Suggested" });
        db.SwimmerClubCandidates.AddRange(
            new SwimmerClubCandidate { SwimmerId = 1, FromClubId = from, ToClubId = to, LastSwimDate = new DateOnly(2026, 12, 1), Source = "import", Verdict = verdict },
            new SwimmerClubCandidate { SwimmerId = 2, FromClubId = from, ToClubId = to, LastSwimDate = new DateOnly(2026, 12, 2), Source = "import" });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Lists_candidates_with_verified_loglig_id()
    {
        await using var db = Db();
        await SeedAsync(db, Raanana, Dolphin, SwimmerClubLogligVerdicts.Unavailable);

        var cards = await Service(db, new Store([])).GetCardsAsync([], Day, Now);

        var card = Assert.Single(cards);
        Assert.Equal(304199, card.LogligId);
        Assert.Equal("סבינה ברנצב", card.Name);
        Assert.Equal(2017, card.BirthYear);
        Assert.Equal("club", card.Reason);
        Assert.Equal("Клуб сейчас: «ע.ל.ה עצמה רעננה» или «הפועל דולפין נתניה»?", card.Question);
        Assert.Equal("https://loglig.test/Players/Details/304199", card.Url);
        Assert.Equal("player-304199.html", card.Filename);
        Assert.Equal("inbox/ISR/_cards/", card.Folder);
        Assert.Equal("to_download", card.Status);
    }

    [Fact]
    public async Task Card_in_folder_confirms_club_change_and_leaves_the_list()
    {
        await using var db = Db();
        // Карточка loglig показывает «Дельфин» — новый клуб кандидата: смена применяется.
        await SeedAsync(db, Raanana, Dolphin);
        var store = new Store(new() { ["ISR/_cards/player-304199.html"] = CardHtml() });

        var cards = await Service(db, store).GetCardsAsync(store.Blobs, Day, Now);

        Assert.Empty(cards);
        Assert.Equal(Dolphin, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);
        Assert.False(await db.SwimmerClubCandidates.AnyAsync(c => c.SwimmerId == 1));
        var change = await db.SwimmerClubChanges.AsNoTracking().SingleAsync();
        Assert.Equal((Raanana, Dolphin, SwimmerClubChangeSources.Loglig), (change.FromClubId!.Value, change.ToClubId, change.Source));
    }

    [Fact]
    public async Task Card_showing_old_club_gets_verdict_and_leaves_the_list_without_change()
    {
        await using var db = Db();
        await SeedAsync(db, Dolphin, Raanana);
        var store = new Store(new() { ["ISR/_cards/player-304199.html"] = CardHtml() });

        var cards = await Service(db, store).GetCardsAsync(store.Blobs, Day, Now);

        Assert.Empty(cards);
        Assert.Equal(Dolphin, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);
        Assert.Equal(SwimmerClubLogligVerdicts.StillOld,
            (await db.SwimmerClubCandidates.AsNoTracking().SingleAsync(c => c.SwimmerId == 1)).Verdict);
    }

    [Fact]
    public async Task Someone_elses_card_or_garbage_is_not_applied_and_asks_again()
    {
        await using var db = Db();
        // Файл назван под другого игрока (777), а внутри карточка Сабины: имя и год не сходятся с нашим пловцом.
        db.Clubs.AddRange(new Club { Id = Dolphin, Name = "הפועל דולפין נתניה" }, new Club { Id = Raanana, Name = "ע.ל.ה עצמה רעננה" });
        db.Swimmers.AddRange(
            new Swimmer { Id = 1, FirstName = "דני", LastName = "כהן", BirthYear = 2009, ClubId = Raanana, LogligId = 777, LogligIdStatus = "Verified" },
            new Swimmer { Id = 2, FirstName = "סבינה", LastName = "ברנצב", BirthYear = 2017, ClubId = Raanana, LogligId = 888, LogligIdStatus = "Verified" });
        db.SwimmerClubCandidates.AddRange(
            new SwimmerClubCandidate { SwimmerId = 1, FromClubId = Raanana, ToClubId = Dolphin, LastSwimDate = new DateOnly(2026, 12, 2), Source = "import" },
            new SwimmerClubCandidate { SwimmerId = 2, FromClubId = Raanana, ToClubId = Dolphin, LastSwimDate = new DateOnly(2026, 12, 1), Source = "import" });
        await db.SaveChangesAsync();
        var store = new Store(new()
        {
            ["ISR/_cards/player-777.html"] = CardHtml(),
            ["ISR/_cards/player-888.html"] = "<html>это не карточка</html>",
        });

        var cards = await Service(db, store).GetCardsAsync(store.Blobs, Day, Now);

        Assert.Equal([777, 888], cards.Select(c => c.LogligId));
        Assert.All(cards, c => Assert.Equal("redownload", c.Status));
        Assert.All(await db.Swimmers.AsNoTracking().ToListAsync(), s => Assert.Equal(Raanana, s.ClubId));
        Assert.Equal(2, await db.SwimmerClubCandidates.CountAsync(c => c.Verdict == null));
    }

    [Fact]
    public async Task Club_sent_in_report_is_checked_at_once_without_a_file()
    {
        await using var db = Db();
        await SeedAsync(db, Raanana, Dolphin);
        var cards = Service(db, new Store([]));
        var inbox = new InboxService(db, cards: cards);

        // Чужой loglig-id — карточку не ждём; без клуба — просто попытка в журнале.
        Assert.False((await inbox.ReportAsync(1, new("card999", "found", Club: "הפועל דולפין נתניה"), Day, Now)).Accepted);
        Assert.True((await inbox.ReportAsync(1, new("card304199", "not_found"), Day, Now)).Accepted);
        Assert.Equal(Raanana, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);

        var outcome = await inbox.ReportAsync(1, new("card304199", "found", Club: "הפועל דולפין נתניה", Gender: "נקבה"), Day, Now);

        Assert.True(outcome.Accepted);
        Assert.NotNull(outcome.Verdict);
        Assert.Equal(Dolphin, (await db.Swimmers.AsNoTracking().SingleAsync(s => s.Id == 1)).ClubId);
        Assert.False(await db.SwimmerClubCandidates.AnyAsync(c => c.SwimmerId == 1));
        Assert.Equal("female", (await db.SwimmerLogligClubs.AsNoTracking().SingleAsync(c => c.SwimmerId == 1)).Gender);
        Assert.Empty(await cards.GetCardsAsync([], Day, Now));
        Assert.Equal(2, await db.InboxAttempts.CountAsync());
    }

    [Theory]
    [InlineData("ISR/_cards/player-304199.html", 304199)]
    [InlineData("isr/_cards/Player-304199.HTM", 304199)]
    [InlineData("ISR/_cards/player-0.html", null)]
    [InlineData("ISR/_cards/304199.html", null)]
    [InlineData("ISR/_cards/sub/player-1.html", null)]
    [InlineData("ISR/20261222_comp1/player-1.html", null)]
    [InlineData(null, null)]
    public void LogligIdOf_reads_card_file_name(string? path, int? expected) =>
        Assert.Equal(expected, InboxCardRules.LogligIdOf(path));

    [Fact]
    public void Cards_folder_is_not_a_competition_folder() =>
        Assert.Null(InboxPathRules.Parse("ISR/_cards/player-304199.html"));

    [Fact]
    public async Task Card_is_asked_once_a_day()
    {
        await using var db = Db();
        await SeedAsync(db, Raanana, Dolphin, SwimmerClubLogligVerdicts.Unavailable);
        // Друг сегодня уже пробовал (страница не открылась) — до завтра не просим.
        var store = new Store(new()
        {
            ["ISR/_cards/links.json"] = "{\"304199\": {\"checkedAt\": \"2026-12-19T09:00:00+02:00\", \"attemptDate\": \"2026-12-19\", \"attemptsToday\": 1}}",
        });

        var card = Assert.Single(await Service(db, store).GetCardsAsync(store.Blobs, Day, Now));
        Assert.Equal("waiting", card.Status);
        Assert.Equal(1, card.Check!.ChecksPerDay);
        Assert.Equal(1, card.Check.AttemptsToday);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 6, 0, 0, TimeSpan.FromHours(2)), card.Check.NextCheckAt);

        // Назавтра счётчик обнулился — снова просим.
        var next = Assert.Single(await Service(db, store).GetCardsAsync(store.Blobs, Day.AddDays(1), Now.AddDays(1)));
        Assert.Equal("to_download", next.Status);
        Assert.Equal(0, next.Check!.AttemptsToday);
    }
}
