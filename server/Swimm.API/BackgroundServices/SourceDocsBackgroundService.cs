using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.BackgroundServices;

/// <summary>
/// Документы внешних источников (задача <c>source-docs</c>, docs/plans/data-sources-plan.md §5, решение Влада
/// 20.12.2026): раз в <c>SourceDocsIntervalHours</c> (умолчание 24 ч) — <see cref="ISourceDocsService.RunAsync"/>:
/// список источника в журнал и скачивание ждущих итоговых протоколов в папку Azure. Выключена по умолчанию
/// (<c>SourceDocsEnabled</c>). Идёт на проде (<c>SourceDocsOnProd:Enabled</c>), иначе в ProdAdmin —
/// <c>HostingMode.SourceDocsScheduleEnabled</c>. Будущие старты заносит <see cref="SourceCalendarBackgroundService"/>.
/// Сбой отдельного файла — строка <c>failed</c> в журнале документов, прогон успешен; упавший список источника —
/// неудачный прогон, повтор через час (<see cref="JobSchedule.RetryAfterFailure"/>).
/// </summary>
public sealed class SourceDocsBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<SourceDocsBackgroundService> logger) : BackgroundService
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
                var job = JobNames.Get(JobNames.SourceDocs);
                if (job.IsEnabled(settings))
                {
                    await ScheduledJob.RunIfDueAsync(scopeFactory, job.Name, job.Interval(settings), async ct =>
                    {
                        var report = await scope.ServiceProvider.GetRequiredService<ISourceDocsService>().RunAsync(dryRun: false, ct);
                        var summary = JobRunSummaries.SourceDocs(report);
                        logger.LogInformation("Документы источников (фон): {Summary}", summary);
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
                logger.LogWarning(ex, "Документы источников (фон): тик не удался");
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
