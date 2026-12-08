using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Времена обхода стартовых протоколов — настройки /Admin/Settings, правятся и в карточке службы на
/// /Admin/Jobs (решение Влада 08.12.2026: «все времена как параметры с объяснением, чтобы было
/// просто менять»). Умолчания — прежние константы <see cref="StartListSweepRules"/>; новое значение
/// действует со следующего тика, деплой не нужен.
/// </summary>
/// <param name="NearDays">«Ближайший» старт — до стольких дней (включительно) до начала.</param>
/// <param name="FarIntervalHours">Дальний старт (больше <paramref name="NearDays"/>) — раз в столько часов.</param>
/// <param name="NearNoSeedIntervalHours">Ближайший, посева ещё нет.</param>
/// <param name="NearSeededIntervalHours">Ближайший, посев уже забран (ловим снятия и перестановки).</param>
/// <param name="StartDayIntervalHours">День старта — до первого заплыва.</param>
/// <param name="RetryAfterErrorHours">Последний забор упал — повтор не позже, чем через столько.</param>
/// <param name="QuietFromLocalHour">Тихие часы: с этого часа по Израилю служба не запускается.</param>
/// <param name="QuietToLocalHour">Тихие часы: до этого часа (не включительно). Равен началу — тихих часов нет.</param>
public sealed record StartListSweepOptions(
    int NearDays = 2,
    int FarIntervalHours = 24,
    int NearNoSeedIntervalHours = 3,
    int NearSeededIntervalHours = 6,
    int StartDayIntervalHours = 3,
    int RetryAfterErrorHours = 3,
    int QuietFromLocalHour = 0,
    int QuietToLocalHour = 6)
{
    public static readonly StartListSweepOptions Default = new();

    public const string NearDaysKey = "StartListNearDays";
    public const string FarIntervalKey = "StartListFarIntervalHours";
    public const string NearNoSeedIntervalKey = "StartListNearNoSeedIntervalHours";
    public const string NearSeededIntervalKey = "StartListNearSeededIntervalHours";
    public const string StartDayIntervalKey = "StartListStartDayIntervalHours";
    public const string RetryAfterErrorKey = "StartListRetryAfterErrorHours";
    public const string QuietFromKey = "StartListQuietFromHour";
    public const string QuietToKey = "StartListQuietToHour";

    /// <summary>Ключи в порядке показа, с умолчанием и границами (включительно).</summary>
    public static readonly IReadOnlyList<(string Key, int Default, int Min, int Max)> Keys =
    [
        (NearDaysKey, Default.NearDays, 1, 14),
        (FarIntervalKey, Default.FarIntervalHours, 1, 168),
        (NearNoSeedIntervalKey, Default.NearNoSeedIntervalHours, 1, 48),
        (NearSeededIntervalKey, Default.NearSeededIntervalHours, 1, 48),
        (StartDayIntervalKey, Default.StartDayIntervalHours, 1, 24),
        (RetryAfterErrorKey, Default.RetryAfterErrorHours, 1, 48),
        (QuietFromKey, Default.QuietFromLocalHour, 0, 23),
        (QuietToKey, Default.QuietToLocalHour, 0, 23),
    ];

    public TimeSpan FarInterval => TimeSpan.FromHours(FarIntervalHours);
    public TimeSpan NearNoSeedInterval => TimeSpan.FromHours(NearNoSeedIntervalHours);
    public TimeSpan NearSeededInterval => TimeSpan.FromHours(NearSeededIntervalHours);
    public TimeSpan StartDayInterval => TimeSpan.FromHours(StartDayIntervalHours);
    public TimeSpan RetryAfterError => TimeSpan.FromHours(RetryAfterErrorHours);

    /// <summary>Значение ключа в допустимых границах; неизвестный ключ — false.</summary>
    public static bool IsValid(string key, int value)
    {
        foreach (var k in Keys)
            if (k.Key == key) return value >= k.Min && value <= k.Max;
        return false;
    }

    /// <summary>Текущие значения из настроек. Значение вне границ (база правлена руками) — умолчание.</summary>
    public static StartListSweepOptions From(ISettingsService settings)
    {
        int Read(string key)
        {
            var (_, def, min, max) = Keys.First(k => k.Key == key);
            var v = settings.GetValue(key, def);
            return v >= min && v <= max ? v : def;
        }

        return new StartListSweepOptions(
            Read(NearDaysKey), Read(FarIntervalKey), Read(NearNoSeedIntervalKey), Read(NearSeededIntervalKey),
            Read(StartDayIntervalKey), Read(RetryAfterErrorKey), Read(QuietFromKey), Read(QuietToKey));
    }
}
