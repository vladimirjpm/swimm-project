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
    public void Multiday_gets_one_SL_per_day_with_loglig_date_format()
    {
        var sl = InboxLinkRules.Build(Comp()).Where(l => l.Kind == InboxLinkRules.StartList).ToList();
        Assert.Equal(["SL 22.12", "SL 23.12", "SL 24.12", "SL 25.12", "SL 26.12"], sl.Select(l => l.Text));
        Assert.Equal("https://loglig.com:2053/LeagueTable/GenerateSwimmingAllStartList?competitionId=16174&SelectedDate=22%2F12%2F2026",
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
    public void Without_loglig_id_only_our_page_and_SL_is_capped()
    {
        Assert.Empty(InboxLinkRules.Build(Comp(loglig: null)));
        Assert.Equal([InboxLinkRules.Site], InboxLinkRules.Build(Comp(loglig: null, site: 7)).Select(l => l.Kind));
        Assert.Equal(InboxLinkRules.MaxStartListDays,
            InboxLinkRules.Build(Comp(days: 30)).Count(l => l.Kind == InboxLinkRules.StartList));
    }
}
