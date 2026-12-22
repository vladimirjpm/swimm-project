using Swimm.Application.AgeBands;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Возрастная полоса строки (клубный зачёт по категориям, решения Влада 28–29.11.2026):
/// возраст в сезоне, эстафета — по старшему из ног, неизвестно — без полосы.
/// Лестница — как в таблице Categories после правки полос.
/// </summary>
public class AgeBandRuleTests
{
    [Theory]
    [InlineData("12-13", "12-13", "12–13", 12, 13)]
    [InlineData("mix-12-13", "12-13", "12–13", 12, 13)]
    [InlineData("mix-9", "9", "9", 9, 9)]
    [InlineData(" 9 ", "9", "9", 9, 9)]
    public void ProtocolBand_ReadsPrintedGroup(string category, string key, string label, int min, int max) =>
        Assert.Equal(new AgeBand(key, label, min, max), AgeBandRule.ProtocolBand(category));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("open")]
    [InlineData("mix")]
    [InlineData("13-12")]
    [InlineData("10-11-12")]
    [InlineData("25+")]
    public void ProtocolBand_NotAnAge_IsNull(string? category) =>
        Assert.Null(AgeBandRule.ProtocolBand(category));

    private static readonly IReadOnlyList<AgeBand> Ladder = AgeBandRule.Ladder(
    [
        new("results-masters", "Masters", 25, null),
        new("results-kids-team", "Kids", 8, 10),
        new("results-youth-team", "Young", 11, 14),
        new("results-junior-results", "Juniors", 15, 17),
        new("results-main", "Adults", 18, 24),
    ]);

    // Сезон 2026/27: возраст = 2027 − год рождения (старт ноября 2026 — как Миллениум).
    private static readonly DateTime Nov2026 = new(2026, 11, 27);

    [Theory]
    [InlineData(2017, "results-kids-team")]   // 10
    [InlineData(2016, "results-youth-team")]  // 11
    [InlineData(2013, "results-youth-team")]  // 14
    [InlineData(2012, "results-junior-results")] // 15
    [InlineData(2010, "results-junior-results")] // 17
    [InlineData(2009, "results-main")]        // 18
    [InlineData(2003, "results-main")]        // 24
    [InlineData(2002, "results-masters")]     // 25
    [InlineData(1950, "results-masters")]     // 77
    public void IndividualSwim_BySeasonAge(int birthYear, string expected) =>
        Assert.Equal(expected, AgeBandRule.BandOf(Nov2026, isRelay: false, birthYear, null, Ladder));

    [Fact]
    public void SeasonAge_NotAgeOnRaceDay()
    {
        // Сезон идёт сентябрь–август: октябрь 2026 и март 2027 — один сезон, один возраст.
        // 2016 г.р. в октябре 2026 по календарю 10, но в сезоне 2026/27 ему 11 — Young.
        Assert.Equal("results-youth-team", AgeBandRule.BandOf(new DateTime(2026, 10, 10), false, 2016, null, Ladder));
        Assert.Equal("results-youth-team", AgeBandRule.BandOf(new DateTime(2027, 3, 10), false, 2016, null, Ladder));
        // А в августе 2026 — ещё прошлый сезон 2025/26: 10 лет.
        Assert.Equal("results-kids-team", AgeBandRule.BandOf(new DateTime(2026, 8, 10), false, 2016, null, Ladder));
    }

    [Fact]
    public void UnknownBirthYear_NoBand() =>
        Assert.Null(AgeBandRule.BandOf(Nov2026, false, 0, null, Ladder));

    [Fact]
    public void YoungerThanLadder_GoesToLowestBand() =>
        // Семилетка при Kids от 8: нижняя полоса подписана «≤10», она её и собирает.
        Assert.Equal("results-kids-team", AgeBandRule.BandOf(Nov2026, false, 2020, null, Ladder));

    [Fact]
    public void Relay_ByOldestLeg()
    {
        // Ноги 14, 14, 15, 13 → старшему 15 → Juniors, хотя владелец строки (первая нога) — 14.
        var legs = new[] { 2013, 2013, 2012, 2014 };
        Assert.Equal("results-junior-results", AgeBandRule.BandOf(Nov2026, true, 2013, legs, Ladder));
    }

    [Fact]
    public void Relay_IncompleteOrUnknownLegs_NoBand()
    {
        Assert.Null(AgeBandRule.BandOf(Nov2026, true, 2013, null, Ladder));
        Assert.Null(AgeBandRule.BandOf(Nov2026, true, 2013, new[] { 2013, 2013, 2012 }, Ladder));
        Assert.Null(AgeBandRule.BandOf(Nov2026, true, 2013, new[] { 2013, 0, 2012, 2014 }, Ladder));
    }

    [Fact]
    public void EmptyLadder_NoBand() =>
        Assert.Null(AgeBandRule.BandOf(Nov2026, false, 2013, null, []));

    [Fact]
    public void OverlappingOpenBands_OlderWins()
    {
        // Adults открыта сверху (18+) и Masters 25+: тридцатилетний — Masters, двадцатилетний — Adults.
        var ladder = AgeBandRule.Ladder(
        [
            new("results-main", "Adults", 18, null),
            new("results-masters", "Masters", 25, null),
        ]);
        Assert.Equal("results-masters", AgeBandRule.BandOf(30, ladder));
        Assert.Equal("results-main", AgeBandRule.BandOf(20, ladder));
        Assert.Equal("results-main", AgeBandRule.BandOf(24, ladder));
    }

    [Fact]
    public void Labels_FollowTheLadder()
    {
        string L(string key) => AgeBandRule.Label(Ladder.Single(b => b.Key == key), Ladder);

        Assert.Equal("≤10", L("results-kids-team"));
        Assert.Equal("11–14", L("results-youth-team"));
        Assert.Equal("15–17", L("results-junior-results"));
        Assert.Equal("18–24", L("results-main"));
        Assert.Equal("Masters 25+", L("results-masters"));
    }

    [Fact]
    public void Labels_OpenAdultsBelowMasters_EndsBeforeMasters()
    {
        // Adults 18+ без верха: на лестнице с Masters 25+ она собирает ровно 18–24 — так и подписана.
        var ladder = AgeBandRule.Ladder(
        [
            new("results-junior-results", "Juniors", 15, 17),
            new("results-main", "Adults", 18, null),
            new("results-masters", "Masters", 25, null),
        ]);
        Assert.Equal("18–24", AgeBandRule.Label(ladder[1], ladder));
        Assert.Equal("Masters 25+", AgeBandRule.Label(ladder[2], ladder));
    }
}
