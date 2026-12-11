using Swimm.Application.Abstractions;
using Swimm.Application.Inbox;
using Swimm.Infrastructure.Data.Configurations;
using Xunit;

namespace Swimm.Tests;

/// <summary>Выключатель обхода папки, хвост строки итога и список статусов (И1).</summary>
public class InboxScanRulesTests
{
    private static InboxScanReport Report(int added = 0, int dup = 0, int failed = 0, int deferred = 0, bool configured = true) =>
        new(configured, added + dup + failed, added, dup, failed, deferred, []);

    [Fact]
    public async Task Disabled_TailIsEmpty_AndScanIsNeverCalled()
    {
        var called = false;
        var tail = await InboxScanRules.RunTailAsync(false, _ => { called = true; return Task.FromResult(Report()); }, CancellationToken.None);

        Assert.Equal("", tail);
        Assert.False(called);
    }

    [Fact]
    public async Task Enabled_TailShowsCounts()
    {
        var tail = await InboxScanRules.RunTailAsync(true, _ => Task.FromResult(Report(added: 2, dup: 1)), CancellationToken.None);

        Assert.Equal(" | папка: новых 2, дублей 1, отказов 0", tail);
    }

    [Fact]
    public void Tail_Deferred_AddsWaiting() =>
        Assert.Equal(" | папка: новых 50, дублей 0, отказов 0, ещё ждут 7", InboxScanRules.Tail(Report(added: 50, deferred: 7)));

    [Fact]
    public void Tail_NotConfigured() =>
        Assert.Equal(" | папка: не настроена", InboxScanRules.Tail(Report(configured: false)));

    [Fact]
    public async Task Failure_DoesNotThrow_TailHasFirstLine()
    {
        Exception? logged = null;
        var tail = await InboxScanRules.RunTailAsync(true,
            _ => throw new InvalidOperationException("нет прав\nвторая строка"), CancellationToken.None, ex => logged = ex);

        Assert.Equal(" | папка: сбой — нет прав", tail);
        Assert.NotNull(logged);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        await Assert.ThrowsAsync<OperationCanceledException>(() => InboxScanRules.RunTailAsync(true,
            _ => throw new OperationCanceledException(), CancellationToken.None));
    }

    [Fact]
    public void Status_CheckSql_ContainsEveryStatus_AndTheFiveAreExpected()
    {
        // InMemory CHECK не проверяет — сверяем текст ограничения со списком статусов.
        var sql = InboxFileConfiguration.StatusCheckSql;
        foreach (var s in InboxFileStatuses.All) Assert.Contains($"'{s}'", sql);
        Assert.Equal(["new", "done", "skipped-duplicate", "waiting-human", "failed"], InboxFileStatuses.All);
    }

    [Fact]
    public void MaxNewPerScan_Is50() => Assert.Equal(50, InboxScanRules.MaxNewPerScan);
}
