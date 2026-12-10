using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>П1: срок молчания :2053 после 429 — из Retry-After, в рамках [LogligBlockPauseMinutes; 14 суток] (§5, §12).</summary>
public class LogligRetryAfterRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Seconds_LongerThanFloor_Honoured() =>
        Assert.Equal(TimeSpan.FromSeconds(492_480),   // 5,7 суток — так ответил loglig в декабре
            LogligRetryAfterRules.PauseFor(TimeSpan.FromSeconds(492_480), null, 180, Now));

    [Fact]
    public void Date_Honoured() =>
        Assert.Equal(TimeSpan.FromDays(2),
            LogligRetryAfterRules.PauseFor(null, new DateTimeOffset(Now.AddDays(2)), 180, Now));

    [Fact]
    public void ShortHeader_RaisedToFloor() =>
        Assert.Equal(TimeSpan.FromMinutes(180), LogligRetryAfterRules.PauseFor(TimeSpan.FromSeconds(300), null, 180, Now));

    [Fact]
    public void HugeHeader_CappedAt14Days()
    {
        Assert.Equal(TimeSpan.FromDays(14), LogligRetryAfterRules.PauseFor(TimeSpan.FromDays(60), null, 180, Now));
        Assert.Equal(TimeSpan.FromDays(14), LogligRetryAfterRules.PauseFor(null, new DateTimeOffset(Now.AddYears(1)), 180, Now));
    }

    [Fact]
    public void NoHeader_AsBefore()
    {
        Assert.Equal(TimeSpan.FromMinutes(180), LogligRetryAfterRules.PauseFor(null, null, 180, Now));
        Assert.Null(LogligRetryAfterRules.PauseFor(null, null, 0, Now));        // 0 и без заголовка — не останавливаться
    }

    [Fact]
    public void PauseOff_HeaderStillHonoured_PastDateIgnored()
    {
        Assert.Equal(TimeSpan.FromHours(1), LogligRetryAfterRules.PauseFor(TimeSpan.FromHours(1), null, 0, Now));
        Assert.Null(LogligRetryAfterRules.PauseFor(null, new DateTimeOffset(Now.AddHours(-1)), 0, Now));
        Assert.Equal(TimeSpan.FromMinutes(180),
            LogligRetryAfterRules.PauseFor(null, new DateTimeOffset(Now.AddHours(-1)), 180, Now));
    }
}
