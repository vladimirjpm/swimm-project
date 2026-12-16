using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// <see cref="ILogligDayForecastService"/>: собирает вход <see cref="LogligDayForecastRules"/> только из базы — старты окна
/// и их журнал заборов (<see cref="IStartListScheduleService.GetPlanAsync"/>), строки «Входящих» глазами results-auto
/// (<see cref="IResultsAutoService.ListCandidatesAsync"/>), сохранённые регламенты, последний заход results-auto и
/// настройки (тумблеры служб, выключатель :2053 для фона, слоты). Телеметрию не читает. Кэш — 5 минут в памяти
/// процесса; исключение не кэшируется и уходит вызывающему.
/// </summary>
public sealed class LogligDayForecastService(
    ISettingsService settings,
    IStartListScheduleService startLists,
    IResultsAutoService resultsAuto,
    IJobRunStore jobRuns,
    ILogligSplitProbeService probe,
    SwimmDbContext db,
    IMemoryCache cache,
    TimeProvider? time = null) : ILogligDayForecastService
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<LogligDaysForecast> GetDaysAsync(int days, CancellationToken ct = default)
    {
        days = Math.Clamp(days, 1, 31);
        var key = $"loglig-day-forecast:{days}";
        if (cache.TryGetValue(key, out LogligDaysForecast? cached) && cached is not null) return cached;

        var now = _time.GetUtcNow().UtcDateTime;
        var forecast = LogligDayForecastRules.Days(await LoadInputAsync(days, ct), now, days);
        cache.Set(key, forecast, CacheFor);
        return forecast;
    }

    private async Task<LogligDayForecastInput> LoadInputAsync(int days, CancellationToken ct)
    {
        var options = StartListSweepOptions.From(settings);
        var daysAhead = settings.GetValue(JobNames.StartListDaysAheadKey, 14);
        // Фону :2053 закрыт — заборы в сеть не уходят, обязательных нет.
        // Фону :2053 закрыт выключателем или «только пробе» (Loglig2053ProbeOnly) — то же правило, что у обработчика.
        var port2053 = OutboundPaceRules.Loglig2053ClosedBy(settings, JobNames.StartList, purpose: null) is null;
        var mode = ResultsAutoModes.Parse(settings.Get(ResultsAutoModes.SettingKey)?.Value);
        var startListOn = port2053 && JobNames.Get(JobNames.StartList).IsEnabled(settings);
        var resultsOn = port2053 && mode != ResultsAutoModes.Off && JobNames.Get(JobNames.ResultsAuto).IsEnabled(settings);

        IReadOnlyList<LogligDayForecastStart> starts = [];
        if (startListOn)
        {
            // Старты, которые войдут в окно слотов за эти дни: до (days − 1) + окно уровня.
            var fetchWindow = days - 1 + options.Window(daysAhead);
            var plan = await startLists.GetPlanAsync(fetchWindow, options, ct);
            starts = plan.Rows
                .Select(r => new LogligDayForecastStart(r.DateStart, r.RequestsPerCheck, r.Verdict == "started", r.LastPullAt))
                .ToList();
        }

        IReadOnlyList<LogligDayForecastRow> rows = [];
        DateTime? lastAttempt = null;
        if (resultsOn)
        {
            var candidates = await resultsAuto.ListCandidatesAsync(ct);
            var orgCompIds = await db.DiscoveredCompetitions.AsNoTracking()
                .Select(d => new { d.Id, d.OrgCompId })
                .ToDictionaryAsync(d => d.Id, d => d.OrgCompId, ct);
            var stored = (await db.CompetitionMeetInfos.AsNoTracking()
                    .Where(m => m.RegulationAnalysisJson != null && m.RegulationAnalysisJson != "")
                    .Select(m => m.OrgCompId)
                    .ToListAsync(ct))
                .ToHashSet();
            rows = candidates
                .Select(c => new LogligDayForecastRow(c,
                    orgCompIds.TryGetValue(c.Id, out var org) && stored.Contains(org)))
                .ToList();
            lastAttempt = (await jobRuns.GetAsync(JobNames.ResultsAuto, ct)).LastAttemptAt;
        }

        // Проба (этап 2а): ждущих считаем только если она пойдёт — уровень 2+ и results-auto включена.
        var level = LogligLevels.Current(settings);
        var probePending = resultsOn && level >= LogligLevels.Level2
            ? await probe.PendingCountAsync(_time.GetUtcNow().UtcDateTime, ct) : 0;

        return new LogligDayForecastInput(options, daysAhead, startListOn, starts,
            resultsOn, mode == ResultsAutoModes.Import,
            ResultsAutoLevelRules.Slots(settings), ResultsAutoLevelRules.RowsPerSlot(settings), lastAttempt, rows,
            level, probePending, Loglig2053Table.From(settings).Quota(Loglig2053Rows.Probe, level));
    }
}
