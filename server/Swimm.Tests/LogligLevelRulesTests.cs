using Microsoft.Extensions.Caching.Memory;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Уровни запросов к loglig.com:2053 (docs/plans/loglig-request-levels-plan.md): разбор уровня, слоты по Израилю,
/// results-auto уровня 1 (20:00 и 22:00, В13), службы, которые уровень 1 не запускает (В12).
/// Декабрь: Израиль UTC+2.
/// </summary>
public class LogligLevelRulesTests
{
    private static DateTime Utc(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

    private static AdminSettingsService Settings() => new(new MemoryCache(new MemoryCacheOptions()));

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("1", 1)]
    [InlineData(" 2 ", 2)]
    [InlineData("3", 1)]
    [InlineData("abc", 1)]
    public void Parse_defaults_to_gentle(string? value, int level) =>
        Assert.Equal(level, LogligLevels.Parse(value));

    [Fact]
    public void Setting_defaults_to_level_one_and_accepts_only_one_or_two()
    {
        var s = Settings();
        Assert.Equal("1", s.Get(LogligLevels.SettingKey)!.Value);
        Assert.True(LogligLevels.IsGentle(s));
        Assert.False(s.Update(LogligLevels.SettingKey, "3"));
        Assert.True(s.Update(LogligLevels.SettingKey, "2"));
        Assert.False(LogligLevels.IsGentle(s));
    }

    [Fact]
    public void Level_one_skips_card_and_heat_page_jobs_only()
    {
        var s = Settings();
        foreach (var job in new[] { JobNames.LogligRowsNight, JobNames.SwimmerClubCheck, JobNames.LogligVerify, JobNames.LogligBatch })
            Assert.True(LogligLevels.Skips(job, s));
        Assert.False(LogligLevels.Skips(JobNames.StartList, s));
        Assert.False(LogligLevels.Skips(JobNames.ResultsAuto, s));
        Assert.True(s.Update(LogligLevels.SettingKey, "2"));
        Assert.False(LogligLevels.Skips(JobNames.SwimmerClubCheck, s));
    }

