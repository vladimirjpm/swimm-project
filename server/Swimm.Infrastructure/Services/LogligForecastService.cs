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
    TimeProvider? time = null) : ILogligForecastService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<LogligForecast> GetAsync(bool refresh = false, CancellationToken ct = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var stats = await paceStats.GetAsync(refresh, ct);
        var costs = stats.JobCosts ?? [];
        var lastSuccess = (await jobRuns.ListStatesAsync(ct)).ToDictionary(s => s.Name, s => s.LastSuccessAt);
        var port2053 = settings.GetValue(OutboundPaceRules.Loglig2053JobsKey, OutboundPaceRules.DefaultLoglig2053Enabled);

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

            var runs = enabled ? LogligForecastRules.RunTimes(now, last, def.Interval(settings)).Count : 0;
            // Режим start-list (09.12.2026): в Just SL заход — программа и лист за каждый день, без обхода заплывов.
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
        var runTimes = LogligForecastRules.RunTimes(now, last, def.Interval(settings),
            at => ResultsAutoTickWindow.NextOpenUtc(at, fromHour));
        var candidates = await resultsAuto.ListCandidatesAsync(ct);
        var withData = LogligForecastRules.ResultsAutoPulls(candidates, runTimes, dataAvailable: true);
        var noData = LogligForecastRules.ResultsAutoPulls(candidates, runTimes, dataAvailable: false);
        var scope = ResultsAutoScopes.Parse(settings.Get(ResultsAutoScopes.SettingKey)?.Value);
        return LogligForecastRules.Row(def.Name, true, withData, noData, cost, port2053,
            $"режим {ResultsAutoScopes.Label(scope)}; заходов в окне с {fromHour}:00 — {runTimes.Count}, строк возьмёт: {withData} / {noData}; " +
            (scope == ResultsAutoScopes.Full
                ? "шаги после импорта (промежуточные, игроки, пол) в числе запросов за заход не учтены"
                : "шаги после импорта не идут"));
    }
}
