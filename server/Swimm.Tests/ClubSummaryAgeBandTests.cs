using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Клубный зачёт по возрастным категориям (таб Clubs, решения Влада 28–29.11.2026):
/// <c>/api/club-summary?ageBand=</c> отбирает строки ДО подсчёта, места и очки не
/// пересчитываются — сумма категорий равна общему зачёту; <c>club_age_bands</c> overview —
/// кнопки только у выборки, где очки есть хотя бы в двух категориях; <c>age_band</c> строки
/// <c>/api/results</c> — тем же правилом. Само правило — AgeBandRuleTests.
/// </summary>
public class ClubSummaryAgeBandTests
{
    // Дата набора — 01.01.2024, сезон 2023/24: возраст = 2024 − год рождения.
    private const int Age12 = 2012, Age16 = 2008, Age30 = 1994;

    private static async Task SeedLadderAndRuleAsync(OverviewTestKit kit)
    {
        kit.Db.Categories.AddRange(
            new Category { Id = 3, Key = "results-kids-team", Name = "Kids", MinAge = 8, MaxAge = 10 },
            new Category { Id = 4, Key = "results-youth-team", Name = "Young", MinAge = 11, MaxAge = 14 },
            new Category { Id = 1, Key = "results-junior-results", Name = "Juniors", MinAge = 15, MaxAge = 17 },
            new Category { Id = 7, Key = "results-main", Name = "Adults", MinAge = 18, MaxAge = 24 },
            new Category { Id = 2, Key = "results-masters", Name = "Masters", MinAge = 25 },
            new Category { Id = 8, Key = "results-8-99", Name = "Age 8-99" });
        kit.Db.PointRulesClubs.Add(new PointRuleClubs
        {
            Version = "test", Scope = "all", EffectiveFrom = new DateOnly(2000, 1, 1), DefaultPoints = 0,
            Entries =
            [
                new PointRuleClubsEntry { Place = 1, Points = 30 },
                new PointRuleClubsEntry { Place = 2, Points = 28 },
                new PointRuleClubsEntry { Place = 3, Points = 26 },
            ]
        });
        await kit.Db.SaveChangesAsync();
    }

    private static Task<IReadOnlyList<ClubSummaryDto>> SummaryAsync(OverviewTestKit kit, Competition comp, string? band = null) =>
        new Swimm.Infrastructure.Repositories.ResultRepository(kit.Db, new NullCacheForBands())
            .GetClubSummaryAsync(new ResultFilter { CompetitionId = comp.Id, AgeBand = band });