    [Theory]
    [InlineData("6", new[] { 6 })]
    [InlineData("20, 6", new[] { 6, 20 })]
    [InlineData("0,23", new[] { 0, 23 })]
    public void Slots_parse_sorted(string value, int[] hours) =>
        Assert.Equal(hours, LocalHourSlots.TryParse(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("24")]
    [InlineData("-1")]
    [InlineData("6,6")]
    [InlineData("6,x")]
    [InlineData("6,,20")]
    public void Bad_slots_are_rejected(string? value) =>
        Assert.Null(LocalHourSlots.TryParse(value));

    [Fact]
    public void Slot_settings_are_validated()
    {
        var s = Settings();
        Assert.Equal("6,20", s.Get(StartListSweepOptions.L1NearSlotsKey)!.Value);
        Assert.False(s.Update(StartListSweepOptions.L1NearSlotsKey, "6,25"));
        Assert.True(s.Update(StartListSweepOptions.L1NearSlotsKey, "7,19"));
        Assert.Equal([7, 19], StartListSweepOptions.From(s).NearSlots);
        Assert.False(s.Update(ResultsAutoLevelRules.SlotsKey, ""));
        Assert.False(s.Update(StartListSweepOptions.L1WindowDaysKey, "15"));
        Assert.False(s.Update(ResultsAutoLevelRules.RowsPerSlotKey, "0"));
        Assert.False(s.Update(ResultsAutoLevelRules.RowsPerSlotKey, "11"));
    }

    [Fact]
    public void Human_slots()
    {
        Assert.Equal("06:00", LocalHourSlots.Human([6]));
        Assert.Equal("06:00 и 20:00", LocalHourSlots.Human([6, 20]));
        Assert.Equal("06:00, 12:00 и 20:00", LocalHourSlots.Human([6, 12, 20]));
    }

    [Fact]
    public void Last_today_slot_is_israel_day()
    {
        // 10.12 22:30 UTC = 11.12 00:30 по Израилю: сегодняшних слотов ещё нет (вчерашние не в счёт).
        Assert.Null(LocalHourSlots.LastTodayAt(Utc(10, 22, 30), [6, 20]));
        Assert.Equal(Utc(10, 4), LocalHourSlots.LastTodayAt(Utc(10, 10), [6, 20]));
        Assert.Equal(Utc(10, 18), LocalHourSlots.LastTodayAt(Utc(10, 18), [6, 20]));
    }

    [Fact]
    public void Slot_follows_summer_time()
    {
        // Июль: UTC+3 → 06:00 местного = 03:00 UTC.
        Assert.Equal(new DateTime(2026, 7, 1, 3, 0, 0, DateTimeKind.Utc), LocalHourSlots.At(new DateTime(2026, 7, 1), 6));
    }

    // ── results-auto уровня 1 ────────────────────────────────────────────

    private static readonly IReadOnlyList<int> Evening = [20, 22];

    [Fact]
    public void Results_auto_goes_at_twenty_and_twenty_two_only()
    {
        Assert.False(ResultsAutoLevelRules.IsDue(null, Utc(10, 17, 59), Evening));  // 19:59
        Assert.True(ResultsAutoLevelRules.IsDue(null, Utc(10, 18), Evening));       // 20:00
        Assert.False(ResultsAutoLevelRules.IsDue(Utc(10, 18, 1), Utc(10, 19), Evening)); // 21:00, заход 20:01 был
        Assert.True(ResultsAutoLevelRules.IsDue(Utc(10, 18, 1), Utc(10, 20), Evening));  // 22:00
        Assert.False(ResultsAutoLevelRules.IsDue(Utc(10, 20, 1), Utc(10, 21, 30), Evening)); // 23:30
    }

    [Fact]
    public void Results_auto_missed_slot_is_caught_up_same_day_only()
    {
        // Процесс лежал в 20:00 и 22:00 — поднялся в 23:00: тот же день, заход сейчас.
        Assert.True(ResultsAutoLevelRules.IsDue(Utc(9, 20, 1), Utc(10, 21), Evening));
        // Поднялся в 01:00 следующего дня — ждём вечера.
        Assert.False(ResultsAutoLevelRules.IsDue(Utc(9, 20, 1), Utc(10, 23), Evening));
    }

    [Fact]
    public void Results_auto_next_slot()
    {
        Assert.Equal(Utc(10, 18), ResultsAutoLevelRules.NextSlotAt(Utc(10, 10), Evening));
        Assert.Equal(Utc(10, 20), ResultsAutoLevelRules.NextSlotAt(Utc(10, 18, 30), Evening));
        Assert.Equal(Utc(11, 18), ResultsAutoLevelRules.NextSlotAt(Utc(10, 20, 30), Evening));
    }

    // ── Прогноз на 24 ч уровня 1 (§6.3) ─────────────────────────────────

    [Fact]
    public void Forecast_start_list_level1_counts_slots_per_start()
    {
        var now = Utc(10, 10); // 12:00 по Израилю
        var starts = new[]
        {
            (new DateTime(2026, 12, 11), 1, false), // завтра: сегодня 20:00 и завтра 06:00 (день старта)
            (new DateTime(2026, 12, 13), 3, false), // за 3 дня: завтра 06:00 (за 2 дня), 3 даты федерации
            (new DateTime(2026, 12, 20), 1, false), // за окном 3 дней — 0
        };
        var (runs, requests) = LogligForecastRules.StartListLevel1(starts, now, StartListSweepOptions.Default, 14);
        Assert.Equal(2, runs);         // 20:00 сегодня и 06:00 завтра
        Assert.Equal(1 + 1 + 3, requests);
    }

    [Fact]
    public void Forecast_results_auto_level1_two_slots_a_day()
    {
        var runs = LogligForecastRules.ResultsAutoLevel1RunTimes(Utc(10, 10), Evening, rowsPerSlot: 1);
        Assert.Equal([Utc(10, 18, 30), Utc(10, 20, 30)], runs);
        Assert.Equal(4, LogligForecastRules.ResultsAutoLevel1RunTimes(Utc(10, 10), Evening, rowsPerSlot: 2).Count);
    }

    [Fact]
    public void Results_auto_settings_defaults()
    {
        var s = Settings();
        Assert.Equal(Evening, ResultsAutoLevelRules.Slots(s));
        Assert.Equal(1, ResultsAutoLevelRules.RowsPerSlot(s));
        Assert.True(s.Update(ResultsAutoLevelRules.RowsPerSlotKey, "3"));
        Assert.Equal(3, ResultsAutoLevelRules.RowsPerSlot(s));
    }
}
