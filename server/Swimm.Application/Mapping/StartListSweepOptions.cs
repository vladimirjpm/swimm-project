using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Времена обхода стартовых протоколов — настройки /Admin/Settings, правятся и на /Admin/Jobs
/// (решение Влада 08.12.2026: «все времена как параметры с объяснением, чтобы было просто менять»).
/// Новое значение действует со следующего тика, деплой не нужен.
///
/// С 10.12.2026 (docs/plans/loglig-request-levels-plan.md) — ещё уровень обращений <see cref="Level"/>
/// (<see cref="LogligLevels"/>) и параметры уровня 1: окно и слоты по часам Израиля. Интервалы ниже действуют
/// только на уровне 2; общие для обоих — тихие часы (и повтор после ошибки — только уровень 2, В7).
/// </summary>
/// <param name="NearDays">Уровень 2: «ближайший» старт — до стольких дней (включительно) до начала.</param>
/// <param name="FarIntervalHours">Уровень 2: дальний старт (больше <paramref name="NearDays"/>) — раз в столько часов.</param>
/// <param name="NearNoSeedIntervalHours">Уровень 2: ближайший, посева ещё нет.</param>
/// <param name="NearSeededIntervalHours">Уровень 2: ближайший, посев уже забран (ловим снятия и перестановки).</param>
/// <param name="StartDayIntervalHours">Уровень 2: день старта — до первого заплыва.</param>
/// <param name="RetryAfterErrorHours">Уровень 2: последний забор упал — повтор не позже, чем через столько.</param>
/// <param name="QuietFromLocalHour">Тихие часы: с этого часа по Израилю служба не запускается.</param>
/// <param name="QuietToLocalHour">Тихие часы: до этого часа (не включительно). Равен началу — тихих часов нет.</param>
/// <param name="Level">Уровень обращений к :2053 (<see cref="LogligLevels"/>), умолчание — 1.</param>
/// <param name="L1WindowDays">Уровень 1: окно — старты не дальше стольких дней до начала.</param>
/// <param name="L1FarSlots">Уровень 1: слоты для стартов дальше 2 дней (до окна), «6».</param>
/// <param name="L1NearSlots">Уровень 1: слоты за 1–2 дня до старта, «6,20».</param>
/// <param name="L1StartDaySlots">Уровень 1: слоты в день старта (до первого заплыва), «6».</param>
public sealed record StartListSweepOptions(
    int NearDays = 2,
    int FarIntervalHours = 24,
    int NearNoSeedIntervalHours = 3,
    int NearSeededIntervalHours = 6,
    int StartDayIntervalHours = 3,
    int RetryAfterErrorHours = 3,
    int QuietFromLocalHour = 0,
    int QuietToLocalHour = 6,
    int Level = LogligLevels.Default,
    int L1WindowDays = 3,
    string L1FarSlots = "6",
    string L1NearSlots = "6,20",
    string L1StartDaySlots = "6")
{
    /// <summary>Умолчания продукта — уровень 1 (В4); равны <see cref="From"/> по пустым настройкам.</summary>
    public static readonly StartListSweepOptions Default = new();

    /// <summary>
    /// Прежнее правило — уровень 2 с умолчаниями. Им пользуются вызовы без опций (CLI, старые тесты):
    /// поведение там не поменялось.
    /// </summary>
    public static readonly StartListSweepOptions Standard = new(Level: LogligLevels.Standard);

    /// <summary>Уровень 1: «ближайший» старт — до стольких дней (полоса слотов <see cref="L1NearSlots"/>).</summary>
    public const int L1NearDays = 2;

    public const string NearDaysKey = "StartListNearDays";
    public const string FarIntervalKey = "StartListFarIntervalHours";
    public const string NearNoSeedIntervalKey = "StartListNearNoSeedIntervalHours";
    public const string NearSeededIntervalKey = "StartListNearSeededIntervalHours";
    public const string StartDayIntervalKey = "StartListStartDayIntervalHours";
    public const string RetryAfterErrorKey = "StartListRetryAfterErrorHours";
    public const string QuietFromKey = "StartListQuietFromHour";
    public const string QuietToKey = "StartListQuietToHour";
    public const string L1WindowDaysKey = "StartListL1WindowDays";
    public const string L1FarSlotsKey = "StartListL1FarSlots";
    public const string L1NearSlotsKey = "StartListL1NearSlots";
    public const string L1StartDaySlotsKey = "StartListL1StartDaySlots";

    /// <summary>Целые ключи в порядке показа, с умолчанием и границами (включительно).</summary>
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
        (L1WindowDaysKey, Default.L1WindowDays, 1, 14),
    ];

    /// <summary>Ключи слотов уровня 1 (строка «6,20», <see cref="LocalHourSlots"/>) с умолчанием.</summary>
    public static readonly IReadOnlyList<(string Key, string Default)> SlotKeys =
    [
        (L1FarSlotsKey, Default.L1FarSlots),
        (L1NearSlotsKey, Default.L1NearSlots),
        (L1StartDaySlotsKey, Default.L1StartDaySlots),
    ];

    /// <summary>Ключи, которые действуют только на уровне 2 (подпись в карточке).</summary>
    public static readonly IReadOnlySet<string> Level2OnlyKeys = new HashSet<string>
    {
        NearDaysKey, FarIntervalKey, NearNoSeedIntervalKey, NearSeededIntervalKey, StartDayIntervalKey, RetryAfterErrorKey,
    };

    /// <summary>Ключи, которые действуют только на уровне 1.</summary>
    public static readonly IReadOnlySet<string> Level1OnlyKeys = new HashSet<string>
    {
        L1WindowDaysKey, L1FarSlotsKey, L1NearSlotsKey, L1StartDaySlotsKey,
    };

    public bool IsGentle => Level == LogligLevels.Gentle;

    public TimeSpan FarInterval => TimeSpan.FromHours(FarIntervalHours);
    public TimeSpan NearNoSeedInterval => TimeSpan.FromHours(NearNoSeedIntervalHours);
    public TimeSpan NearSeededInterval => TimeSpan.FromHours(NearSeededIntervalHours);
    public TimeSpan StartDayInterval => TimeSpan.FromHours(StartDayIntervalHours);
    public TimeSpan RetryAfterError => TimeSpan.FromHours(RetryAfterErrorHours);

    public IReadOnlyList<int> FarSlots => LocalHourSlots.TryParse(L1FarSlots) ?? [6];
    public IReadOnlyList<int> NearSlots => LocalHourSlots.TryParse(L1NearSlots) ?? [6, 20];
    public IReadOnlyList<int> StartDaySlots => LocalHourSlots.TryParse(L1StartDaySlots) ?? [6];

    /// <summary>«Ближайший» старт по уровню: на уровне 1 — полоса слотов (2 дня), на уровне 2 — настройка.</summary>
    public int EffectiveNearDays => IsGentle ? L1NearDays : NearDays;

    /// <summary>Окно обхода по уровню: на уровне 1 — не дальше <see cref="L1WindowDays"/>.</summary>
    public int Window(int daysAhead) =>
        IsGentle ? Math.Min(Math.Max(1, daysAhead), L1WindowDays) : Math.Max(1, daysAhead);

    /// <summary>Значение ключа в допустимых границах; неизвестный ключ — false.</summary>
    public static bool IsValid(string key, int value)
    {
        foreach (var k in Keys)
            if (k.Key == key) return value >= k.Min && value <= k.Max;
        return false;
    }

    /// <summary>Ключ слотов уровня 1.</summary>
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
            Read(NearDaysKey), Read(FarIntervalKey), Read(NearNoSeedIntervalKey), Read(NearSeededIntervalKey),
            Read(StartDayIntervalKey), Read(RetryAfterErrorKey), Read(QuietFromKey), Read(QuietToKey),
            LogligLevels.Current(settings), Read(L1WindowDaysKey),
            Slots(L1FarSlotsKey), Slots(L1NearSlotsKey), Slots(L1StartDaySlotsKey));
    }
}
