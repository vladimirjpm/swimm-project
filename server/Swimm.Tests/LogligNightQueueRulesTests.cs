using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Xunit;

namespace Swimm.Tests;

/// <summary>Ночная очередь :2053 — чистые правила состояний (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §5).</summary>
public class LogligNightQueueRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 0, 30, 0, DateTimeKind.Utc);

    private static LogligNightItem New() => new()
    {
        Kind = Loglig2053Rows.HeatPages, OrgCompId = 1505, State = LogligNightQueueRules.Pending, QueuedAt = Now.AddDays(-1),
    };

    private static LogligNightOutcome Idle(bool stopped = false) => new(1, 0, false, stopped, "пусто");

    [Fact]
    public void PendingPartialDone()
    {
        var item = New();
        LogligNightQueueRules.After(item, new(21, 20, false, false, "20 стр.", [5, 6, 7], 23), Now);
        Assert.Equal((LogligNightQueueRules.Partial, 21, 1, 23), (item.State, item.Requests, item.Nights, item.PagesTotal));
        Assert.Equal([5, 6, 7], LogligNightQueueRules.ReadPages(item.PagesJson));

        LogligNightQueueRules.After(item, new(3, 3, true, false, "дочитано", []), Now.AddDays(1));
        Assert.Equal((LogligNightQueueRules.Done, 24, 2, 0), (item.State, item.Requests, item.Nights, item.IdleNights));
        Assert.Equal(0, LogligNightQueueRules.PagesLeft(item));
        Assert.Equal(Now.AddDays(1), item.LastRunAt);
    }

    [Fact]
    public void ThirdIdleNight_GivesUp_ProgressResets()
    {
        var item = New();
        LogligNightQueueRules.After(item, Idle(), Now);
        LogligNightQueueRules.After(item, Idle(), Now);
        Assert.Equal((LogligNightQueueRules.Pending, 2), (item.State, item.IdleNights));

        LogligNightQueueRules.After(item, new(2, 1, false, false, "1 стр."), Now);   // продвинулись — счёт с нуля
        Assert.Equal((LogligNightQueueRules.Partial, 0), (item.State, item.IdleNights));

        LogligNightQueueRules.After(item, Idle(), Now);
        LogligNightQueueRules.After(item, Idle(), Now);
        LogligNightQueueRules.After(item, Idle(), Now);
        Assert.Equal((LogligNightQueueRules.GaveUp, 3), (item.State, item.IdleNights));
    }

    [Fact]
    public void NightCutByCap_DoesNotCountAsIdle()
    {
        var item = New();
        LogligNightQueueRules.After(item, Idle(), Now);
        LogligNightQueueRules.After(item, Idle(), Now);
        LogligNightQueueRules.After(item, Idle(stopped: true), Now);
        Assert.Equal((LogligNightQueueRules.Pending, 2, 3), (item.State, item.IdleNights, item.Nights));
    }

    [Fact]
    public void Reimport_ReturnsDoneToPending_PlanReset()
    {
        var item = New();
        LogligNightQueueRules.After(item, new(5, 4, true, false, "всё", [], 4), Now);

        Assert.False(LogligNightQueueRules.ReopensOnReimport(item, Now.AddHours(-1)));   // импорт до прогона
        Assert.False(LogligNightQueueRules.ReopensOnReimport(item, null));
        Assert.True(LogligNightQueueRules.ReopensOnReimport(item, Now.AddHours(5)));

        LogligNightQueueRules.Reopen(item, "переимпорт");
        Assert.Equal((LogligNightQueueRules.Pending, (string?)null, 0, 0), (item.State, item.PagesJson, item.PagesTotal, item.IdleNights));
        Assert.Null(LogligNightQueueRules.PagesLeft(item));
    }

    [Fact]
    public void Reimport_LeavesLiveAndGaveUpAlone()
    {
        var item = New();
        item.State = LogligNightQueueRules.GaveUp;
        item.LastRunAt = Now;
        Assert.False(LogligNightQueueRules.ReopensOnReimport(item, Now.AddDays(1)));
        item.State = LogligNightQueueRules.Partial;
        Assert.False(LogligNightQueueRules.ReopensOnReimport(item, Now.AddDays(1)));
    }

    [Fact]
    public void Expired_ClosedOlderThan30Days()
    {
        var item = New();
        item.State = LogligNightQueueRules.Done;
        item.LastRunAt = Now.AddDays(-31);
        Assert.True(LogligNightQueueRules.Expired(item, Now));
        item.LastRunAt = Now.AddDays(-29);
        Assert.False(LogligNightQueueRules.Expired(item, Now));
        item.State = LogligNightQueueRules.Partial;
        item.LastRunAt = Now.AddDays(-60);
        Assert.False(LogligNightQueueRules.Expired(item, Now));
    }

    [Fact]
    public void LongNote_Clipped()
    {
        var item = New();
        LogligNightQueueRules.After(item, new(0, 0, true, false, new string('x', 900)), Now);
        Assert.Equal(LogligNightQueueRules.NoteMax, item.LastNote!.Length);
    }
}
