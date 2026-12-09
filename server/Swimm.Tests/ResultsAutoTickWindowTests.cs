using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Вечернее окно results-auto (09.12.2026): на loglig.com за протоколами — только с часа начала по
/// Израилю до полуночи. Декабрь — Израиль UTC+2.
/// </summary>
public class ResultsAutoTickWindowTests
{
    [Theory]
    [InlineData(10, false)]  // 12:00 — днём не ходим
    [InlineData(17, false)]  // 19:00
    [InlineData(18, true)]   // 20:00 — окно открылось
    [InlineData(21, true)]   // 23:00
    [InlineData(22, false)]  // 00:00 следующего дня — закрыто
    public void Open_from_20_local_until_midnight(int utcHour, bool expected) =>
        Assert.Equal(expected, ResultsAutoTickWindow.IsOpen(new DateTime(2026, 12, 9, utcHour, 0, 0, DateTimeKind.Utc), 20));

    [Fact]
    public void Zero_means_always_open() =>
        Assert.True(ResultsAutoTickWindow.IsOpen(new DateTime(2026, 12, 9, 8, 0, 0, DateTimeKind.Utc), 0));

    [Fact]
    public void NextOpen_daytime_waits_for_evening_inside_window_is_now()
    {
        var day = new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);       // 12:00 IL
        Assert.Equal(new DateTime(2026, 12, 9, 18, 0, 0, DateTimeKind.Utc), ResultsAutoTickWindow.NextOpenUtc(day, 20));

        var evening = new DateTime(2026, 12, 9, 19, 30, 0, DateTimeKind.Utc); // 21:30 IL
        Assert.Equal(evening, ResultsAutoTickWindow.NextOpenUtc(evening, 20));

        // Последний тик в 23:10 → +1 ч = 00:10 следующего дня → ждём 20:00 того дня.
        var afterMidnight = new DateTime(2026, 12, 9, 22, 10, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 10, 18, 0, 0, DateTimeKind.Utc), ResultsAutoTickWindow.NextOpenUtc(afterMidnight, 20));
    }

    [Theory]
    [InlineData(null, 20)]   // ключа нет — умолчание
    [InlineData("0", 0)]
    [InlineData("18", 18)]
    [InlineData("24", 20)]   // вне 0–23 — умолчание
    [InlineData("-1", 20)]
    public void FromHour_reads_setting_with_default(string? value, int expected)
    {
        var settings = new AdminSettingsService(new MemoryCache(Options.Create(new MemoryCacheOptions())));
        if (value is not null) settings.Update(ResultsAutoTickWindow.FromLocalHourKey, value);
        Assert.Equal(expected, ResultsAutoTickWindow.FromHour(settings));
    }
}
