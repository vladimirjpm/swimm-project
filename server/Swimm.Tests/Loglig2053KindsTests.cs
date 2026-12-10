using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Вид запроса к loglig.com:2053 по пути (docs/plans/loglig-week-budget-plan.md §2, §12).</summary>
public class Loglig2053KindsTests
{
    [Theory]
    [InlineData("https://loglig.com:2053/LeagueTable/GenerateSwimmingAllStartList?competitionId=1&SelectedDate=2026-12-20", "sl")]
    [InlineData("https://loglig.com:2053/LeagueTable/StartList/123?isModal=True", "sl")]
    [InlineData("https://loglig.com:2053/LeagueTable/ShowLeagueDoc/55", "regulation")]
    [InlineData("https://loglig.com:2053/LeagueTable/LoadClubStandingSwimmingPoints/9?seasonId=3", "standings")]
    [InlineData("https://loglig.com:2053/LeagueTable/AthleticsDisciplines/9", "programme")]
    [InlineData("https://loglig.com:2053/LeagueTable/AthleticsDisciplines/9?dateFilter=%D7%94%D7%9B%D7%9C", "programme")]
    [InlineData("https://loglig.com:2053/LeagueTable/ExportSwimmingDisciplineResults?leagueId=9&IsSplitResults=True", "splits")]
    [InlineData("https://loglig.com:2053/LeagueTable/AthleticsDisciplineResults/77?showCategories=True", "results-page")]
    [InlineData("https://loglig.com:2053/LeagueTable/AthleticsDisciplineResultsByHeat/77", "results-page")]
    [InlineData("https://loglig.com:2053/Players/Details/4242?seasonId=3", "card")]
    [InlineData("https://www.loglig.com:2053/players/details/1", "card")]
    [InlineData("https://loglig.com:2053/LeagueTable/RegisteredCompetitionAthletes/5", "other")]
    [InlineData("https://loglig.com:2053/", "other")]
    public void Of_PathToKind(string url, string kind) =>
        Assert.Equal(kind, Loglig2053Kinds.Of(new Uri(url)));

    [Theory]
    [InlineData("https://loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId=1")]   // :443 — PDF протокола
    [InlineData("https://loglig.com:443/Players/Details/1")]
    [InlineData("https://isr.org.il:2053/LeagueTable/StartList/1")]                               // чужой хост
    [InlineData("https://loglig.com.evil.example:2053/LeagueTable/StartList/1")]
    [InlineData("https://isr.org.il/comp.asp?compID=1")]
    public void Of_NotPort2053_IsNull(string url) =>
        Assert.Null(Loglig2053Kinds.Of(new Uri(url)));

    [Fact]
    public void Of_NullOrRelative_IsNull()
    {
        Assert.Null(Loglig2053Kinds.Of(null));
        Assert.Null(Loglig2053Kinds.Of(new Uri("/Players/Details/1", UriKind.Relative)));
    }

    [Theory]
    [InlineData("sl", true)]
    [InlineData("regulation", true)]
    [InlineData("standings", true)]
    [InlineData("programme", true)]
    [InlineData("probe", true)]
    [InlineData("splits", false)]
    [InlineData("results-page", false)]
    [InlineData("card", false)]
    [InlineData("other", false)]
    public void IsRequired_ByTable(string kind, bool required) =>
        Assert.Equal(required, Loglig2053Kinds.IsRequired(kind));

    [Fact]
    public void All_HasEveryKindOnce() =>
        Assert.Equal(9, Loglig2053Kinds.All.Distinct().Count());
}
