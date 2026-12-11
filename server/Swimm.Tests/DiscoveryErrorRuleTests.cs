using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// «Discovery с ошибкой» без принятых и будущих (решение Влада 11.12.2026): на проде из 20 строк
/// с LastError 16 были помечены «нет результатов» руками, одна — старт через 11 дней.
/// </summary>
public class DiscoveryErrorRuleTests
{
    // 11.12.2026 12:00 UTC = 14:00 по Израилю.
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Past = new(2026, 12, 8);
    private const string Error = "Результаты на странице не опубликованы (нет loglig-iframe).";

    [Fact]
    public void No_error_is_never_counted() =>
        Assert.False(DiscoveryErrorRule.NeedsAttention(null, null, null, Past, Now));

    [Fact]
    public void Past_start_with_error_and_no_mark_is_counted() =>
        Assert.True(DiscoveryErrorRule.NeedsAttention(Error, null, null, Past, Now));

    [Fact]
    public void Human_no_results_mark_is_not_counted() =>
        Assert.False(DiscoveryErrorRule.NeedsAttention(Error, Now.AddDays(-2), "Vladimir Barentsev", Past, Now));

    [Fact]
    public void Parser_no_results_mark_is_still_counted() =>
        Assert.True(DiscoveryErrorRule.NeedsAttention(Error, Now.AddDays(-2), UnifiedSiteInfo.EmptySourceByParse, Past, Now));

    [Fact]
    public void Future_start_is_not_counted() =>
        Assert.False(DiscoveryErrorRule.NeedsAttention(Error, null, null, new DateTime(2026, 12, 22), Now));

    [Fact]
    public void Start_today_is_counted() =>
        Assert.True(DiscoveryErrorRule.NeedsAttention(Error, null, null, new DateTime(2026, 12, 11), Now));

    [Fact]
    public void Day_boundary_follows_Israel_time()
    {
        // 23:30 UTC 10.12 = 01:30 по Израилю 11.12 — старт 11.12 уже «сегодня».
        var lateUtc = new DateTime(2026, 12, 10, 23, 30, 0, DateTimeKind.Utc);
        Assert.True(DiscoveryErrorRule.NeedsAttention(Error, null, null, new DateTime(2026, 12, 11), lateUtc));
    }
}
