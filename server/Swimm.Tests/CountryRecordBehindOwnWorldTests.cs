using Swimm.Application.Mapping;
using Xunit;
using Row = Swimm.Application.Mapping.CountryRecordBehindOwnWorld.Row;

namespace Swimm.Tests;

/// <summary>
/// «Национальный рекорд медленнее мирового своего пловца» (решение Влада 07.12.2026).
/// Живой случай — США 50 в/с ж 25 м: NR 22.75 при WR 22.57 Kate Douglass.
/// </summary>
public class CountryRecordBehindOwnWorldTests
{
    private static Row Nr(string country, string time, string distance = "50m", string pool = "25m", int id = 1) =>
        new(id, country, "", "female", pool, "freestyle", distance, time, "Gretchen Walsh", null, "16/10/2026");

    private static Row Wr(string holderCountry, string time, string distance = "50m", string pool = "25m") =>
        new(900, "", "", "female", pool, "freestyle", distance, time, "Kate Douglass", holderCountry, "06/12/2026");

    [Fact]
    public void OwnCountryWorldFaster_Found()
    {
        var row = Assert.Single(CountryRecordBehindOwnWorld.Find([Nr("USA", "22.75")], [Wr("USA", "22.57")]));
        Assert.Equal(1, row.RecordId);
        Assert.Equal("USA", row.Country);
        Assert.Equal("22.75", row.NationalTime);
        Assert.Equal("22.57", row.WorldTime);
        Assert.Equal("0.18", row.Gap);
        Assert.Equal("Kate Douglass", row.WorldHolder);
    }

    [Fact]
    public void WorldHeldByOtherCountry_NotFound() =>
        Assert.Empty(CountryRecordBehindOwnWorld.Find([Nr("AUS", "22.80")], [Wr("USA", "22.57")]));

    [Fact]
    public void NationalEqualsWorld_NotFound() =>
        Assert.Empty(CountryRecordBehindOwnWorld.Find([Nr("USA", "22.57")], [Wr("USA", "22.57")]));

    [Fact]
    public void OtherDiscipline_NotPaired() =>
        Assert.Empty(CountryRecordBehindOwnWorld.Find([Nr("USA", "22.75", pool: "50m")], [Wr("USA", "22.57")]));

    /// <summary>Время сравнивается в мс: строкой «07:54.00» оказалось бы меньше «7:51.70».</summary>
    [Fact]
    public void ComparesMilliseconds_NotStrings()
    {
        var row = Assert.Single(CountryRecordBehindOwnWorld.Find(
            [Nr("AUS", "07:54.00", distance: "800m")], [Wr("AUS", "7:51.70", distance: "800m")]));
        Assert.Equal("2.30", row.Gap);
    }

    [Fact]
    public void UnparsedTime_Skipped() =>
        Assert.Empty(CountryRecordBehindOwnWorld.Find([Nr("USA", "DQ")], [Wr("USA", "22.57")]));
}