    [Fact]
    public async Task Bands_SliceTheStanding_AndSumToAll()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(Bands_SliceTheStanding_AndSumToAll));
        await SeedLadderAndRuleAsync(kit);
        var comp = await kit.AddCompetitionAsync();
        var beta = await kit.AddClubAsync("Beta");
        var young = await kit.AddSwimmerAsync("Young", birthYear: Age12);
        var junior = await kit.AddSwimmerAsync("Junior", birthYear: Age16);
        var unknown = await kit.AddSwimmerAsync("NoYear", birthYear: 0);

        await kit.AddRowsAsync(
            kit.Row(comp, young, position: 1),               // Alpha 11–14: 30
            kit.Row(comp, junior, position: 2),              // Alpha 15–17: 28
            kit.Row(comp, junior, position: 3, club: beta),  // Beta 15–17: 26
            kit.Row(comp, unknown, position: 1, club: beta)); // Beta без возраста: 30 — только в «All»

        var all = await SummaryAsync(kit, comp);
        var youngBand = await SummaryAsync(kit, comp, "results-youth-team");
        var juniorBand = await SummaryAsync(kit, comp, "results-junior-results");

        Assert.Equal(58, all.Single(c => c.Club == "Alpha").Points);
        Assert.Equal(56, all.Single(c => c.Club == "Beta").Points);

        // Категория — срез, а не пересчёт: место 2 в «15–17» остаётся местом 2 (28, серебро).
        var a = Assert.Single(youngBand);
        Assert.Equal(("Alpha", 30, 1), (a.Club, a.Points, a.Gold));
        var alphaJ = juniorBand.Single(c => c.Club == "Alpha");
        Assert.Equal((28, 0, 1), (alphaJ.Points, alphaJ.Gold, alphaJ.Silver));
        Assert.Equal(26, juniorBand.Single(c => c.Club == "Beta").Points);

        // Сумма категорий = общий зачёт, кроме строк без возраста.
        Assert.Equal(all.Single(c => c.Club == "Alpha").Points, a.Points + alphaJ.Points);
        Assert.Equal(all.Single(c => c.Club == "Beta").Points - 30, juniorBand.Single(c => c.Club == "Beta").Points);
    }

    [Fact]
    public async Task UnknownBandKey_GivesEmptyStanding()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(UnknownBandKey_GivesEmptyStanding));
        await SeedLadderAndRuleAsync(kit);
        var comp = await kit.AddCompetitionAsync();
        await kit.AddRowsAsync(kit.Row(comp, await kit.AddSwimmerAsync("Y", birthYear: Age12), position: 1));

        Assert.Empty(await SummaryAsync(kit, comp, "results-8-99"));
        Assert.Empty(await SummaryAsync(kit, comp, "nope"));
    }

    [Fact]
    public async Task Relay_CountsByOldestLeg()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(Relay_CountsByOldestLeg));
        await SeedLadderAndRuleAsync(kit);
        var comp = await kit.AddCompetitionAsync();
        var legs = new[]
        {
            await kit.AddSwimmerAsync("L1", birthYear: Age12), await kit.AddSwimmerAsync("L2", birthYear: Age12),
            await kit.AddSwimmerAsync("L3", birthYear: Age12), await kit.AddSwimmerAsync("L4", birthYear: Age16),
        };
        var relay = new Relay
        {
            TeamName = "Alpha",
            Members = legs.Select((s, i) => new RelayMember { SwimmerId = s.Id, LegOrder = i + 1 }).ToList()
        };
        kit.Db.Relays.Add(relay);
        await kit.Db.SaveChangesAsync();
        var row = kit.Row(comp, legs[0], position: 1);
        row.RelayId = relay.Id;
        await kit.AddRowsAsync(row);

        // Владелец строки — двенадцатилетний, но старшему в команде 16: эстафета — «15–17».
        Assert.Empty(await SummaryAsync(kit, comp, "results-youth-team"));
        var j = Assert.Single(await SummaryAsync(kit, comp, "results-junior-results"));
        Assert.Equal(60, j.Points); // эстафета ×2
    }

    [Fact]
    public async Task OverviewBands_OnlyWhenTwoBandsScore()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(OverviewBands_OnlyWhenTwoBandsScore));
        await SeedLadderAndRuleAsync(kit);
        var comp = await kit.AddCompetitionAsync();
        var young = await kit.AddSwimmerAsync("Young", birthYear: Age12);
        var master = await kit.AddSwimmerAsync("Master", birthYear: Age30);
        var junior = await kit.AddSwimmerAsync("Junior", birthYear: Age16);

        // Одна категория с очками (у юниора 5-е место, 0 очков) — разбивки нет.
        await kit.AddRowsAsync(kit.Row(comp, young, position: 1), kit.Row(comp, junior, position: 5));
        Assert.Empty((await kit.OverviewAsync(comp)).ClubAgeBands);

        // Очки во второй категории — кнопки обеих, в порядке лестницы, с подписями по лестнице.
        await kit.AddRowsAsync(kit.Row(comp, master, position: 2));
        var bands = (await kit.OverviewAsync(comp)).ClubAgeBands;
        Assert.Equal(["results-youth-team", "results-masters"], bands.Select(b => b.Key));
        Assert.Equal(["11–14", "Masters 25+"], bands.Select(b => b.Label));
    }

    [Fact]
    public async Task Results_CarryAgeBand()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(Results_CarryAgeBand));
        await SeedLadderAndRuleAsync(kit);
        var comp = await kit.AddCompetitionAsync();
        await kit.AddRowsAsync(
            kit.Row(comp, await kit.AddSwimmerAsync("Y", birthYear: Age12), position: 1),
            kit.Row(comp, await kit.AddSwimmerAsync("N", birthYear: 0), position: 2));

        var (items, _, _) = await new Swimm.Infrastructure.Repositories.ResultRepository(kit.Db, new NullCacheForBands())
            .GetPagedAsync(new ResultFilter { CompetitionId = comp.Id }, 1, 50);

        Assert.Equal("results-youth-team", items.Single(i => i.LastName == "Y").AgeBand);
        Assert.Null(items.Single(i => i.LastName == "N").AgeBand);
    }

    [Fact]
    public async Task SwimmerPoints_BandsComeFromProtocol_WithAndWithoutPoints()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(SwimmerPoints_BandsComeFromProtocol_WithAndWithoutPoints));
        await SeedLadderAndRuleAsync(kit);
        var rus = new Country { CountryCode = "RUS", CountryName = "RUS" };
        kit.Db.PointRulesClubs.Add(new PointRuleClubs
        {
            Version = "rus.swimmer-points", Scope = "all", EffectiveFrom = new DateOnly(2001, 1, 1), // новее правила-заглушки
            RelayMultiplier = 1, Country = rus, ScoringMethod = ClubScoringMethods.SwimmerPoints, IsUnofficial = true,
        });
        var comp = await kit.AddCompetitionAsync(c => c.Country = rus);
        var beta = await kit.AddClubAsync("Beta");
        // Возраст в сезоне у обоих — 12, но группу решает протокол, а не год рождения.
        var kid = await kit.AddSwimmerAsync("Kid", birthYear: Age12);
        var teen = await kit.AddSwimmerAsync("Teen", birthYear: Age12);
        var relay = new Relay { TeamName = "Beta" };
        kit.Db.Relays.Add(relay);
        await kit.Db.SaveChangesAsync();

        ResultRecord In(string category, ResultRecord row, decimal? points = null)
        {
            row.EventCategory = category;
            row.SeriesPoints = points;
            return row;
        }
        var relayRow = In("mix-10-11", kit.Row(comp, kid, position: 1, club: beta));
        relayRow.RelayId = relay.Id;
        await kit.AddRowsAsync(
            In("9", kit.Row(comp, kid, position: 1)),
            In("10-11", kit.Row(comp, kid, position: 2)),
            relayRow,
            In("12-13", kit.Row(comp, teen, position: 1), 60m),
            In("open", kit.Row(comp, teen, position: 3)));

        var bands = (await kit.OverviewAsync(comp)).ClubAgeBands;
        Assert.Equal(
            [("9", "9", false), ("10-11", "10–11", false), ("12-13", "12–13", true)],
            bands.Select(b => (b.Key, b.Label, b.HasPoints)));

        // Группа без очков: клубы по медалям (Beta — золото эстафеты), а не по алфавиту.
        var young = await SummaryAsync(kit, comp, "10-11");
        Assert.Equal([("Beta", 0, 1), ("Alpha", 0, 0)], young.Select(c => (c.Club, c.Points, c.Gold)));
        Assert.Equal(60, Assert.Single(await SummaryAsync(kit, comp, "12-13")).Points);
        // Полос лестницы у такого зачёта нет.
        Assert.Empty(await SummaryAsync(kit, comp, "results-youth-team"));

        var (items, _, _) = await new Swimm.Infrastructure.Repositories.ResultRepository(kit.Db, new NullCacheForBands())
            .GetPagedAsync(new ResultFilter { CompetitionId = comp.Id }, 1, 50);
        Assert.Equal([null, "10-11", "10-11", "12-13", "9"],
            items.Select(i => i.AgeBand).OrderBy(b => b, StringComparer.Ordinal));
    }

    /// <summary>Кэш всегда промахивается — каждый вызов идёт в базу.</summary>
    private sealed class NullCacheForBands : Swimm.Application.Abstractions.ICacheService
    {
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveAsync(string key) => Task.CompletedTask;
        public Task InvalidateAllAsync() => Task.CompletedTask;
    }
}
