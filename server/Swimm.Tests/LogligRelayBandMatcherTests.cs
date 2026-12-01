using System.Linq;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Сопоставление эстафетных строк пособытийного источника с нашими (docs/data-integrity.md §10).
/// Проверяем ровно то, ради чего матчер существует: полоса и место приезжают с сайта,
/// пары находятся по «клуб + время» несмотря на разное написание времени, а любая
/// неоднозначность делает план неприменимым ЦЕЛИКОМ.
/// </summary>
public class LogligRelayBandMatcherTests
{
    private static RelayRowFromSource Src(
        string club, int? timeMs, int? position, string gender = "female", string band = "14-15",
        int points = 0, string style = "individual_medley")
        => new(style, "4X50", club, timeMs, position, gender, band, points);

    private static RelayRowInDb Ours(
        long id, string club, int? timeMs, int? position, string style = "individual_medley")
        => new(id, style, "4X50", club, timeMs, position, "none", "15", "15-16", null);

    [Fact]
    public void BandAndPlace_ComeFromSource_SweepingPlacesAreReplaced()
    {
        var plan = LogligRelayBandMatcher.Build(
            [Src("מכבי חיפה", 121_310, 1, points: 50), Src("הפועל בת ים", 123_120, 2, points: 44)],
            [Ours(1, "מכבי חיפה", 121_310, 7), Ours(2, "הפועל בת ים", 123_120, 9)]);

        Assert.True(plan.CanApply);
        Assert.Equal(2, plan.Changes.Count);

        var first = plan.Changes.Single(c => c.ResultId == 1);
        Assert.Equal("none", first.GenderBefore);
        Assert.Equal("female", first.GenderAfter);
        Assert.Equal("15", first.BandBefore);
        Assert.Equal("14-15", first.BandAfter);
        Assert.Equal(7, first.PositionBefore);
        Assert.Equal(1, first.PositionAfter);
        Assert.Equal(50, first.OfficialAfter);
        Assert.True(first.HasChanges);
    }

    /// <summary>
    /// Время источника «01:57.00» против нашего «01:57.0» — на посимвольном сравнении пара
    /// терялась. Ключ считается по миллисекундам, поэтому одна и та же команда сходится.
    /// </summary>
    [Fact]
    public void TimeIsComparedInMilliseconds_NotAsText()
    {
        var ms = SwimTime.ParseToMs("01:57.00");
        Assert.Equal(SwimTime.ParseToMs("01:57.0"), ms);

        var plan = LogligRelayBandMatcher.Build(
            [Src("הפועל ירושלים", ms, 12, points: 18)],
            [Ours(1, "הפועל ירושלים", ms, 31)]);

        Assert.True(plan.CanApply);
        Assert.Equal(12, Assert.Single(plan.Changes).PositionAfter);
    }

    /// <summary>
    /// Команда без времени (DQ/NS) места не занимает: источник печатает ей номер по порядку,
    /// но очков за него не платит, и наш движок правил не должен видеть там места вовсе.
    /// </summary>
    [Fact]
    public void TeamWithoutTime_LosesItsPlace()
    {
        var plan = LogligRelayBandMatcher.Build(
            [Src("מכבי שוהם", null, 22)],
            [Ours(1, "מכבי שוהם", null, 48)]);

        Assert.True(plan.CanApply);
        var change = Assert.Single(plan.Changes);
        Assert.Null(change.PositionAfter);
        Assert.Equal(0, change.OfficialAfter);
    }

    [Fact]
    public void Rows_OfDifferentStyles_DoNotMatchEachOther()
    {
        var plan = LogligRelayBandMatcher.Build(
            [Src("מכבי חיפה", 100_000, 1), Src("מכבי חיפה", 100_000, 1, style: "freestyle")],
            [Ours(1, "מכבי חיפה", 100_000, 5), Ours(2, "מכבי חיפה", 100_000, 6, style: "freestyle")]);

        Assert.True(plan.CanApply);
        Assert.Equal(2, plan.Changes.Count);
    }

    /// <summary>Апострофы в названии клуба у сайта и в базе — разные символы; это не расхождение.</summary>
    [Fact]
    public void ClubApostrophes_AreNormalized()
    {
        var plan = LogligRelayBandMatcher.Build(
            [Src("מ'ועדון חיפה", 100_000, 1)],
            [Ours(1, "מ׳ועדון  חיפה", 100_000, 4)]);

        Assert.True(plan.CanApply);
        Assert.Single(plan.Changes);
    }

    [Fact]
    public void AmbiguousOrUnpairedRows_MakeThePlanInapplicable()
    {
        // Два клуба-тёзки с одинаковым временем — какая строка чья, неизвестно.
        var ambiguous = LogligRelayBandMatcher.Build(
            [Src("מכבי חיפה", 100_000, 1), Src("מכבי חיפה", 100_000, 2)],
            [Ours(1, "מכבי חיפה", 100_000, 5), Ours(2, "מכבי חיפה", 100_000, 6)]);
        Assert.False(ambiguous.CanApply);

        // У источника есть команда, которой нет у нас (и наоборот) — тоже стоп.
        var unpaired = LogligRelayBandMatcher.Build(
            [Src("מכבי חיפה", 100_000, 1)],
            [Ours(1, "הפועל בת ים", 100_000, 1)]);
        Assert.False(unpaired.CanApply);
        Assert.Equal(2, unpaired.Problems.Count);
    }

