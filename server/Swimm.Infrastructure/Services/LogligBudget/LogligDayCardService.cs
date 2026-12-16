using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// <see cref="ILogligDayCardService"/>: читает счётчик и «закрыто до» из базы, прогноз — у
/// <see cref="ILogligDayForecastService"/> (кэш 5 минут), уровень и потолок — из настроек; раскладку и цвет считает
/// <see cref="LogligDayCardRules"/>. Сбой прогноза не роняет карточку: она отдаётся с пометкой «прогноз не посчитался».
/// </summary>
public sealed class LogligDayCardService(
    SwimmDbContext db,
    ISettingsService settings,
    ILogligDayForecastService forecasts,
    Loglig2053Process process,
    ILogger<LogligDayCardService> logger,
    TimeProvider? time = null) : ILogligDayCardService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<LogligDayCard> GetAsync(CancellationToken ct = default)
    {
        var now = _time.GetUtcNow();
        var today = Loglig2053BudgetRules.Day(now);
        var from = today.AddDays(-LogligDayCardRules.PastDays);

        var counts = await db.Loglig2053Counts.AsNoTracking()
            .Where(c => c.Day >= from && c.Day <= today)
            .Select(c => new LogligDayCardCount(
                c.Day, c.Process, c.Kind, c.Level, c.Requests, c.Refused429, c.CapRefused, c.Cap, c.UpdatedAt))
            .ToListAsync(ct);
        var since = await db.Loglig2053Counts.AsNoTracking().MinAsync(c => (DateOnly?)c.Day, ct);
        var blocks = await db.Loglig2053Blocks.AsNoTracking()
            .Select(b => new LogligDayCardBlock(b.Process, b.Until))
            .ToListAsync(ct);

        LogligDaysForecast? forecast = null;
        try
        {
            forecast = await forecasts.GetDaysAsync(LogligDayCardRules.FutureDays + 1, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Карточка loglig: прогноз обязательных запросов не посчитался");
        }

        var level = LogligLevels.Current(settings);
        var card = LogligDayCardRules.Build(new LogligDayCardInput(
            now.UtcDateTime, level, Loglig2053BudgetRules.CapFor(level, settings),
            process.Name, LogligDayCardRules.PullProcessFor(process),
            // «Выключен для фона» — и выключателем, и «только пробе» (Loglig2053ProbeOnly).
            OutboundPaceRules.Loglig2053ClosedBy(settings, JobNames.StartList, purpose: null) is null,
            forecast, counts, blocks, since));
        return card with { Probe = await ProbeAsync(now.UtcDateTime, ct) };
    }

    /// <summary>
    /// Раздел «Проба :2053»: журнал задачи loglig-2053-probe (до <see cref="JobRunLog.KeepPerJob"/> прогонов) и её
    /// «последний запуск». Сбой чтения — раздела нет, карточка остаётся.
    /// </summary>
    private async Task<Loglig2053ProbeCard?> ProbeAsync(DateTime nowUtc, CancellationToken ct)
    {
        try
        {
            var runs = await db.JobRunLog.AsNoTracking()
                .Where(r => r.Name == JobNames.Loglig2053Probe)
                .OrderByDescending(r => r.StartedAt)
                .Take(JobRunLog.KeepPerJob)
                .Select(r => new Loglig2053ProbeRun(r.StartedAt, r.Success, r.Summary, r.Error, r.Details))
                .ToListAsync(ct);
            var state = await db.JobRuns.AsNoTracking()
                .Where(r => r.Name == JobNames.Loglig2053Probe)
                .Select(r => new { r.LastAttemptAt, r.LastSuccessAt })
                .FirstOrDefaultAsync(ct);
            var job = JobNames.Get(JobNames.Loglig2053Probe);
            return Loglig2053ProbeRules.Card(job.IsEnabled(settings), (int)job.Interval(settings).TotalHours,
                state?.LastAttemptAt, state?.LastSuccessAt, runs, nowUtc,
                settings.GetValue(OutboundPaceRules.Loglig2053ProbeOnlyKey, OutboundPaceRules.DefaultLoglig2053ProbeOnly),
                Loglig2053ProbeUserAgent.Current(settings));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Карточка loglig: журнал пробы :2053 не прочитан");
            return null;
        }
    }
}
