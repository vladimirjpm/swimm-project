using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// <see cref="ILogligForecastService"/>: собирает вход <see cref="LogligForecastRules"/> — настройки задач,
/// их последний успешный прогон (<c>Sys_JobRuns</c>), строки «Входящих» глазами results-auto и цену
/// захода из телеметрии (<see cref="ILogligPaceStatsReader"/>, тот же кэш на 2 минуты).
/// </summary>
internal sealed class LogligForecastService(
    ISettingsService settings,
    IJobRunStore jobRuns,
    IResultsAutoService resultsAuto,
    ILogligPaceStatsReader paceStats,
    IStartListScheduleService startLists,
    TimeProvider? time = null,
    ILogligNightQueue? nightQueue = null) : ILogligForecastService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<LogligForecast> GetAsync(bool refresh = false, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var stats = await paceStats.GetAsync(refresh, ct);
        var costs = stats.JobCosts ?? [];
        var lastSuccess = (await jobRuns.ListStatesAsync(ct)).ToDictionary(s => s.Name, s => s.LastSuccessAt);
        var port2053 = settings.GetValue(OutboundPaceRules.Loglig2053JobsKey, OutboundPaceRules.DefaultLoglig2053Enabled);
        var gentle = LogligLevels.GentlePulls;

        var rows = new List<LogligForecastRow>();
        foreach (var name in LogligForecastRules.LogligJobs)
        {
            var def = JobNames.All.First(d => d.Name == name);
            var cost = LogligForecastRules.CostOf(costs, name);
            var last = lastSuccess.GetValueOrDefault(name);
            var enabled = def.IsEnabled(settings);

            if (name == JobNames.ResultsAuto)
            {
                rows.Add(await ResultsAutoRowAsync(def, enabled, last, now, cost, port2053, ct));
                continue;
            }

            // Ночь :2053 (этап 2б): min(остаток видов ночи, работа в очереди) — расчёт, не замер; уровень 1 — только постановка.
            if (name == JobNames.LogligRowsNight && nightQueue is not null && !LogligLevels.Skips(name, settings))
            {
                rows.Add(await NightRowAsync(enabled, cost, port2053, ct));
                continue;
            }
            // Службы карточек по уровню (этап 2б, LogligLevels.Skips); start-list — по слотам на всех уровнях (loglig-week-budget-plan §8).
            if (LogligLevels.Skips(name, settings))
            {
                rows.Add(LogligForecastRules.Row(name, false, 0, 0, cost, port2053, $"не запускается: {LogligLevels.SkipText(name)}"));
                continue;
            }
            if (gentle && name == JobNames.StartList)
            {
                rows.Add(await StartListLevel1RowAsync(enabled, now, cost, port2053, ct));
                continue;
            }

            var runs = enabled ? LogligForecastRules.RunTimes(now, last, def.Interval(settings)).Count : 0;
            // Режим start-list (09.12.2026): в One SL заход — программа и лист за каждый день, без обхода заплывов.
            var note = name == JobNames.StartList
                ? $"режим {StartListModes.Label(StartListModes.Parse(settings.Get(StartListModes.SettingKey)?.Value))}" +
                  (StartListModes.Parse(settings.Get(StartListModes.SettingKey)?.Value) == StartListModes.Sheet
                      ? " — заход 2–4 запроса на старт; замер за 7 дней мог быть в Full SL и завышает"
                      : string.Empty)
                : null;
            rows.Add(LogligForecastRules.Row(name, enabled, runs, runs, cost, port2053, note));
        }

        return new LogligForecast(now, now + LogligForecastRules.Horizon, port2053, stats.Connection, rows);
    }

    private async Task<LogligForecastRow> ResultsAutoRowAsync(JobDefinition def, bool enabled, DateTime? last,
        DateTime now, LogligPaceJobCost? cost, bool port2053, CancellationToken ct)
    {
        var mode = ResultsAutoModes.Parse(settings.Get(ResultsAutoModes.SettingKey)?.Value);
        if (!enabled || mode == ResultsAutoModes.Off)
            return LogligForecastRules.Row(def.Name, false, 0, 0, cost, port2053,
                enabled ? "режим off (ResultsAutoMode)" : null);

        var fromHour = ResultsAutoTickWindow.FromHour(settings);
        var gentle = LogligLevels.GentlePulls;
        var slots = ResultsAutoLevelRules.Slots(settings);
        var runTimes = gentle
            ? LogligForecastRules.ResultsAutoLevel1RunTimes(now, slots, ResultsAutoLevelRules.RowsPerSlot(settings))
            : LogligForecastRules.RunTimes(now, last, def.Interval(settings), at => ResultsAutoTickWindow.NextOpenUtc(at, fromHour));
        var candidates = await resultsAuto.ListCandidatesAsync(ct);
        var withData = LogligForecastRules.ResultsAutoPulls(candidates, runTimes, dataAvailable: true);
        var noData = LogligForecastRules.ResultsAutoPulls(candidates, runTimes, dataAvailable: false);
        var scope = gentle ? ResultsAutoScopes.Protocol : ResultsAutoScopes.Parse(settings.Get(ResultsAutoScopes.SettingKey)?.Value);
        return LogligForecastRules.Row(def.Name, true, withData, noData, cost, port2053,
            (gentle
                ? $"слоты {LocalHourSlots.Human(slots)}, заходов — {runTimes.Count}; режим One PDF принудительно; "
                : $"режим {ResultsAutoScopes.Label(scope)}; заходов в окне с {fromHour}:00 — {runTimes.Count}; ") +
            $"строк возьмёт: {withData} / {noData}; " +
            (scope == ResultsAutoScopes.Full
                ? "шаги после импорта (промежуточные, игроки, пол) в числе запросов за заход не учтены"
                : "шаги после импорта не идут"));
    }

    /// <summary>start-list уровня 1: по стартам окна и слотам их полос, проверка — SL за даты федерации (§6.3).</summary>
    private async Task<LogligForecastRow> NightRowAsync(bool enabled, LogligPaceJobCost? cost, bool port2053, CancellationToken ct)
    {
        if (!enabled) return LogligForecastRules.Row(JobNames.LogligRowsNight, false, 0, 0, cost, port2053);
        var counts = await nightQueue!.CountsAsync(ct);
        var level = LogligLevels.Current(settings);
        var requests = port2053
            ? LogligForecastRules.NightRequests(level, Loglig2053Table.From(settings), Loglig2053BudgetRules.CapFor(level, settings), counts)
            : 0;
        var req = new LogligForecastRequests(requests, requests);
        var where = cost?.Role switch { "prod" => "прод", "prodadmin" => "ProdAdmin", null => "", var r => r };
        return new LogligForecastRow(JobNames.LogligRowsNight, where, true, 1, 1, req, req,
            $"ночь 01–06: min(остаток видов ночи, работа в очереди {LogligForecastRules.NightWork(counts)}) — расчёт, не замер" +
            (port2053 ? "" : "; к :2053 не ходит — выключено (Loglig2053JobsEnabled)"));
    }

    private async Task<LogligForecastRow> StartListLevel1RowAsync(
        bool enabled, DateTime now, LogligPaceJobCost? cost, bool port2053, CancellationToken ct)
    {
        if (!enabled) return LogligForecastRules.Row(JobNames.StartList, false, 0, 0, cost, port2053);
        var options = StartListSweepOptions.From(settings);
        var daysAhead = settings.GetValue(JobNames.StartListDaysAheadKey, 14);
        var plan = await startLists.GetPlanAsync(daysAhead, options, ct);
        var (runs, requests) = LogligForecastRules.StartListLevel1(
            plan.Rows.Where(r => r.Verdict != "waitingLogligId")
                .Select(r => (r.DateStart, r.RequestsPerCheck, r.Verdict == "started")),
            now, options, daysAhead);
        var req = port2053 ? new LogligForecastRequests(requests, requests) : new LogligForecastRequests(0, 0);
        var where = cost?.Role switch { "prod" => "прод", "prodadmin" => "ProdAdmin", null => "", var r => r };
        return new LogligForecastRow(JobNames.StartList, where, true, runs, runs, req, req,
            $"только SL за даты федерации, слоты по стартам окна {options.Window(daysAhead)} дн. — расчёт, не замер" +
            (port2053 ? "" : "; к :2053 не ходит — выключено (Loglig2053JobsEnabled)"));
    }
}
