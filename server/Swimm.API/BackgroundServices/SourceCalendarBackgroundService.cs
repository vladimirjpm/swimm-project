using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.BackgroundServices;

/// <summary>
/// Календарь swim4you (задача <c>source-calendar</c>, решение Влада 22.12.2026): раз в <c>SourceCalendarIntervalHours</c>
/// (умолчание 24 ч) — <see cref="ISourceCalendarService.RunAsync"/>. Отдельная служба, а не проход
/// <see cref="SourceDocsBackgroundService"/>: своя заявка и история, сбой или долгий прогон одной не держит другую.
/// Идёт там же, где документы (<c>HostingMode.SourceDocsScheduleEnabled</c>).
/// </summary>
public sealed class SourceCalendarBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<SourceCalendarBackgroundService> logger) : BackgroundService
{
    /// <summary>Как часто смотрим, пора ли: как у остальных задач.</summary>
    private static readonly TimeSpan IdleCheck = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                var job = JobNames.Get(JobNames.SourceCalendar);
                if (job.IsEnabled(settings))
                {
                    await ScheduledJob.RunIfDueAsync(scopeFactory, job.Name, job.Interval(settings), async ct =>
                    {
                        var report = await scope.ServiceProvider.GetRequiredService<ISourceCalendarService>().RunAsync(dryRun: false, ct);
                        var summary = JobRunSummaries.SourceCalendar(report);
                        logger.LogInformation("Календарь источника (фон): {Summary}", summary);
                        return summary;
                    }, logger, stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                // приложение останавливается
            }
            catch (Exception ex)
            {
                // Сюда — только сбой журнала/настроек (база лежит): ошибки прогона ловит ScheduledJob.
                logger.LogWarning(ex, "Календарь источника (фон): тик не удался");
            }

            try
            {
                await Task.Delay(IdleCheck, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break; // остановка сервиса — штатный выход
            }
        }
    }
}
