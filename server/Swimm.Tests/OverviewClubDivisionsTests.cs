using Swimm.Application.Dtos;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Два клубных зачёта на витрине (чемпионат «לנוער ובוגרים», И-72): <c>club_divisions</c> overview —
/// таблицы юниоров и взрослых, как их печатает федерация; <c>club_points_youth/adult</c> строки
/// <c>/api/results</c> — разбивка её очков для разбора клуба. Сам расчёт очков — YouthAdultClubPointsTests.
/// Правила — docs/competition-overview-cards.md, «Два зачёта: юниоры и взрослые».
/// </summary>
public class OverviewClubDivisionsTests
{
    private static PointRuleClubs Rule(string? scheme) => new()
    {
        Version = "test", Scope = "all", EffectiveFrom = new DateOnly(2000, 1, 1), ManualOnly = true,
        MaxScoringPlace = 3, RelayMultiplier = 2, DivisionScheme = scheme,
        Entries =
        [
            new PointRuleClubsEntry { Place = 1, Points = 25 },
            new PointRuleClubsEntry { Place = 2, Points = 22 },
            new PointRuleClubsEntry { Place = 3, Points = 20 },
        ]
    };

    private static ResultRecord Swim(OverviewTestKit kit, Competition comp, Swimmer s, Club club,
        string round, string heatType, int? position, int timeMs)
    {
        var row = kit.Row(comp, s, position: position, club: club, timeMs: timeMs);
        row.Round = round;
        row.HeatType = heatType;
        return row;
    }

    /// <summary>
    /// Утро — юниорам по месту секции, вечер — взрослым по общему месту; юниор в вечернем финале
    /// приносит клубу очки в оба зачёта. Сумма двух таблиц — общий зачёт <c>top_clubs</c>.
    /// </summary>
    [Fact]
    public async Task YouthAdultRule_GivesTwoTables_ThatSumToTopClubs()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(YouthAdultRule_GivesTwoTables_ThatSumToTopClubs));
        var rule = Rule(ClubPointDivisions.YouthAdult);
        kit.Db.PointRulesClubs.Add(rule);
        await kit.Db.SaveChangesAsync();
        var comp = await kit.AddCompetitionAsync(c => c.PointRuleClubsId = rule.Id);
        var alpha = kit.Club;
        var beta = await kit.AddClubAsync("Beta");
        var junior = await kit.AddSwimmerAsync("Junior");
        var junior2 = await kit.AddSwimmerAsync("Junior2");
        var adult = await kit.AddSwimmerAsync("Adult");

        await kit.AddRowsAsync(
            Swim(kit, comp, junior, alpha, ResultRounds.TimedFinal, "final", 1, 52_000),  // юниоры 25
            Swim(kit, comp, junior2, beta, ResultRounds.TimedFinal, "final", 2, 53_000),  // юниоры 22
            Swim(kit, comp, adult, beta, ResultRounds.FinalOpen, "prelim", 1, 49_000),    // никому
            Swim(kit, comp, adult, beta, ResultRounds.FinalOpen, "final", 1, 48_000),     // взрослые 25
            Swim(kit, comp, junior, alpha, ResultRounds.Final, "final", 1, 51_000));      // взрослые 22

        var overview = await kit.OverviewAsync(comp);

        var divisions = Assert.IsType<OverviewClubDivisionsDto>(overview.ClubDivisions);
        Assert.Equal(ClubPointDivisions.YouthAdult, divisions.Scheme);
        Assert.Equal([("Alpha", 25, 25, 0), ("Beta", 22, 22, 0)],
            divisions.Youth.Select(l => (l.Club, l.Points, l.Men, l.Women)).ToList());
        Assert.Equal([("Beta", 25), ("Alpha", 22)], divisions.Adult.Select(l => (l.Club, l.Points)).ToList());
        Assert.Equal(beta.Id, divisions.Adult[0].ClubId);

        foreach (var club in overview.TopClubs)
            Assert.Equal(club.Points,
                divisions.Youth.Where(l => l.Club == club.Club).Sum(l => l.Points)
                + divisions.Adult.Where(l => l.Club == club.Club).Sum(l => l.Points));

        // Строки протокола: разбивка очков по зачётам, сумма — club_points строки.
        var page = await kit.PageAsync(new ResultFilter { CompetitionId = comp.Id });
        Assert.All(page, r => Assert.Equal(r.ClubPoints, r.ClubPointsYouth + r.ClubPointsAdult));
        var evening = page.Single(r => r.SwimmerId == junior.Id && r.Round == ResultRounds.Final);
        Assert.Equal((0, 22), (evening.ClubPointsYouth, evening.ClubPointsAdult));
    }

    /// <summary>Правило без деления — зачёт один: таблиц нет, разбивки у строк нет.</summary>
    [Fact]
    public async Task PlainRule_NoDivisions()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(PlainRule_NoDivisions));
        var rule = Rule(scheme: null);
        kit.Db.PointRulesClubs.Add(rule);
        await kit.Db.SaveChangesAsync();
        var comp = await kit.AddCompetitionAsync(c => c.PointRuleClubsId = rule.Id);
        var s = await kit.AddSwimmerAsync("S");
        await kit.AddRowsAsync(kit.Row(comp, s, position: 1));

        var overview = await kit.OverviewAsync(comp);
        Assert.Null(overview.ClubDivisions);
        Assert.Equal(25, Assert.Single(overview.TopClubs).Points);

        var row = Assert.Single(await kit.PageAsync(new ResultFilter { CompetitionId = comp.Id }));
        Assert.Null(row.ClubPointsYouth);
        Assert.Null(row.ClubPointsAdult);
    }

    /// <summary>
    /// Событие, где деление только у одного дня: сумма с днём без деления уже не таблица федерации —
    /// таблиц у события нет (у самого дня — есть).
    /// </summary>
    [Fact]
    public async Task MixedEvent_NoDivisionsForTheEvent()
    {
        await using var kit = await OverviewTestKit.CreateAsync(nameof(MixedEvent_NoDivisionsForTheEvent));
        var divided = Rule(ClubPointDivisions.YouthAdult);
        var plain = Rule(scheme: null);
        kit.Db.PointRulesClubs.AddRange(divided, plain);
        await kit.Db.SaveChangesAsync();
        var day1 = await kit.AddCompetitionAsync(c => { c.EventId = 9; c.DayNumber = 1; c.PointRuleClubsId = divided.Id; });
        var day2 = await kit.AddCompetitionAsync(c => { c.EventId = 9; c.DayNumber = 2; c.PointRuleClubsId = plain.Id; });
        var s = await kit.AddSwimmerAsync("S");
        await kit.AddRowsAsync(
            Swim(kit, day1, s, kit.Club, ResultRounds.TimedFinal, "final", 1, 50_000),
            kit.Row(day2, s, position: 1));

        Assert.Null((await kit.OverviewAsync(new ResultFilter { EventId = 9 })).ClubDivisions);
        Assert.NotNull((await kit.OverviewAsync(day1)).ClubDivisions);
    }
}
