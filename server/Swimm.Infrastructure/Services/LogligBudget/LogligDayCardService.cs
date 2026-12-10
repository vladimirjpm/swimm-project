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
        return LogligDayCardRules.Build(new LogligDayCardInput(
            now.UtcDateTime, level, Loglig2053BudgetRules.CapFor(level, settings),
            process.Name, LogligDayCardRules.PullProcessFor(process),
            settings.GetValue(OutboundPaceRules.Loglig2053JobsKey, OutboundPaceRules.DefaultLoglig2053Enabled),
            forecast, counts, blocks, since));
    }
}
