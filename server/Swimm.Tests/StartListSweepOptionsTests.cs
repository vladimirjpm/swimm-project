using System;
using Microsoft.Extensions.Caching.Memory;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Времена обхода старт-листов — настройки /Admin/Settings (решение Влада 08.12.2026): умолчания
/// равны прежним константам, правка действует без перезапуска, границы проверяются.
/// </summary>
public class StartListSweepOptionsTests
{
    // 20.11.2026 10:00 UTC = 12:00 по Израилю.
    private static readonly DateTime Now = new(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = new(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);

    private static AdminSettingsService Settings() => new(new MemoryCache(new MemoryCacheOptions()));

    private static StartListSweepCandidate SeededTomorrow(TimeSpan pulledAgo) =>
        new(1, Today.AddDays(1), true, [new StartListPullFact(Now - pulledAgo, StartListPullStatus.Ok, 30, 120, 0, 0, 0)]);

    [Fact]
    public void Defaults_are_the_old_rule_numbers()
    {
        var d = StartListSweepOptions.Default;
        Assert.Equal(2, d.NearDays);
        Assert.Equal(TimeSpan.FromHours(24), d.FarInterval);
        Assert.Equal(TimeSpan.FromHours(3), d.NearNoSeedInterval);
        Assert.Equal(TimeSpan.FromHours(6), d.NearSeededInterval);
        Assert.Equal(TimeSpan.FromHours(3), d.StartDayInterval);
        Assert.Equal(TimeSpan.FromHours(3), d.RetryAfterError);
        Assert.Equal((0, 6), (d.QuietFromLocalHour, d.QuietToLocalHour));
    }

    [Fact]
    public void Every_key_is_seeded_with_its_default_and_a_description()
    {
        var settings = Settings();
        foreach (var (key, def, _, _) in StartListSweepOptions.Keys)
        {
            var s = settings.Get(key);
            Assert.NotNull(s);
            Assert.Equal("int", s!.DataType);
            Assert.Equal(def.ToString(), s.Value);
            Assert.False(string.IsNullOrWhiteSpace(s.Description));
        }
        Assert.Equal(StartListSweepOptions.Default, StartListSweepOptions.From(settings));
    }

    [Fact]
    public void Update_checks_bounds()
    {
        var settings = Settings();
        Assert.False(settings.Update(StartListSweepOptions.NearSeededIntervalKey, "0"));
        Assert.False(settings.Update(StartListSweepOptions.NearSeededIntervalKey, "49"));
        Assert.False(settings.Update(StartListSweepOptions.QuietToKey, "24"));
        Assert.False(settings.Update(StartListSweepOptions.FarIntervalKey, "abc"));
        Assert.True(settings.Update(StartListSweepOptions.NearSeededIntervalKey, "12"));
        Assert.True(settings.Update(StartListSweepOptions.QuietFromKey, "22"));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    [InlineData("3")]
    public void Background_uses_slots_on_every_level(string level)
    {
        // Уровни :2053 (12.2026, loglig-week-budget-plan §8): правила забора одинаковы — слоты; интервалы не действуют.
        var settings = Settings();
        Assert.True(settings.Update(LogligLevels.SettingKey, level));
        Assert.True(settings.Update(StartListSweepOptions.NearSeededIntervalKey, "1"));
        var o = StartListSweepOptions.From(settings);
        Assert.True(o.IsGentle);
        Assert.Equal(int.Parse(level), o.Level);
        // Забор за 7 ч до 12:00 = 05:00 — до слота 06:00 полосы «за 1 день»: пора. Забор в 11:00 — после слота: рано,
        // хотя интервал 1 ч сказал бы «пора».
        Assert.Equal(StartListSweepVerdict.Due, StartListSweepRules.Decide(SeededTomorrow(TimeSpan.FromHours(7)), Now, 14, o));
        Assert.Equal(StartListSweepVerdict.TooEarly, StartListSweepRules.Decide(SeededTomorrow(TimeSpan.FromHours(1)), Now, 14, o));
    }

    [Fact]
    public void Changed_setting_applies_without_restart()
    {
        // Интервалы — прежние правила уровня 2: фон их больше не получает, правила проверяются с явным флагом.
        var settings = Settings();
        var candidate = SeededTomorrow(TimeSpan.FromHours(7));
        Assert.Equal(StartListSweepVerdict.Due,
            StartListSweepRules.Decide(candidate, Now, 14, StartListSweepOptions.From(settings) with { Intervals = true }));

        Assert.True(settings.Update(StartListSweepOptions.NearSeededIntervalKey, "12"));
        var o = StartListSweepOptions.From(settings) with { Intervals = true };
        Assert.Equal(TimeSpan.FromHours(12), o.NearSeededInterval);
        Assert.Equal(StartListSweepVerdict.TooEarly, StartListSweepRules.Decide(candidate, Now, 14, o));
        // Допуска на длину тика нет (Slack = 0, 10.12.2026): 11 ч из 12 — ещё рано, 12 — пора.
        Assert.Equal(StartListSweepVerdict.TooEarly, StartListSweepRules.Decide(SeededTomorrow(TimeSpan.FromHours(11)), Now, 14, o));
        Assert.Equal(StartListSweepVerdict.Due, StartListSweepRules.Decide(SeededTomorrow(TimeSpan.FromHours(12)), Now, 14, o));
    }

    [Fact]
    public void NearDays_moves_the_probe_border()
    {
        var inThreeDays = new StartListSweepCandidate(1, Today.AddDays(3), true, []);
        Assert.True(StartListSweepRules.StopEarlyIfNoSeed(inThreeDays, Now));
        Assert.False(StartListSweepRules.StopEarlyIfNoSeed(inThreeDays, Now, new StartListSweepOptions(NearDays: 3, Intervals: true)));
        Assert.Equal(TimeSpan.FromHours(3),
            StartListSweepRules.Interval(inThreeDays, Now, 14, new StartListSweepOptions(NearDays: 3, Intervals: true)));
    }

    [Fact]
    public void RetryAfterError_is_a_setting()
    {
        var failed = new StartListSweepCandidate(1, Today.AddDays(5), true,
            [new StartListPullFact(Now - TimeSpan.FromHours(5), StartListPullStatus.Error, 0, 0, 0, 0, 0)]);
        Assert.Equal(StartListSweepVerdict.Due, StartListSweepRules.Decide(failed, Now, 14));
        Assert.Equal(StartListSweepVerdict.TooEarly,
            StartListSweepRules.Decide(failed, Now, 14, new StartListSweepOptions(RetryAfterErrorHours: 12, Intervals: true)));
    }

    // Декабрь: Израиль UTC+2.
    [Theory]
    [InlineData(22, 6, 19, 59, false)] // 21:59 местного
    [InlineData(22, 6, 20, 0, true)]   // 22:00 — окно через полночь
    [InlineData(22, 6, 1, 0, true)]    // 03:00
    [InlineData(22, 6, 4, 0, false)]   // 06:00
    [InlineData(5, 5, 1, 0, false)]    // начало = конец — тихих часов нет
    [InlineData(1, 4, 0, 0, true)]     // 02:00 в окне 01–04
    public void QuietHours_from_settings_including_over_midnight(int from, int to, int utcHour, int minute, bool quiet) =>
        Assert.Equal(quiet, StartListSweepRules.InQuietHours(
            new DateTime(2026, 12, 8, utcHour, minute, 0, DateTimeKind.Utc),
            new StartListSweepOptions(QuietFromLocalHour: from, QuietToLocalHour: to)));

    [Fact]
    public void Out_of_range_value_in_db_falls_back_to_default()
    {
        var settings = new Moq.Mock<Swimm.Application.Abstractions.ISettingsService>();
        settings.Setup(s => s.GetValue(Moq.It.IsAny<string>(), Moq.It.IsAny<int>()))
            .Returns((string key, int def) => key == StartListSweepOptions.FarIntervalKey ? 0 : def);
        Assert.Equal(StartListSweepOptions.Default.FarIntervalHours, StartListSweepOptions.From(settings.Object).FarIntervalHours);
    }
}
