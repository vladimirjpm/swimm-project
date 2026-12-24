using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Repositories;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Правило «по медалям» (<see cref="ClubScoringMethods.Medals"/>, решение Влада 24.12.2026):
/// старт без очков в протоколе. Вес медали решает порядок и место клуба, очков наружу нет;
/// привязывает правило <see cref="MedalRuleAssignment"/>, выбор человека не трогает.
/// </summary>
public class MedalClubRuleTests
{
    private sealed record Seed(OverviewTestKit Kit, Country Rus, PointRuleClubs Medals, PointRuleClubs Swimmers)
        : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Kit.DisposeAsync();

        public Task<Competition> MeetAsync(int? eventId = null, Action<Competition>? setup = null) =>
            Kit.AddCompetitionAsync(c =>
            {
                c.Country = Rus;
                c.IsAward = true;
                c.EventId = eventId;
                setup?.Invoke(c);
            });

        /// <summary>Первым — клуб «Alpha» из набора; медали клуба — золото, серебро, бронза.</summary>
        public async Task MedalsAsync(Competition comp, Club club, int gold, int silver, int bronze, decimal? points = null)
        {
            var swimmer = await Kit.AddSwimmerAsync(club.Name);
            var places = Enumerable.Repeat(1, gold).Concat(Enumerable.Repeat(2, silver)).Concat(Enumerable.Repeat(3, bronze));
            await Kit.AddRowsAsync(places.Select(place =>
            {
                var row = Kit.Row(comp, swimmer, position: place, club: club);
                row.EventCategory = "10-11";
                row.SeriesPoints = points;
                return row;
            }).ToArray());
        }

