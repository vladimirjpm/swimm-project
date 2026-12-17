using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Настройки серии пробы темпа :2053 (решение Влада 16.12.2026): <see cref="SeriesEnabledKey"/> / <see cref="SeriesMaxKey"/> /
/// <see cref="SeriesGapKey"/> — вместо одного запроса подряд до первого 429 или до потолка серии. Разовая: после серии ключ
/// сам выключается. При действующем «закрыт до» серия не начинается.
/// Замер блока (<c>Loglig2053ProbeBlockCheckMinutes</c> — запросы мимо «закрыт до» после 429) убран 17.12.2026: 17.12 он
/// отправил ещё 9 запросов после 429 «גישה אוטומטית חסומה» (Retry-After 21 д). Правило Влада: «при 429 не делаешь больше
/// запросов».
/// </summary>
public static class Loglig2053ProbeSettings
{
    public const string SeriesEnabledKey = "Loglig2053ProbeSeriesEnabled";
    public const bool DefaultSeriesEnabled = false;

    public const string SeriesMaxKey = "Loglig2053ProbeSeriesMax";
    public const int DefaultSeriesMax = 60;
    public const int MinSeriesMax = 1;
    public const int MaxSeriesMax = 300;

    /// <summary>Пауза между запросами серии; настоящая — не меньше общей паузы <see cref="OutboundPaceRules.GapKey"/>.</summary>
    public const string SeriesGapKey = "Loglig2053ProbeSeriesGapSeconds";
    public const int DefaultSeriesGapSeconds = 6;
    public const int MaxSeriesGapSeconds = 600;

    public static bool IsValidSeriesMax(int value) => value is >= MinSeriesMax and <= MaxSeriesMax;
    public static bool IsValidSeriesGap(int value) => value is >= 0 and <= MaxSeriesGapSeconds;

    public static bool SeriesEnabled(ISettingsService settings) => settings.GetValue(SeriesEnabledKey, DefaultSeriesEnabled);

    /// <summary>Потолок серии, зажатый в 1..300.</summary>
    public static int SeriesMax(ISettingsService settings) =>
        Math.Clamp(settings.GetValue(SeriesMaxKey, DefaultSeriesMax), MinSeriesMax, MaxSeriesMax);

    /// <summary>Пауза серии в секундах, зажатая в 0..600.</summary>
    public static int SeriesGapSeconds(ISettingsService settings) =>
        Math.Clamp(settings.GetValue(SeriesGapKey, DefaultSeriesGapSeconds), 0, MaxSeriesGapSeconds);

    /// <summary>
    /// Настоящая пауза серии: обработчик очереди держит свою общую паузу между запросами к loglig
    /// (<see cref="OutboundPaceRules.GapKey"/>) и её не обходим — значит, не меньше её (в целых секундах вверх).
    /// </summary>
    public static int EffectiveSeriesGapSeconds(int seriesGapSeconds, int globalGapMs) =>
        Math.Max(seriesGapSeconds, (int)Math.Ceiling(Math.Max(0, globalGapMs) / 1000.0));

    /// <summary>Всё, что нужно разделу «Проба :2053» дашборда и расписанию, из настроек.</summary>
    public static Loglig2053ProbeConfig Read(ISettingsService settings)
    {
        var job = JobNames.Get(JobNames.Loglig2053Probe);
        return new Loglig2053ProbeConfig(
            job.IsEnabled(settings), Math.Max(1, (int)job.Interval(settings).TotalHours),
            SeriesEnabled(settings), SeriesMax(settings), SeriesGapSeconds(settings),
            settings.GetValue(OutboundPaceRules.Loglig2053ProbeOnlyKey, OutboundPaceRules.DefaultLoglig2053ProbeOnly),
            Loglig2053ProbeUserAgent.Current(settings));
    }
}

/// <summary>Настройки пробы одним значением (<see cref="Loglig2053ProbeSettings.Read"/>).</summary>
public sealed record Loglig2053ProbeConfig(
    bool Enabled, int IntervalHours,
    bool SeriesEnabled = false,
    int SeriesMax = Loglig2053ProbeSettings.DefaultSeriesMax,
    int SeriesGapSeconds = Loglig2053ProbeSettings.DefaultSeriesGapSeconds,
    bool ProbeOnly = false,
    string UserAgent = Loglig2053ProbeUserAgent.Neutral);
