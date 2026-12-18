using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Xunit;

namespace Swimm.Tests;

/// <summary>Колонка «Ссылки» страницы «что качать» (решение Влада 17.12.2026) — <see cref="InboxLinkRules"/>.</summary>
public class InboxLinkRulesTests
{
    private static readonly DateOnly Start = new(2026, 12, 22);

    private static InboxStatusFacts Comp(int? loglig = 16174, int days = 5, string? regulationUrl = null, int? site = null) => new()
    {
        OrgCompId = 16923, Name = "אליפות ישראל", Start = Start, End = Start.AddDays(days - 1),
        LogligId = loglig, RegulationUrl = regulationUrl, SiteCompetitionId = site,
    };

    [Fact]
    public void Multiday_gets_one_SL_for_all_days()
    {
        var sl = InboxLinkRules.Build(Comp()).Where(l => l.Kind == InboxLinkRules.StartList).ToList();
        Assert.Equal(["SL — стартовый лист"], sl.Select(l => l.Text));
        Assert.Equal("https://loglig.com:2053/LeagueTable/GenerateSwimmingAllStartList?competitionId=16174&SelectedDate=%D7%94%D7%9B%D7%9C",
            sl[0].Url);
    }

    [Fact]
    public void Regulation_direct_when_known_else_competition_page()
    {
        var known = InboxLinkRules.Build(Comp(regulationUrl: "https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3311"));
        Assert.Equal(("regulation", "https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3311"),
            known.Where(l => l.Kind.StartsWith("regulation")).Select(l => (l.Kind, l.Url)).Single());

        var unknown = InboxLinkRules.Build(Comp());
        Assert.Equal((InboxLinkRules.RegulationPage, LogligUrls.Competition(16174)),
            unknown.Where(l => l.Kind.StartsWith("regulation")).Select(l => (l.Kind, l.Url)).Single());
    }

    [Fact]
    public void Results_pdf_is_on_the_normal_port_and_site_only_when_pulled()
    {
        var links = InboxLinkRules.Build(Comp(site: 1950));
        Assert.Equal("https://loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId=16174&culture=he-IL&isSplitResults=false&isByHeat=false",
            links.Single(l => l.Kind == InboxLinkRules.ResultsPdf).Url);
        Assert.Equal("/competitions/1950", links.Single(l => l.Kind == InboxLinkRules.Site).Url);
        Assert.DoesNotContain(InboxLinkRules.Build(Comp()), l => l.Kind == InboxLinkRules.Site);
    }

    [Fact]
    public void Without_loglig_id_only_our_page()
    {
        Assert.Empty(InboxLinkRules.Build(Comp(loglig: null)));
        Assert.Equal([InboxLinkRules.Site], InboxLinkRules.Build(Comp(loglig: null, site: 7)).Select(l => l.Kind));
    }
}
