using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Вечерняя программа до посева финалов (16923, 23.12.2026) — <see cref="EveningProgrammeRules"/>.</summary>
public class EveningProgrammeRulesTests
{
    private static readonly DateOnly Day = new(2026, 12, 24);

    [Fact]
    public void FromMorning_gives_a_final_per_prelim_discipline_in_morning_order()
    {
        var events = EveningProgrammeRules.FromMorning(
        [
            ("50", "breaststroke", "female", "timed-final", 49), ("50", "breaststroke", "female", "prelim", 56),
            ("50", "breaststroke", "male", "prelim", 57),
            // женских предварительных нет, но возрастные группы плывут — финал будет
            ("100", "butterfly", "female", "timed-final", 67), ("100", "butterfly", "male", "prelim", 75),
            // только прямой финал — вечером не плывут
            ("800", "freestyle", "male", "timed-final", 108),
        ]);

        Assert.Equal(["50 breaststroke female", "50 breaststroke male", "100 butterfly female", "100 butterfly male"],
            events.Select(e => $"{e.Distance} {e.StyleName} {e.Gender}"));
        Assert.All(events, e => { Assert.Null(e.StartAt); Assert.Null(e.EventNumber); });
    }

    [Fact]
    public void FromSetting_reads_numbers_times_and_relays()
    {
        const string value = "16923/2026-12-24: 821 18:58 4x100 freestyle female; 813 - 50 breaststroke female"
                             + " | 16923/2026-12-25: 823 17:00 50 freestyle female";
        var events = EveningProgrammeRules.FromSetting(value, 16923, Day)!;
        Assert.Equal([813, 821], events.Select(e => e.EventNumber));
        Assert.Null(events[0].StartAt);
        Assert.Equal("4X100", events[1].Distance);
        Assert.Equal(new DateTime(2026, 12, 24, 16, 58, 0, DateTimeKind.Utc), events[1].StartAt); // зима: UTC+2

        Assert.Null(EveningProgrammeRules.FromSetting(value, 16923, Day.AddDays(2)));
        Assert.Null(EveningProgrammeRules.FromSetting(value, 100, Day));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("16923/2026-12-24:", false)]
    [InlineData("16923/2026-13-24: 813 - 50 breaststroke female", false)]
    [InlineData("16923/2026-12-24: 813 25:00 50 breaststroke female", false)]
    [InlineData("813 17:00 50 breaststroke female", false)]
    public void IsValid_rejects_broken_text(string? value, bool ok) => Assert.Equal(ok, EveningProgrammeRules.IsValid(value));
}
