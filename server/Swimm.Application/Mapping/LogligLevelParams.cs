using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Ячейка таблицы уровней: настройка, которую можно править на месте (<see cref="Setting"/>), или текст правила кода
/// («следующий слот», «не идёт»).
/// </summary>
public sealed record LogligLevelCell(JobSettingValue? Setting = null, string? Text = null);

/// <summary>Строка таблицы «служба × параметр» блока уровней на /Admin/Jobs (план §6.2).</summary>
public sealed record LogligLevelParamRow(string Job, string Service, string Param, LogligLevelCell Level1, LogligLevelCell Level2);

/// <summary>
/// Таблица параметров уровней (docs/plans/loglig-request-levels-plan.md §6.2): для уровня 1 — ключи <c>…L1…</c>, для
/// уровня 2 — прежние ключи службы. Ключи, умолчания и подписи — из тех же реестров, что читает обход
/// (<see cref="StartListSweepOptions"/>, <see cref="ResultsAutoLevelRules"/>, <see cref="JobNames"/>), поэтому таблица
/// не может разойтись с поведением.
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
        string D(string key) => StartListSweepOptions.Keys.First(k => k.Key == key).Default.ToString();
        string Slot(string key) => StartListSweepOptions.SlotKeys.First(k => k.Key == key).Default;

        const string sl = "Стартовые протоколы";
        const string ra = "Результаты прошедших стартов";
        var rows = new List<LogligLevelParamRow>
        {
            new(JobNames.StartList, sl, "Окно, дней до старта",
                Set(StartListSweepOptions.L1WindowDaysKey, D(StartListSweepOptions.L1WindowDaysKey)),
                Set(JobNames.StartListDaysAheadKey, "14")),
            new(JobNames.StartList, sl, "Дальше 2 дней до старта",
                Set(StartListSweepOptions.L1FarSlotsKey, Slot(StartListSweepOptions.L1FarSlotsKey)),
                Set(StartListSweepOptions.FarIntervalKey, D(StartListSweepOptions.FarIntervalKey))),
            new(JobNames.StartList, sl, "За 2 и 1 день, посева нет",
                Set(StartListSweepOptions.L1NearSlotsKey, Slot(StartListSweepOptions.L1NearSlotsKey)),
                Set(StartListSweepOptions.NearNoSeedIntervalKey, D(StartListSweepOptions.NearNoSeedIntervalKey))),
            new(JobNames.StartList, sl, "За 2 и 1 день, посев есть",
                Txt("те же слоты"),
                Set(StartListSweepOptions.NearSeededIntervalKey, D(StartListSweepOptions.NearSeededIntervalKey))),
            new(JobNames.StartList, sl, "День старта (до первого заплыва)",
                Set(StartListSweepOptions.L1StartDaySlotsKey, Slot(StartListSweepOptions.L1StartDaySlotsKey)),
                Set(StartListSweepOptions.StartDayIntervalKey, D(StartListSweepOptions.StartDayIntervalKey))),
            new(JobNames.StartList, sl, "«Ближайший» старт, дней",
                Txt($"{StartListSweepOptions.L1NearDays} (по слотам)"),
                Set(StartListSweepOptions.NearDaysKey, D(StartListSweepOptions.NearDaysKey))),
            new(JobNames.StartList, sl, "После ошибки забора",
                Txt("следующий слот, без повтора"),
                Set(StartListSweepOptions.RetryAfterErrorKey, D(StartListSweepOptions.RetryAfterErrorKey))),
            new(JobNames.StartList, sl, "Что запрашивается",
                Txt("только SL за даты федерации: без программы и регламента"),
                Set(StartListModes.SettingKey, StartListModes.Default)),
            new(JobNames.ResultsAuto, ra, "Когда",
                Set(ResultsAutoLevelRules.SlotsKey, ResultsAutoLevelRules.DefaultSlots),
                Set(ResultsAutoTickWindow.FromLocalHourKey, ResultsAutoTickWindow.DefaultFromLocalHour.ToString())),
            new(JobNames.ResultsAuto, ra, "Строк за заход / шаг",
                Set(ResultsAutoLevelRules.RowsPerSlotKey, ResultsAutoLevelRules.DefaultRowsPerSlot.ToString()),
                Set(JobNames.Get(JobNames.ResultsAuto).IntervalKey, JobNames.Get(JobNames.ResultsAuto).DefaultIntervalHours.ToString())),
            new(JobNames.ResultsAuto, ra, "Что забирает",
                Txt("только протокол (One PDF), шаги после импорта на :2053 не идут"),
                Set(ResultsAutoScopes.SettingKey, ResultsAutoScopes.Default)),
        };

        foreach (var job in LogligLevels.Level1SkippedJobs.OrderBy(j => j))
        {
            var def = JobNames.Get(job);
            rows.Add(new(job, job, "Запуск",
                Txt("не идёт: только страницы заплывов и карточки пловцов"),
                Set(def.EnabledKey, def.EnabledDefault ? "true" : "false")));
        }
        return rows;
    }
}
