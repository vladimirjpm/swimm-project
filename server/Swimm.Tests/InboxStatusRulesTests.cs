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
        bool pulled = false, bool partial = false, bool cancelled = false, int? loglig = 16322) => new()
    {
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
    public void Links_And_Folder()
    {
        var s = Build(Comp(1), Today);
        Assert.Equal("https://loglig.com:2053/LeagueTable/AthleticsDisciplines/16322", s.LogligUrl);
        Assert.Equal("https://isr.org.il/comp.asp?compID=16929", s.IsrUrl);
        Assert.Equal("ISR/20261210_comp16929_loglig16322_גביע קרן טנדלר", s.Folder);
    }

    [Fact]
    public void Folder_WithoutLoglig_AndUnsafeName()
    {
        var s = Build(Comp(1, loglig: null) with { Name = "a/b: \"c\"?" }, Today);
        Assert.Null(s.LogligUrl);
        Assert.Equal("ISR/20261210_comp16929_ab c", s.Folder);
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
}
