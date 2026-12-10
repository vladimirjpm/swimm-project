using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

public class SwimmerClubRepeatRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 0, 30, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("old", 8, true)]
    [InlineData("old", 7, true)]
    [InlineData("old", 6, false)]
    [InlineData(null, 30, false)]   // без вердикта — работа шага club-new
    public void Due_OnlyCheckedWithVerdictOlderThanWeek(string? verdict, int daysAgo, bool due) =>
        Assert.Equal(due, SwimmerClubRepeatRules.Due(verdict, Now.AddDays(-daysAgo), Now));

    [Fact]
    public void Due_NeverChecked_NotDue() => Assert.False(SwimmerClubRepeatRules.Due("old", null, Now));
}
