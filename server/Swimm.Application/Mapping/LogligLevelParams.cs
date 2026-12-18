using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Ячейка таблицы уровней: настройка, которую можно править на месте (<see cref="Setting"/>), или текст правила кода
/// («следующий слот», «этап 2»).
/// </summary>
public sealed record LogligLevelCell(JobSettingValue? Setting = null, string? Text = null);

/// <summary>
/// Строка таблицы «служба × параметр» блока уровней на /Admin/Jobs. <see cref="Level2"/> и <see cref="Level3"/> = null —
/// параметр общий для всех уровней: одна ячейка <see cref="Level1"/> на три колонки.
/// </summary>
public sealed record LogligLevelParamRow(
    string Job, string Service, string Param, LogligLevelCell Level1, LogligLevelCell? Level2 = null, LogligLevelCell? Level3 = null)
{
    public bool Shared => Level2 is null && Level3 is null;
}

/// <summary>
/// Таблица уровней 1 / 2 / 3 (docs/plans/loglig-week-budget-plan.md §1, §8): потолок дня — правимые настройки
/// <c>Loglig2053DayCapL1/L2/L3</c>; заборы одинаковы на всех уровнях — общие строки со слотами; то, на что уровни
/// тратят остаток дня, — отдельная таблица «вид запроса × уровень» (<see cref="Loglig2053Table"/>). Ключи, умолчания и подписи — из тех же
/// реестров, что читает обход (<see cref="StartListSweepOptions"/>, <see cref="ResultsAutoLevelRules"/>,
/// <see cref="Loglig2053BudgetRules"/>, <see cref="JobNames"/>), поэтому таблица не может разойтись с поведением.
/// </summary>
public static class LogligLevelParams
{
    public static IReadOnlyList<LogligLevelParamRow> Describe(ISettingsService settings)
    {
        JobSettingValue S(string key, string def) =>
            settings.Get(key) is { } s
                ? new JobSettingValue(key, s.Value, false, s.DataType, s.Description, def)
                : new JobSettingValue(key, null, true, DefaultValue: def);
        LogligLevelCell Set(string key, string def) => new(S(key, def));
        LogligLevelCell Txt(string text) => new(Text: text);
        LogligLevelCell Cap(int level) =>
            Set(Loglig2053BudgetRules.CapKeyFor(level), Loglig2053BudgetRules.DefaultCapFor(level).ToString());
        string D(string key) => StartListSweepOptions.Keys.First(k => k.Key == key).Default.ToString();
        string Slot(string key) => StartListSweepOptions.SlotKeys.First(k => k.Key == key).Default;

        const string all = "Все службы :2053";
        const string sl = "Стартовые протоколы";
        const string ra = "Результаты прошедших стартов";
        var rows = new List<LogligLevelParamRow>
        {
            new("", all, "Потолок дня, запросов к :2053 (сутки по Израилю)", Cap(1), Cap(2), Cap(3)),
            new(JobNames.StartList, sl, "Окно, дней до старта",
                Set(StartListSweepOptions.L1WindowDaysKey, D(StartListSweepOptions.L1WindowDaysKey))),
            new(JobNames.StartList, sl, "Дальше 2 дней до старта",
                Set(StartListSweepOptions.L1FarSlotsKey, Slot(StartListSweepOptions.L1FarSlotsKey))),
            new(JobNames.StartList, sl, "За 2 и 1 день",
                Set(StartListSweepOptions.L1NearSlotsKey, Slot(StartListSweepOptions.L1NearSlotsKey))),
            new(JobNames.StartList, sl, "День старта (до первого заплыва)",
                Set(StartListSweepOptions.L1StartDaySlotsKey, Slot(StartListSweepOptions.L1StartDaySlotsKey))),
            new(JobNames.StartList, sl, "После ошибки забора", Txt("следующий слот, без повтора")),
            new(JobNames.StartList, sl, "Что запрашивается", Txt("только общий SL за все дни, одним запросом: без программы и регламента")),
            new(JobNames.ResultsAuto, ra, "Когда",
                Set(ResultsAutoLevelRules.SlotsKey, ResultsAutoLevelRules.DefaultSlots)),
            new(JobNames.ResultsAuto, ra, "Строк за слот",
                Set(ResultsAutoLevelRules.RowsPerSlotKey, ResultsAutoLevelRules.DefaultRowsPerSlot.ToString())),
            new(JobNames.ResultsAuto, ra, "Что забирает",
                Txt($"протокол (PDF, не :2053) + программа, регламент и зачёт — {LogligLevelCost.ResultsAutoRowRequests} " +
                    "запросов к :2053 на строку; шаги после импорта на :2053 не идут")),
        };

        foreach (var job in LogligLevels.CardJobs.OrderBy(j => j))
            rows.Add(new(job, job, "Запуск", Txt(job == JobNames.LogligRowsNight
                ? "уровень 1 — только постановка в очередь; уровни 2–3 — ночь 01–06, шаги в остаток дня (этап 2б)"
                : $"не запускается ни на одном уровне: {LogligLevels.SkipText(job)}")));
        return rows;
    }
}
