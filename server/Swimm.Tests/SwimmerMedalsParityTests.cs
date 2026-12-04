using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories;
using Swimm.Infrastructure.Repositories.SwimCards;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Плитка Medals шапки пловца и попап Medals обязаны давать ОДНО число (план swimmer-hero-kpi,
/// этап С1): счётчик <c>medals</c> сводки (<see cref="SwimmerPageBuilder.Summary"/> по строкам
/// <see cref="SwimmerPageRepository"/>) и длина <c>/swims?medals=true</c>
/// (<see cref="SwimCardsRepository"/>). Оба считают через <see cref="MedalRule"/>; набор строк —
/// личные плюс эстафеты по членству. Строки с подвохом: эстафета, где пловец — НЕ владелец строки;
/// помеченная SuspectReason (Р76 — медаль сохраняет); prelim, «כללי», снятый, лига без наград.
/// </summary>
public class SwimmerMedalsParityTests
{
    private static SwimmReadDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmReadDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private sealed class NullCacheService : ICacheService
    {
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveAsync(string key) => Task.CompletedTask;
        public Task InvalidateAllAsync() => Task.CompletedTask;
    }

    /// <summary>Пустая сезонная таблица: SB тут не проверяется (его держат MySwimsRepositoryTests).</summary>
    private sealed class EmptySeasonBestRepository : ISeasonBestRepository
    {
        public Task<SeasonBestTableDto> GetSeasonBestTableAsync(int? season, CancellationToken ct = default) =>
            Task.FromResult(new SeasonBestTableDto { Season = season ?? 0, SeasonLabel = "", Data = [] });
        public Task<SeasonBestNationalDto> GetNationalSeasonBestAsync(
            string style, string distance, string? poolType, int? season, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SeasonBestListDto> GetSeasonBestListAsync(SeasonBestListQuery query, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<SeasonBestOptionsDto> GetSeasonBestOptionsAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed record Seeded(Swimmer Swimmer, Dictionary<string, long> Ids);

    /// <summary>Сезон 2025/26 — восемь строк с разными исходами плюс медаль прошлого сезона.</summary>
    private static async Task<Seeded> SeedAsync(SwimmReadDbContext db)
    {
        var style = new Style { Name = "freestyle" };
        var club = new Club { Name = "מועדון", NameEn = "Club" };
        var award = new Competition { Name = "Winter champs", Date = "10/12/2025", PoolType = PoolTypes.Short, IsAward = true };
        var league = new Competition { Name = "League", Date = "15/11/2025", PoolType = PoolTypes.Short, IsAward = false };
        var lastSeason = new Competition { Name = "Summer champs", Date = "20/07/2025", PoolType = PoolTypes.Long, IsAward = true };
        var swimmer = new Swimmer { FirstName = "דנה", LastName = "כהן", BirthYear = 2012, Gender = "female" };
        var owner = new Swimmer { FirstName = "רוני", LastName = "לוי", BirthYear = 2012, Gender = "female" };
        var relay = new Relay { TeamName = "Club A", SwimmersName = "רוני לוי, דנה כהן" };
        db.AddRange(style, club, award, league, lastSeason, swimmer, owner, relay);
        await db.SaveChangesAsync();

        var dec = new DateTime(2025, 12, 10);
        var rows = new Dictionary<string, ResultRecord>
        {
            ["gold"] = Row(swimmer, award, style, club, dec, 1, heat: HeatTypes.Final),
            ["prelim"] = Row(swimmer, award, style, club, dec, 1, heat: HeatTypes.Prelim, distance: "200"),
            ["open"] = Row(swimmer, award, style, club, dec, 2, round: ResultRounds.FinalOpen, distance: "400"),
            ["dq"] = Row(swimmer, award, style, club, dec, 3, timeFail: true, distance: "800"),
            ["suspect"] = Row(swimmer, award, style, club, dec, 3, suspect: "manual", distance: "1500"),
            ["fourth"] = Row(swimmer, award, style, club, dec, 4, distance: "50"),
            ["league"] = Row(swimmer, league, style, club, new DateTime(2025, 11, 15), 1),
            // Эстафета: строка у ДРУГОЙ ноги, пловец виден только через RelayMembers.
            ["relay"] = Row(owner, award, style, club, dec, 2, relayId: relay.Id),
            ["lastSeason"] = Row(swimmer, lastSeason, style, club, new DateTime(2025, 7, 20), 1),
        };
        db.Results.AddRange(rows.Values);
        db.Add(new RelayMember { RelayId = relay.Id, SwimmerId = owner.Id, LegOrder = 1 });
        db.Add(new RelayMember { RelayId = relay.Id, SwimmerId = swimmer.Id, LegOrder = 2 });
        await db.SaveChangesAsync();
        return new Seeded(swimmer, rows.ToDictionary(kv => kv.Key, kv => kv.Value.Id));
    }

    private static ResultRecord Row(
        Swimmer s, Competition c, Style st, Club club, DateTime date, int? position,
        string? heat = null, string? round = null, bool timeFail = false, string? suspect = null,
        int? relayId = null, string distance = "100") => new()
        {
            SwimmerId = s.Id,
            CompetitionId = c.Id,
            StyleId = st.Id,
            ClubId = club.Id,
            RelayId = relayId,
            CompetitionDate = DateTime.SpecifyKind(date, DateTimeKind.Unspecified),
            Distance = distance,
            Gender = "female",
            EventStyleAge = "13",
            Position = position,
            HeatType = heat,
            Round = round,
            TimeFail = timeFail,
            SuspectReason = suspect,
            TimeMillisecond = timeFail ? null : 60000,
            TimeOriginal = timeFail ? "DQ" : "01:00.00",
            InternationalPoints = 400,
        };

    private static int Total(MedalCountsDto m) => m.Gold + m.Silver + m.Bronze;

    [Theory]
    [InlineData(2025)]
    [InlineData(null)]   // ∞ — карьера
    public async Task SummaryMedals_EqualsMedalsOnlyList(int? season)
    {
        await using var db = CreateDb($"{nameof(SummaryMedals_EqualsMedalsOnlyList)}_{season}");
        var seeded = await SeedAsync(db);
        var id = seeded.Swimmer.Id;

        var rows = await new SwimmerPageRepository(db, new NullCacheService()).GetSwimsAsync(id);
        var summary = SwimmerPageBuilder.Summary(rows, season, new Dictionary<int, string?>());
        var list = await new SwimCardsRepository(db, new EmptySeasonBestRepository())
            .GetSwimmerSwimsAsync(id, season, medalsOnly: true);

        Assert.Equal(Total(summary.Medals), list.Count);

        var expected = new[] { "gold", "suspect", "relay" }
            .Concat(season is null ? ["lastSeason"] : Array.Empty<string>())
            .Select(k => seeded.Ids[k]).OrderBy(x => x);
        Assert.Equal(expected, list.Select(s => s.ResultId).OrderBy(x => x));

        // Р76: помеченная строка медаль сохраняет и несёт причину (И11).
        Assert.Equal("manual", list.Single(s => s.ResultId == seeded.Ids["suspect"]).SuspectReason);
        // Эстафета: участники перечислены, строка помечена.
        var relay = list.Single(s => s.ResultId == seeded.Ids["relay"]);
        Assert.True(relay.IsRelay);
        Assert.Contains(id, relay.MemberSwimmerIds);
    }

    [Fact]
    public async Task SummaryMedals_IgnoreFinalOpenSection()
    {
        // До 04.12.2026 сводка считала «כללי» (Р43) медалью, а клиент — нет.
        await using var db = CreateDb(nameof(SummaryMedals_IgnoreFinalOpenSection));
        var seeded = await SeedAsync(db);
        var rows = await new SwimmerPageRepository(db, new NullCacheService()).GetSwimsAsync(seeded.Swimmer.Id);

        var summary = SwimmerPageBuilder.Summary(rows, 2025, new Dictionary<int, string?>());

        Assert.Equal(1, summary.Medals.Gold);    // gold (prelim и лига — не медали)
        Assert.Equal(1, summary.Medals.Silver);  // relay («כללי» — нет)
        Assert.Equal(1, summary.Medals.Bronze);  // suspect (снятый — нет)
    }

    [Fact]
    public async Task AllSwims_OfSeason_IncludeEveryRow_WithoutMedia()
    {
        await using var db = CreateDb(nameof(AllSwims_OfSeason_IncludeEveryRow_WithoutMedia));
        var seeded = await SeedAsync(db);

        var list = await new SwimCardsRepository(db, new EmptySeasonBestRepository())
            .GetSwimmerSwimsAsync(seeded.Swimmer.Id, 2025, medalsOnly: false);

        Assert.Equal(8, list.Count);   // всё, кроме прошлого сезона
        Assert.All(list, s => Assert.IsType<SwimCardDto>(s));
        // Свежие сверху.
        Assert.Equal(list.OrderByDescending(s => s.Date).Select(s => s.ResultId), list.Select(s => s.ResultId));
        // Входы правила медали и PB приезжают.
        var gold = list.Single(s => s.ResultId == seeded.Ids["gold"]);
        Assert.True(gold.IsAward);
        Assert.Equal(HeatTypes.Final, gold.HeatType);
        Assert.True(gold.IsPb);
        Assert.False(list.Single(s => s.ResultId == seeded.Ids["suspect"]).IsPb);   // Р76: PB не даём
    }

    [Theory]
    [InlineData(true, false, null, null, 1, true)]
    [InlineData(true, false, HeatTypes.Final, null, 3, true)]
    [InlineData(true, false, HeatTypes.Prelim, null, 1, false)]
    [InlineData(true, false, HeatTypes.Extra, null, 1, false)]
    [InlineData(true, false, null, ResultRounds.FinalOpen, 1, false)]
    [InlineData(true, true, null, null, 1, false)]
    [InlineData(false, false, null, null, 1, false)]
    [InlineData(true, false, null, null, 4, false)]
    [InlineData(true, false, null, null, null, false)]
    public void MedalRule_MirrorsClientIsMedalPlace(
        bool award, bool timeFail, string? heat, string? round, int? place, bool expected) =>
        Assert.Equal(expected, MedalRule.IsMedal(award, timeFail, heat, round, place));

    [Theory]
    [InlineData("world", "masters", "45-49", "world", "masters 45-49")]
    [InlineData("country", "masters", "45-49", "masters", "masters 45-49")]
    [InlineData("country", "open", "", "national", "open")]
    [InlineData("country", "age", "12", "age", "age 12")]
    public void HeldRecord_KindAndScope_ForRecordBadge(
        string regionType, string category, string ageKey, string kind, string scope)
    {
        var dto = SwimmerHeldRecordMapping.ToDto(new HeldRecordRow(
            regionType, "ISR", category, ageKey, "female", "25m", "freestyle", "100m",
            "1:00.00", "2025-12-10", IssueReason: "manual"));

        Assert.Equal(kind, dto.Kind);
        Assert.Equal(scope, dto.Scope);
        Assert.Equal("100", dto.Distance);
        Assert.Equal("manual", dto.Quality?.Reason);   // И11
    }
}
