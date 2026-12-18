using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Xunit;
using static Swimm.Application.Inbox.InboxStatusRules;

namespace Swimm.Tests;

/// <summary>Таблица «что качать» (docs/plans/azure-inbox-plan.md §7-бис): состояния и «чего не хватает».</summary>
public class InboxStatusRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 9);

    private static InboxStatusFacts Comp(int startOffset, int? endOffset = null, int entries = 0,
        bool pulled = false, bool partial = false, bool cancelled = false, int? loglig = 16322,
        bool regulation = true) => new()
    {
        // По умолчанию регламент сохранён — старые проверки старт-листа и протокола от него не зависят.
        RegulationSaved = regulation,
        RegulationSource = regulation ? "pdf" : null,
        RegulationCheckedAt = regulation ? new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc) : null,
        OrgCompId = 16929,
        Name = "גביע קרן טנדלר",
        Start = Today.AddDays(startOffset),
        End = Today.AddDays(endOffset ?? startOffset),
        LogligId = loglig,
        Entries = entries,
        ProtocolPulled = pulled,
        ProtocolPartial = partial,
        Cancelled = cancelled,
    };

    [Fact]
    public void Future_NoEntries_NeedsStartList_ProtocolAfterStart()
    {
        var s = Build(Comp(1), Today);
        Assert.Equal(StartListStates.Needed, s.StartListState);
        Assert.Equal(ProtocolStates.AfterStart, s.ProtocolState);
        Assert.Equal([NeedStartList], s.Needs);
    }

    [Fact]
    public void Future_WithEntries_NeedsNothing()
    {
        var s = Build(Comp(1, entries: 391), Today);
        Assert.Equal(StartListStates.Have, s.StartListState);
        Assert.Empty(s.Needs);
    }

    [Fact]
    public void Today_NoProtocol_ProtocolWhenPublished()
    {
        var s = Build(Comp(0, entries: 10), Today);
        Assert.Equal(ProtocolStates.Today, s.ProtocolState);
        Assert.Equal([NeedProtocol], s.Needs);
    }

    [Fact]
    public void MultiDay_InProgress_StillNeedsStartListIfMissing()
    {
        var s = Build(Comp(-1, 1), Today);
        Assert.Equal([NeedStartList, NeedProtocol], s.Needs);
    }

    [Fact]
    public void Past_NoProtocol_NeedsProtocolOnly()
    {
        var s = Build(Comp(-3), Today);
        Assert.Equal(StartListStates.NotNeeded, s.StartListState);
        Assert.Equal(ProtocolStates.Needed, s.ProtocolState);
        Assert.Equal([NeedProtocol], s.Needs);
    }

    [Fact]
    public void Past_Pulled_AllThere()
    {
        var s = Build(Comp(-3, pulled: true), Today);
        Assert.Equal(ProtocolStates.Have, s.ProtocolState);
        Assert.Empty(s.Needs);
    }

    [Fact]
    public void Partial_NeedsFullProtocol()
    {
        var s = Build(Comp(-3, pulled: true, partial: true), Today);
        Assert.Equal(ProtocolStates.Partial, s.ProtocolState);
        Assert.Equal([NeedProtocol], s.Needs);
    }

    [Fact]
    public void Cancelled_NeedsNothing()
    {
        var s = Build(Comp(2, cancelled: true), Today);
        Assert.Equal(ProtocolStates.Cancelled, s.ProtocolState);
        Assert.Empty(s.Needs);
    }

    [Fact]
    public void Regulation_Saved_Have_WithSourceAndDate()
    {
        var s = Build(Comp(1, entries: 10), Today);
        Assert.Equal(RegulationStates.Have, s.RegulationState);
        Assert.Equal("pdf", s.RegulationSource);
        Assert.Equal(new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc), s.RegulationCheckedAt);
        Assert.Empty(s.Needs);
    }

    [Theory]
    [InlineData(3, null)]    // старт впереди
    [InlineData(-1, 1)]      // идёт
    [InlineData(-3, null)]   // прошёл, протокола нет — без регламента results-auto его не затянет
    public void Regulation_Missing_Needed(int start, int? end)
    {
        var s = Build(Comp(start, end, entries: 10, regulation: false), Today);
        Assert.Equal(RegulationStates.Needed, s.RegulationState);
        Assert.Null(s.RegulationSource);
        Assert.Null(s.RegulationCheckedAt);
        Assert.Contains(NeedRegulation, s.Needs);
    }

    [Fact]
    public void Regulation_Missing_WithoutLoglig_StillNeeded_LikeStartList()
    {
        var s = Build(Comp(2, loglig: null, regulation: false), Today);
        Assert.Equal(StartListStates.Needed, s.StartListState);
        Assert.Equal(RegulationStates.Needed, s.RegulationState);
        Assert.Equal([NeedStartList, NeedRegulation], s.Needs);
    }

    [Fact]
    public void Regulation_NeedsOrder_StartList_Regulation_Protocol()
    {
        var s = Build(Comp(-1, 1, regulation: false), Today);
        Assert.Equal([NeedStartList, NeedRegulation, NeedProtocol], s.Needs);
    }

    [Fact]
    public void Regulation_ProtocolPulled_NotNeeded()
    {
        var s = Build(Comp(-3, pulled: true, regulation: false), Today);
        Assert.Equal(RegulationStates.NotNeeded, s.RegulationState);
        Assert.Empty(s.Needs);
    }

    [Fact]
    public void Regulation_Cancelled_NotNeeded()
    {
        var s = Build(Comp(2, cancelled: true, regulation: false), Today);
        Assert.Equal(RegulationStates.NotNeeded, s.RegulationState);
        Assert.Empty(s.Needs);
    }

    [Fact]
    public void Regulation_Saved_WinsOverPulled()
    {
        var s = Build(Comp(-3, pulled: true), Today);
        Assert.Equal(RegulationStates.Have, s.RegulationState);
    }

    [Fact]
    public void Links_And_Folder()
    {
        var s = Build(Comp(1), Today);
        Assert.Equal("https://loglig.com:2053/LeagueTable/AthleticsDisciplines/16322", s.LogligUrl);
        Assert.Equal("https://isr.org.il/comp.asp?compID=16929", s.IsrUrl);
        // Полный путь по плану §2: контейнер, страна, папка соревнования и «/» в конце.
        Assert.Equal("inbox/ISR/20261210_comp16929_loglig16322_גביע קרן טנדלר/", s.Folder);
    }

    [Fact]
    public void Folder_WithoutLoglig_AndUnsafeName()
    {
        var s = Build(Comp(1, loglig: null) with { Name = "a/b: \"c\"?" }, Today);
        Assert.Null(s.LogligUrl);
        Assert.Equal("inbox/ISR/20261210_comp16929_ab c/", s.Folder);
    }

    [Fact]
    public void Folder_EmptyName_NoTrailingUnderscore()
    {
        var s = Build(Comp(1) with { Name = "///" }, Today);
        Assert.Equal("inbox/ISR/20261210_comp16929_loglig16322/", s.Folder);
    }

    [Fact]
    public void Folder_StartsWithContainer_EndsWithSlash()
    {
        var s = Build(Comp(1), Today);
        Assert.StartsWith(Container + "/" + CountryIsr + "/", s.Folder);
        Assert.EndsWith("/", s.Folder);
        Assert.Equal(3, s.Folder.Count(c => c == '/'));   // одна папка соревнования, без вложенных
    }

    [Fact]
    public void BuildAll_Window_SevenBackFourteenAhead_SortedByStart()
    {
        var facts = new[]
        {
            Comp(14) with { OrgCompId = 3 },
            Comp(15) with { OrgCompId = 4 },       // за окном
            Comp(-8) with { OrgCompId = 5 },       // за окном
            Comp(-9, -7) with { OrgCompId = 6 },   // кончился ровно на границе — в окне
            Comp(0) with { OrgCompId = 2 },
        };
        var all = BuildAll(facts, Today, DateTime.UtcNow);
        Assert.Equal(Today.AddDays(-7), all.From);
        Assert.Equal(Today.AddDays(14), all.To);
        Assert.Equal([6, 2, 3], all.Competitions.Select(c => c.OrgCompId));
    }

    [Fact]
    public void BuildAll_HidesCompetitionsWhereEverythingIsThere()
    {
        var facts = new[]
        {
            Comp(-2, entries: 10, pulled: true) with { OrgCompId = 1 },                 // всё есть — убираем
            Comp(-2, pulled: true) with { OrgCompId = 2 },                              // SL уже не нужен, результаты есть — убираем
            Comp(-2, entries: 10, pulled: true, partial: true) with { OrgCompId = 3 },  // результаты неполные — остаётся
            Comp(-2, entries: 10) with { OrgCompId = 4 },                               // результатов нет — остаётся
            Comp(3, entries: 10) with { OrgCompId = 5 },                                // будущий: результаты впереди — остаётся
            Comp(4, cancelled: true) with { OrgCompId = 6 },                            // отменён — убираем
        };
        var all = BuildAll(facts, Today, DateTime.UtcNow);
        Assert.Equal([3, 4, 5], all.Competitions.Select(c => c.OrgCompId));
    }
}