        public Task AssignAsync(params Competition[] days) =>
            MedalRuleAssignment.ApplyAsync(Kit.Db, days.Select(d => d.Id).ToList());
    }

    private static async Task<Seed> CreateAsync(string name)
    {
        var kit = await OverviewTestKit.CreateAsync(name);
        var rus = new Country { CountryCode = "RUS", CountryName = "RUS" };
        var medals = new PointRuleClubs
        {
            Version = "medals", Scope = "all", EffectiveFrom = new DateOnly(2000, 1, 1), ManualOnly = true,
            MaxScoringPlace = 3, RelayMultiplier = 1, ScoringMethod = ClubScoringMethods.Medals,
            Entries =
            [
                new PointRuleClubsEntry { Place = 1, Points = 10000 },
                new PointRuleClubsEntry { Place = 2, Points = 100 },
                new PointRuleClubsEntry { Place = 3, Points = 1 },
            ],
        };
        var swimmers = new PointRuleClubs
        {
            Version = "rus.swimmer-points", Scope = "all", EffectiveFrom = new DateOnly(2000, 1, 1), Country = rus,
            RelayMultiplier = 1, ScoringMethod = ClubScoringMethods.SwimmerPoints, IsUnofficial = true,
        };
        kit.Db.AddRange(rus, medals, swimmers);
        await kit.Db.SaveChangesAsync();
        return new Seed(kit, rus, medals, swimmers);
    }

    [Fact]
    public async Task NoPrintedPoints_GoldBeatsAnySilver_AndNoPointsAreShown()
    {
        await using var s = await CreateAsync(nameof(NoPrintedPoints_GoldBeatsAnySilver_AndNoPointsAreShown));
        var comp = await s.MeetAsync();
        var gold = await s.Kit.AddClubAsync("Zeta");
        await s.MedalsAsync(comp, s.Kit.Club, gold: 0, silver: 10, bronze: 5);
        await s.MedalsAsync(comp, gold, gold: 1, silver: 0, bronze: 0);

        await s.AssignAsync(comp);
        await new ClubStandingService(s.Kit.Db).RebuildForCompetitionAsync(comp.Id);

        Assert.Equal(s.Medals.Id, comp.PointRuleClubsId);
        var standing = s.Kit.Db.ClubCompetitionStandings.OrderBy(x => x.Rank).ToList();
        Assert.Equal([(gold.Id, 1, 0), (s.Kit.Club.Id, 2, 0)], standing.Select(x => (x.ClubId, x.Rank, x.Points)));

        var overview = await s.Kit.OverviewAsync(comp);
        Assert.Equal([("Zeta", 0, 0), ("Alpha", 0, 0)],
            overview.TopClubs.Select(c => (c.Club, c.Points, c.SuccessfulCount)));
        Assert.Empty(overview.ClubPointsRules);
        Assert.False(overview.ClubPointsUnofficial);

        var page = await s.Kit.PageAsync(new ResultFilter { CompetitionId = comp.Id });
        Assert.All(page, r => Assert.Equal(0, r.ClubPoints));
        Assert.All(page, r => Assert.Equal("10-11", r.AgeBand)); // группы — из протокола, как у «суммы очков»

        var club = await new ClubOverviewRepository(s.Kit.Db).GetOverviewAsync(gold.Id, gold.Id, null, null, 3, null);
        Assert.True(club!.Standings!.ByMedals);
        Assert.True(Assert.Single(club.Timeline).ByMedals);
        Assert.Equal(0, Assert.Single(club.TopSwimmers).Points);
    }

    [Fact]
    public async Task EqualMedals_ShareTheRank()
    {
        await using var s = await CreateAsync(nameof(EqualMedals_ShareTheRank));
        var comp = await s.MeetAsync();
        await s.MedalsAsync(comp, s.Kit.Club, 2, 1, 1);
        await s.MedalsAsync(comp, await s.Kit.AddClubAsync("Beta"), 2, 1, 1);
        await s.MedalsAsync(comp, await s.Kit.AddClubAsync("Gamma"), 0, 1, 0);

        await s.AssignAsync(comp);
        await new ClubStandingService(s.Kit.Db).RebuildForCompetitionAsync(comp.Id);

        Assert.Equal([1, 1, 3], s.Kit.Db.ClubCompetitionStandings.Select(x => x.Rank).OrderBy(r => r));
    }

    [Fact]
    public async Task Event_IsDecidedAsAWhole_AndPinIsDroppedWhenPointsAppear()
    {
        await using var s = await CreateAsync(nameof(Event_IsDecidedAsAWhole_AndPinIsDroppedWhenPointsAppear));
        var ev = new CompetitionEvent { Name = "Cup" };
        s.Kit.Db.Add(ev);
        await s.Kit.Db.SaveChangesAsync();
        var day1 = await s.MeetAsync(ev.Id);
        var day2 = await s.MeetAsync(ev.Id);
        await s.MedalsAsync(day1, s.Kit.Club, 1, 0, 0);

        await s.AssignAsync(day1, day2);
        Assert.Equal([s.Medals.Id, s.Medals.Id], new[] { day1.PointRuleClubsId, day2.PointRuleClubsId });

        await s.MedalsAsync(day2, s.Kit.Club, 1, 0, 0, points: 60m); // второй день занесли с очками
        await s.AssignAsync(day1, day2);
        Assert.Equal([null, null], new[] { day1.PointRuleClubsId, day2.PointRuleClubsId });
    }

    [Fact]
    public async Task HomeCountry_ManualRule_AndMeetWithoutAwards_AreLeftAlone()
    {
        await using var s = await CreateAsync(nameof(HomeCountry_ManualRule_AndMeetWithoutAwards_AreLeftAlone));
        var home = await s.Kit.AddCompetitionAsync(c => c.IsAward = true);
        var noCountry = await s.Kit.AddCompetitionAsync(c => { c.IsAward = true; c.Country = null; });
        var manual = await s.MeetAsync(setup: c => c.PointRuleClubsId = s.Swimmers.Id);
        var noAwards = await s.MeetAsync(setup: c => c.IsAward = false);

        foreach (var c in new[] { home, noCountry, manual, noAwards }) await s.AssignAsync(c);

        Assert.Null(home.PointRuleClubsId);
        Assert.Null(noCountry.PointRuleClubsId);
        Assert.Equal(s.Swimmers.Id, manual.PointRuleClubsId);
        Assert.Null(noAwards.PointRuleClubsId);
    }

    [Fact]
    public async Task ForeignCountry_WithoutRule_GetsMedals_WithScaleRule_Keeps()
    {
        await using var s = await CreateAsync(nameof(ForeignCountry_WithoutRule_GetsMedals_WithScaleRule_Keeps));
        var ruleless = new Country { CountryCode = "FRA", CountryName = "FRA" };
        var scaled = new Country { CountryCode = "ITA", CountryName = "ITA" };
        s.Kit.Db.PointRulesClubs.Add(new PointRuleClubs
        {
            Version = "ita", Scope = "all", EffectiveFrom = new DateOnly(2000, 1, 1), Country = scaled,
        });
        var fra = await s.MeetAsync(setup: c => c.Country = ruleless);
        var ita = await s.MeetAsync(setup: c => c.Country = scaled);

        await s.AssignAsync(fra);
        await s.AssignAsync(ita);

        Assert.Equal(s.Medals.Id, fra.PointRuleClubsId);
        Assert.Null(ita.PointRuleClubsId);
    }

    [Fact]
    public void MedalWeight_IsNeverPoints_AndRelayCountsOnce()
    {
        var medals = new PointRuleClubs
        {
            ScoringMethod = ClubScoringMethods.Medals, RelayMultiplier = 2,
            Entries = [new PointRuleClubsEntry { Place = 1, Points = 10000 }],
        };
        Assert.Equal(0, PointRulesClubsScoring.PointsFor(medals, 1, timeFail: false));
        Assert.Equal(0, PointRulesClubsScoring.RelayPointsFor(medals, 1, false, isRelay: true, 60m));
        Assert.Equal(10000, PointRulesClubsScoring.MedalScoreFor(medals, 1, timeFail: false));
        Assert.Equal(0, PointRulesClubsScoring.MedalScoreFor(medals, 1, timeFail: true));
    }
}
