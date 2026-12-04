using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Первая плитка шапки пловца, доработка 04.12.2026 (docs/swimmer-achievements-tile.md):
/// «SB за всё время» (<see cref="SwimmerPageBuilder.SeasonBestTitles"/>) и сезон рекорда
/// (<see cref="SwimmerHeldRecordMapping.SeasonOf"/>). Главное — паритет: число SB сезона в
/// новом методе равно числу строк <c>/season-ranks</c> с rank 1 и peerCount ≥ 2, иначе
/// плитка, попап и панель Season best покажут разные цифры.
/// </summary>
public class SwimmerSeasonBestTitlesTests
{
    private const int Swimmer = 42;
    private const int BirthYear = 2012;

    private static SeasonSwimRow Row(long id, string date, int styleId = 1, int ms = 60000) => new(
        id, Swimmer, 1, DateTime.Parse(date), styleId, "100", "male", "25m",
        null, ms, false, null, false)
    {
        IsAward = true,
        CompetitionName = "Meet 1",
    };

    private static PeerSeasonBest Peer(int swimmerId, int ms, int styleId = 1) =>
        new(swimmerId, SeasonAggregator.DisciplineKey(styleId, "100", "25m", "male"), ms);

    /// <summary>Сезон 2024: SB в двух дисциплинах + «первый среди одного» в третьей (не SB). Сезон 2025: один SB, одно второе место.</summary>
    private static readonly SeasonSwimRow[] Rows =
    [
        Row(1, "2024-12-01", styleId: 1, ms: 60000),
        Row(2, "2024-12-01", styleId: 2, ms: 70000),
        Row(3, "2024-12-01", styleId: 3, ms: 80000),
        Row(4, "2025-12-01", styleId: 1, ms: 59000),
        Row(5, "2025-12-01", styleId: 2, ms: 69000),
    ];

    private static readonly Dictionary<int, IReadOnlyList<PeerSeasonBest>> Cohorts = new()
    {
        [2024] =
        [
            Peer(Swimmer, 60000, 1), Peer(7, 61000, 1),
            Peer(Swimmer, 70000, 2), Peer(8, 71000, 2),
            Peer(Swimmer, 80000, 3),                       // один в круге — места нет
        ],
        [2025] =
        [
            Peer(Swimmer, 59000, 1), Peer(7, 60000, 1),
            Peer(Swimmer, 69000, 2), Peer(8, 68000, 2),    // второй
        ],
    };

    [Theory]
    [InlineData(2024)]
    [InlineData(2025)]
    public void SeasonCount_EqualsSeasonRanksRowsHoldingSeasonBest(int season)
    {
        var ranks = SwimmerPageBuilder.SeasonRanks(Rows, season, BirthYear, "male", Cohorts[season]);
        var expected = ranks.Rows.Count(r => r.Rank == 1 && r.PeerCount >= 2);

        var titles = SwimmerPageBuilder.SeasonBestTitles(Swimmer, Rows, BirthYear, "male", 2025, Cohorts);

        Assert.Equal(expected, titles.Seasons.Single(s => s.Season == season).Rows.Count);
    }

    [Fact]
    public void Total_SumsSeasons_NewestFirst_WithBestTimesOfTheSameDisciplines()
    {
        var titles = SwimmerPageBuilder.SeasonBestTitles(Swimmer, Rows, BirthYear, "male", 2025, Cohorts);

        Assert.Equal(3, titles.Total);
        Assert.Equal([2025, 2024], titles.Seasons.Select(s => s.Season));
        Assert.Equal("2024/25", titles.Seasons[1].Label);
        foreach (var s in titles.Seasons)
            Assert.Equal(s.Rows.Select(r => r.DisciplineKey).Order(), s.BestTimes.Select(b => b.DisciplineKey).Order());
    }

    [Fact]
    public void SeasonsNewerThanShowcase_AreNotCounted()
    {
        // До зимнего чемпионата витрина держит прошлый сезон: SB нового не выдаём.
        var titles = SwimmerPageBuilder.SeasonBestTitles(Swimmer, Rows, BirthYear, "male", 2024, Cohorts);

        Assert.Equal(2, titles.Total);
        Assert.Equal(2024, Assert.Single(titles.Seasons).Season);
    }

    [Fact]
    public void NoCohorts_NoTitles()
    {
        var titles = SwimmerPageBuilder.SeasonBestTitles(Swimmer, Rows, 0, "male", 2025, new Dictionary<int, IReadOnlyList<PeerSeasonBest>>());

        Assert.Equal(0, titles.Total);
        Assert.Empty(titles.Seasons);
    }

    [Fact]
    public void RecordSeason_PrefersMeetDate()
    {
        // Соревнование 10/01/2026 → сезон 2025, даже если дата справочника записана иначе.
        var meet = new RecordMeet(1, null, "Winter", true, 5, new DateTime(2026, 1, 10));
        Assert.Equal(2025, SwimmerHeldRecordMapping.SeasonOf(meet, "7/27/2024"));
    }

    [Fact]
    public void RecordSeason_MeetOnFirstOfSeptember_IsTheNewSeason()
    {
        var meet = new RecordMeet(1, null, "Open", false, 5, new DateTime(2025, 9, 1));
        Assert.Equal(2025, SwimmerHeldRecordMapping.SeasonOf(meet, null));
    }

    [Fact]
    public void RecordSeason_RelayLeadOff_TakesTheRelayMeetDate()
    {
        // Рекорд проплыт первым этапом эстафеты: соревнование — у эстафеты, сезон — по его дате
        // (31/08 — ещё прошлый сезон), а не по дате справочника.
        var relayMeet = new RecordMeet(2, null, "Summer", true, 9, new DateTime(2025, 8, 31));
        var leg = new RelayLeadOffLeg("00:30.25", new DateTime(2025, 8, 31), "4X50", "individual_medley", "25m", relayMeet);

        var meet = RecordMeetMatcher.Find("30.25", "01/09/2025", "50m", "backstroke", "25m", [], [leg]);

        Assert.Equal(relayMeet, meet);
        Assert.Equal(2024, SwimmerHeldRecordMapping.SeasonOf(meet, "01/09/2025"));
    }

    [Theory]
    [InlineData("01/09/2024", 2024)]   // ровно 1 сентября → новый сезон
    [InlineData("04/09/2024", 2024)]   // 4 сентября → новый сезон
    [InlineData("31/08/2024", 2023)]
    [InlineData("7/27/2024", null)]    // M/d/yyyy — не угадываем
    [InlineData("2024", null)]
    [InlineData(null, null)]
    public void RecordSeason_WithoutMeet_OnlyStrictDayMonthYear(string? date, int? expected)
        => Assert.Equal(expected, SwimmerHeldRecordMapping.SeasonOf(null, date));
}
