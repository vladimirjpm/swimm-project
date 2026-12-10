using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Параметры обхода стартовых протоколов — настройки /Admin/Settings, правятся и на /Admin/Jobs
/// (решение Влада 08.12.2026: «все времена как параметры с объяснением, чтобы было просто менять»).
/// Новое значение действует со следующего тика, деплой не нужен.
///
/// Уровень обращений <see cref="Level"/> (<see cref="LogligLevels"/>) и слоты: окно и часы забора по Израилю
/// (docs/plans/loglig-week-budget-plan.md §8) — на всех трёх уровнях одни и те же. Общие для всех — тихие часы.
/// </summary>
/// <param name="QuietFromLocalHour">Тихие часы: с этого часа по Израилю служба не запускается.</param>
/// <param name="QuietToLocalHour">Тихие часы: до этого часа (не включительно). Равен началу — тихих часов нет.</param>
/// <param name="Level">Уровень обращений к :2053 (<see cref="LogligLevels"/>), умолчание — 1. Правил забора не меняет
/// (они одинаковы на всех уровнях) — только подпись плана обхода на /Admin/Jobs.</param>
/// <param name="L1WindowDays">Слоты: окно — старты не дальше стольких дней до начала.</param>
/// <param name="L1FarSlots">Слоты для стартов дальше 2 дней (до окна), «6».</param>
/// <param name="L1NearSlots">Слоты за 1–2 дня до старта, «6,20».</param>
/// <param name="L1StartDaySlots">Слоты в день старта (до первого заплыва), «6».</param>
public sealed record StartListSweepOptions(
    int QuietFromLocalHour = 0,
    int QuietToLocalHour = 6,
    int Level = LogligLevels.Default,
    int L1WindowDays = 3,
    string L1FarSlots = "6",
    string L1NearSlots = "6,20",
    string L1StartDaySlots = "6")
{
    /// <summary>Умолчания продукта; равны <see cref="From"/> по пустым настройкам.</summary>
    public static readonly StartListSweepOptions Default = new();

    /// <summary>«Ближайший» старт — до стольких дней (полоса слотов <see cref="L1NearSlots"/>).</summary>
    public const int L1NearDays = 2;

    public const string QuietFromKey = "StartListQuietFromHour";
    public const string QuietToKey = "StartListQuietToHour";
    public const string L1WindowDaysKey = "StartListL1WindowDays";
    public const string L1FarSlotsKey = "StartListL1FarSlots";
    public const string L1NearSlotsKey = "StartListL1NearSlots";
    public const string L1StartDaySlotsKey = "StartListL1StartDaySlots";

    /// <summary>Целые ключи в порядке показа, с умолчанием и границами (включительно).</summary>
    public static readonly IReadOnlyList<(string Key, int Default, int Min, int Max)> Keys =
    [
        (QuietFromKey, Default.QuietFromLocalHour, 0, 23),
        (QuietToKey, Default.QuietToLocalHour, 0, 23),
        (L1WindowDaysKey, Default.L1WindowDays, 1, 14),
    ];

    /// <summary>Ключи слотов (строка «6,20», <see cref="LocalHourSlots"/>) с умолчанием.</summary>
    public static readonly IReadOnlyList<(string Key, string Default)> SlotKeys =
    [
        (L1FarSlotsKey, Default.L1FarSlots),
        (L1NearSlotsKey, Default.L1NearSlots),
        (L1StartDaySlotsKey, Default.L1StartDaySlots),
    ];

    public IReadOnlyList<int> FarSlots => LocalHourSlots.TryParse(L1FarSlots) ?? [6];
    public IReadOnlyList<int> NearSlots => LocalHourSlots.TryParse(L1NearSlots) ?? [6, 20];
    public IReadOnlyList<int> StartDaySlots => LocalHourSlots.TryParse(L1StartDaySlots) ?? [6];

    /// <summary>Окно обхода: не дальше <see cref="L1WindowDays"/>.</summary>
    public int Window(int daysAhead) => Math.Min(Math.Max(1, daysAhead), L1WindowDays);

    /// <summary>Значение ключа в допустимых границах; неизвестный ключ — false.</summary>
    public static bool IsValid(string key, int value)
    {
        foreach (var k in Keys)
            if (k.Key == key) return value >= k.Min && value <= k.Max;
        return false;
    }

    /// <summary>Ключ слотов.</summary>
    public static bool IsSlotKey(string key) => SlotKeys.Any(k => k.Key == key);

    /// <summary>Текущие значения из настроек. Значение вне границ (база правлена руками) — умолчание.</summary>
    public static StartListSweepOptions From(ISettingsService settings)
    {
        int Read(string key)
        {
            var (_, def, min, max) = Keys.First(k => k.Key == key);
            var v = settings.GetValue(key, def);
            return v >= min && v <= max ? v : def;
        }

        string Slots(string key)
        {
            var def = SlotKeys.First(k => k.Key == key).Default;
            return LocalHourSlots.TryParse(settings.Get(key)?.Value) is { } hours ? LocalHourSlots.Format(hours) : def;
        }

        return new StartListSweepOptions(
            Read(QuietFromKey), Read(QuietToKey),
            LogligLevels.Current(settings), Read(L1WindowDaysKey),
            Slots(L1FarSlotsKey), Slots(L1NearSlotsKey), Slots(L1StartDaySlotsKey));
    }
}
