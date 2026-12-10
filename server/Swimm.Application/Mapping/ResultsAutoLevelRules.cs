using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>
/// results-auto на всех трёх уровнях (docs/plans/loglig-request-levels-plan.md §5.2, решения Влада 10.12.2026, В13; уровни
/// :2053 — docs/plans/loglig-week-budget-plan.md §8): заходы только в слоты <see cref="SlotsKey"/> (умолчание 20:00 и
/// 22:00 по Израилю, третьего нет), за слот — <see cref="RowsPerSlotKey"/> строк; перепроверки «ещё идёт» / «ждёт тебя»
/// попадают в ближайший слот, а не в час; шаги после импорта на :2053 фон не ведёт (их берёт ночная очередь).
/// </summary>
public static class ResultsAutoLevelRules
{
    /// <summary>Заметка итога: шаги после импорта фон не ведёт.</summary>
    public const string PostImportSkippedText = "пропущено — шаги после импорта на :2053 фон не ведёт (их берёт ночная очередь)";

    public const string SlotsKey = "ResultsAutoL1Slots";
    public const string DefaultSlots = "20,22";

    public const string RowsPerSlotKey = "ResultsAutoL1RowsPerSlot";
    public const int DefaultRowsPerSlot = 1;
    public const int MaxRowsPerSlot = 10;

    /// <summary>
    /// Допуск выбора строки в слоте: строка «ещё идёт», проверенная в 20:03, должна попасть в слот 22:00, хотя до
    /// её перепроверки (2 ч) не хватает пары минут. Меньше промежутка между слотами — дважды за слот не возьмётся.
    /// </summary>
    public static readonly TimeSpan PickAhead = TimeSpan.FromMinutes(30);

    public static IReadOnlyList<int> Slots(ISettingsService settings) =>
        LocalHourSlots.TryParse(settings.Get(SlotsKey)?.Value) ?? LocalHourSlots.TryParse(DefaultSlots)!;

    public static int RowsPerSlot(ISettingsService settings)
    {
        var v = settings.GetValue(RowsPerSlotKey, DefaultRowsPerSlot);
        return v is >= 1 and <= MaxRowsPerSlot ? v : DefaultRowsPerSlot;
    }

    public static bool IsValidRowsPerSlot(int value) => value is >= 1 and <= MaxRowsPerSlot;

    /// <summary>
    /// Пора ли заход: сегодня (по Израилю) наступил слот, а прошлый заход был раньше него. Пропущенный слот
    /// (процесс лежал) догоняется в тот же день; вчерашний — нет.
    /// </summary>
    public static bool IsDue(DateTime? lastAttemptUtc, DateTime nowUtc, IReadOnlyList<int> slots) =>
        LocalHourSlots.LastTodayAt(nowUtc, slots) is { } slot && (lastAttemptUtc is not { } last || last < slot);

    /// <summary>Ближайший будущий слот (для «следующий» в карточке).</summary>
    public static DateTime? NextSlotAt(DateTime nowUtc, IReadOnlyList<int> slots)
    {
        var today = Constants.IsraelTime.ToLocal(nowUtc).Date;
        for (var d = 0; d < 3; d++)
            foreach (var t in LocalHourSlots.OfDay(today.AddDays(d), slots))
                if (t > nowUtc) return t;
        return null;
    }
}
