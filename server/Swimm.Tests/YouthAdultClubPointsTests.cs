using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Схема «юниоры + взрослые» клубного зачёта (чемпионат «לנוער ובוגרים», регламент зимы 12.2024,
/// loglig doc 2120 §22): юниорам очки за утро по возрастам, взрослым — за вечер по общему месту.
/// Сверка с таблицами федерации — docs/data-integrity.md, И-72.
/// </summary>
public class YouthAdultClubPointsTests
{
    private static PointRuleClubs Rule() => new()
    {
        Version = "25pt.20pl.youth-adult",
        Scope = "all",
        ManualOnly = true,
        MaxScoringPlace = 3,
        RelayMultiplier = 2,
        DivisionScheme = ClubPointDivisions.YouthAdult,
        Entries =
        [
            new PointRuleClubsEntry { Place = 1, Points = 25 },
            new PointRuleClubsEntry { Place = 2, Points = 22 },
            new PointRuleClubsEntry { Place = 3, Points = 20 },
        ]
    };

    private static ClubPointsContextRow Swim(
        long id, string round, string heatType, int? position, int? timeMs,
        string discipline = "1|100|male", bool timeFail = false) =>
        new(id, discipline, "100", null, position, timeMs, timeFail, null, IsRelay: false,
            Round: round, HeatType: heatType);

    private static ClubPointsContextRow Relay(long id, string ageGroup, int? position) =>
        new(id, "1|4X100|male", "4X100", null, position, 200_000, false, null, IsRelay: true, AgeGroup: ageGroup);

    [Fact]
    public void Rule_NeedsContext_AndSetReturnsSumOfDivisions()
    {
        var rule = Rule();
        Assert.True(PointRulesClubsScoring.NeedsContext(rule));

        // Прямой финал без вечера: юниор первый и в возрасте, и в общем — 25 + 25.
        var set = PointRulesClubsScoring.PointsForSet(rule,
            [Swim(1, ResultRounds.TimedFinal, "final", 1, 50_000)]);
        Assert.Equal(50, set[1]);
    }

    [Fact]
    public void Morning_PaysYouthByAgePlace_EveningPaysAdultByOverallPlace()
    {
        var points = YouthAdultClubPoints.PointsForSet(Rule(),
        [
            // Утро: юниоры по возрастам, взрослый — предварительный.
            Swim(1, ResultRounds.TimedFinal, "final", 1, 52_000),
            Swim(2, ResultRounds.TimedFinal, "final", 2, 53_000),
            Swim(3, ResultRounds.FinalOpen, "prelim", null, 49_000),
            // Вечер: взрослый в «כללי» и юниор в своей секции финала.
            Swim(4, ResultRounds.FinalOpen, "final", null, 48_000),
            Swim(5, ResultRounds.Final, "final", 1, 51_000),
        ]);

        Assert.Equal(new DivisionPoints(25, 0), points[1]);
        Assert.Equal(new DivisionPoints(22, 0), points[2]);
        Assert.Equal(DivisionPoints.None, points[3]);       // предварительный — никому
        Assert.Equal(new DivisionPoints(0, 25), points[4]); // общий победитель вечера
        Assert.Equal(new DivisionPoints(0, 22), points[5]); // юниор в вечернем финале — во взрослый зачёт
    }

    [Fact]
    public void DirectFinalWithoutEvening_RanksAllAgesForAdults()
    {
        // 1500: один прямой финал. Юниор быстрее взрослого — он первый и в общем зачёте.
        var points = YouthAdultClubPoints.PointsForSet(Rule(),
        [
            Swim(1, ResultRounds.TimedFinal, "final", 1, 900_000),
            Swim(2, ResultRounds.FinalOpen, "final", null, 910_000),
            Swim(3, ResultRounds.TimedFinal, "final", 2, 920_000),
        ]);

        Assert.Equal(new DivisionPoints(25, 25), points[1]);
        Assert.Equal(new DivisionPoints(0, 22), points[2]);
        Assert.Equal(new DivisionPoints(22, 20), points[3]);
    }

    [Fact]
    public void EveningTieSharesPlace_AndFailedSwimGetsNothing()
    {
        var points = YouthAdultClubPoints.PointsForSet(Rule(),
        [
            Swim(1, ResultRounds.FinalOpen, "final", null, 48_000),
            Swim(2, ResultRounds.Final, "final", 1, 48_000),
            Swim(3, ResultRounds.FinalOpen, "final", null, 49_000),
            Swim(4, ResultRounds.FinalOpen, "final", null, null, timeFail: true),
        ]);

        Assert.Equal(25, points[1].Adult);
        Assert.Equal(25, points[2].Adult);
        Assert.Equal(20, points[3].Adult); // после двух первых — третье место
        Assert.Equal(DivisionPoints.None, points[4]);
    }

    [Fact]
    public void Relay_GoesToDivisionOfItsAgeBand_WithMultiplier()
    {
        var points = YouthAdultClubPoints.PointsForSet(Rule(),
            [Relay(1, "15-16", 1), Relay(2, "13-99", 2), Relay(3, "", 3)]);

        Assert.Equal(new DivisionPoints(50, 0), points[1]);
        Assert.Equal(new DivisionPoints(0, 44), points[2]);
        Assert.Equal(new DivisionPoints(0, 40), points[3]);
    }

    /// <summary>Строка заплыва общей полосы «13-99» — регламент зимы 12.2026 (И-88).</summary>
    private static ClubPointsContextRow Open(
        long id, int age, int timeMs, string heatType = "final", string? round = ResultRounds.TimedFinal,
        string category = "13-99") =>
        new(id, "1|400|female", "400", category, null, timeMs, false, null, IsRelay: false,
            Age: age, Round: round, HeatType: heatType);

    [Fact]
    public void Relay_OfAdultEvent_StaysAdult_EvenIfTheTeamIsYoung()
    {
        // Полоса события «14-99», а AgeGroup строки — возраст команды («15-16»).
        var adult = new ClubPointsContextRow(1, "1|4X50|male", "4X50", "14-99", 1, 100_000, false, null,
            IsRelay: true, AgeGroup: "15-16");
        var youth = new ClubPointsContextRow(2, "1|4X50|male", "4X50", "15-16", 1, 101_000, false, null,
            IsRelay: true, AgeGroup: "15-16");

        var points = YouthAdultClubPoints.PointsForSet(Rule(), [adult, youth]);

        Assert.Equal(new DivisionPoints(0, 50), points[1]);
        Assert.Equal(new DivisionPoints(50, 0), points[2]);
    }

    [Fact]
    public void OpenPrelim_PaysJuniorsByAgeGroup_EveningStaysAdult()
    {
        // 400: утро без деления по возрастам, вечером финал.
        var points = YouthAdultClubPoints.PointsForSet(Rule(),
        [
            Open(1, 16, 250_000, "prelim", ResultRounds.Prelim),
            Open(2, 14, 260_000, "prelim", ResultRounds.Prelim),
            Open(3, 16, 270_000, "prelim", ResultRounds.Prelim),
            Open(4, 21, 240_000, "prelim", ResultRounds.Prelim), // взрослая — утром никому
            Open(5, 13, 265_000, "prelim", ResultRounds.Prelim), // «+ год» полосы «13-99» — взрослая
            Open(6, 16, 248_000, "final", ResultRounds.Final),
            Open(7, 21, 239_000, "final", ResultRounds.Final),
        ]);

        Assert.Equal(new DivisionPoints(25, 0), points[1]); // первая среди 16-летних
        Assert.Equal(new DivisionPoints(25, 0), points[2]); // первая среди 14-летних
        Assert.Equal(new DivisionPoints(22, 0), points[3]);
        Assert.Equal(DivisionPoints.None, points[4]);
        Assert.Equal(DivisionPoints.None, points[5]);
        Assert.Equal(new DivisionPoints(0, 22), points[6]); // вечер — общее место
        Assert.Equal(new DivisionPoints(0, 25), points[7]);
    }

    [Fact]
    public void OpenDirectFinal_PaysJuniorsByAgeGroup_AndEveryoneOverall()
    {
        // 800: один прямой финал общей полосы; печатное место — общее, юниорам оно не годится.
        var points = YouthAdultClubPoints.PointsForSet(Rule(),
        [
            Open(1, 23, 500_000),
            Open(2, 18, 510_000),
            Open(3, 17, 520_000), // 17 и 18 лет — одна группа
            Open(4, 15, 530_000),
        ]);

        Assert.Equal(new DivisionPoints(0, 25), points[1]);
        Assert.Equal(new DivisionPoints(25, 22), points[2]);
        Assert.Equal(new DivisionPoints(22, 20), points[3]);
        Assert.Equal(new DivisionPoints(25, 0), points[4]); // 4-е общее — за шкалой правила теста
    }

    [Fact]
    public void ShabbatHeat_HasNoPlacesOfItsOwn()
    {
        var points = YouthAdultClubPoints.PointsForSet(Rule(),
        [
            new ClubPointsContextRow(1, "1|400|female", "400", "mix-shabbat", 1, 318_440, false, null,
                IsRelay: false, Age: 14, Round: ResultRounds.TimedFinal, HeatType: "final"),
        ]);

        Assert.Equal(DivisionPoints.None, points[1]);
    }

    [Theory]
    [InlineData("14-15", true)]
    [InlineData("17-18", true)]
    [InlineData("16", true)]
    [InlineData("13-99", false)]
    [InlineData("19-24", false)]
    [InlineData(null, false)]
    public void IsYouthBand_ByUpperAge(string? ageGroup, bool expected) =>
        Assert.Equal(expected, YouthAdultClubPoints.IsYouthBand(ageGroup));
}