    /// <summary>Повторный прогон по уже починенным строкам не должен ничего писать.</summary>
    [Fact]
    public void SecondRun_FindsNothingToChange()
    {
        var plan = LogligRelayBandMatcher.Build(
            [Src("מכבי חיפה", 121_310, 1, points: 50)],
            [new RelayRowInDb(1, "individual_medley", "4X50", "מכבי חיפה", 121_310, 1,
                "female", "14-15", "14-15", 50)]);

        Assert.True(plan.CanApply);
        Assert.False(Assert.Single(plan.Changes).HasChanges);
    }

    /// <summary>
    /// Идущее соревнование (16891, 05.11.2026): у loglig уже есть страницы эстафет, которые ещё
    /// не плыли, — команды без времени, по две у клуба. Такое событие пропускается целиком;
    /// событие, где время есть хоть у одной команды, — нет (его DQ/NS матчатся как обычно).
    /// </summary>
    [Fact]
    public void EventWithoutAnyTime_IsNotSwumYet_EventWithOneTime_IsSwum()
    {
        Assert.True(LogligRelayBandMatcher.IsNotSwumYet([null, null, null]));
        Assert.True(LogligRelayBandMatcher.IsNotSwumYet([]));
        Assert.False(LogligRelayBandMatcher.IsNotSwumYet([null, 170_210, null]));
    }

    /// <summary>Латинское имя клуба: «Eilat Swimming» на странице, «Swimming Eilat» в PDF (16891).</summary>
    [Fact]
    public void ClubWordOrder_DoesNotMatter()
    {
        var plan = LogligRelayBandMatcher.Build(
            [Src("Eilat Swimming", 204_590, 1, gender: "female", band: "9-10", style: "freestyle")],
            [Ours(1, "Swimming Eilat", 204_590, 7, style: "freestyle")]);

        Assert.True(plan.CanApply);
        Assert.Equal(1, Assert.Single(plan.Changes).PositionAfter);
    }

    /// <summary>
    /// 16862, 28.11.2026: у מכבי קרית ביאליק в 4X50 комплекс три команды без времени — две у девочек
    /// 12-15 (заплыв 3, дорожки 4 и 6) и одна у мальчиков 12-15 (2/3). «Клуб + no-time» совпадал у
    /// всех трёх и срывал план; заплыв и дорожка разводят их по своим полосам.
    /// </summary>
    [Fact]
    public void NoTimeTeams_OfOneClub_AreToldApartByHeatAndLane()
    {
        const string club = "מכבי קרית ביאליק";
        var plan = LogligRelayBandMatcher.Build(
            [
                new("individual_medley", "4X50", club, null, 20, "female", "12-15", 0, Heat: 3, Lane: 4),
                new("individual_medley", "4X50", club, null, 21, "female", "12-15", 0, Heat: 3, Lane: 6),
                new("individual_medley", "4X50", club, null, 16, "male", "12-15", 0, Heat: 2, Lane: 3),
            ],
            [
                new(1, "individual_medley", "4X50", club, null, null, "none", "15", "15-16", null, Heat: 3, Lane: 6),
                new(2, "individual_medley", "4X50", club, null, null, "male", "12-15", "13-14", null, Heat: 2, Lane: 3),
                new(3, "individual_medley", "4X50", club, null, null, "none", "14", "13-14", null, Heat: 3, Lane: 4),
            ]);

        Assert.True(plan.CanApply);
        Assert.Equal("female", plan.Changes.Single(c => c.ResultId == 1).GenderAfter);
        Assert.Equal("female", plan.Changes.Single(c => c.ResultId == 3).GenderAfter);
        Assert.Equal("male", plan.Changes.Single(c => c.ResultId == 2).GenderAfter);
        Assert.All(plan.Changes, c => Assert.Null(c.PositionAfter));
    }

    [Fact]
    public void TimedTeams_KeyIgnoresHeatAndLane()
    {
        // Команда со временем сходится, даже если заплыв/дорожка у сторон разные: ключ у неё прежний.
        var plan = LogligRelayBandMatcher.Build(
            [new("freestyle", "4X50", "מכבי חיפה", 111_690, 1, "male", "12-15", 0, Heat: 3, Lane: 7)],
            [new(1, "freestyle", "4X50", "מכבי חיפה", 111_690, 5, "male", "12-15", "13-14", null, Heat: 1, Lane: 2)]);

        Assert.True(plan.CanApply);
        Assert.Equal(1, Assert.Single(plan.Changes).PositionAfter);
    }
    /// <summary>
    /// Место по всей эстафете (событие 60, 01.12.2026): секции страницы loglig нумеруют с 1
    /// каждая, а регламент считает эстафету одним событием. Ранжируем всех по времени вместе:
    /// равное время — равное место со следующим пропуском, без времени — без места.
    /// </summary>
    [Fact]
    public void RankWholeEvent_RanksAcrossSections_TiesShareAndSkip_NoTimeHasNoPlace()
    {
        // порядок входа как на странице: «כללי» 1-2, «בנות 14» 1-2, DQ
        int?[] times = [114780, 115600, 124800, 115600, null];

        var places = LogligRelayBandMatcher.RankWholeEvent(times);

        Assert.Equal(new int?[] { 1, 2, 4, 2, null }, places.ToArray());
    }
}
