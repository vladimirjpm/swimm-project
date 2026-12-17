using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.BackgroundServices;

/// <summary>
/// Проба темпа loglig.com:2053 (задача <c>loglig-2053-probe</c>, решение Влада 16.12.2026): раз в
/// <c>Loglig2053ProbeIntervalHours</c> (умолчание 3 ч) один GET корня :2053 через <see cref="ILoglig2053ProbeService"/>,
/// исход — в журнал прогона (итог строкой + JSON <see cref="Loglig2053ProbeOutcome"/>). Выключена по умолчанию
/// (<c>Loglig2053ProbeEnabled</c>). От выключателей :2053 и уровня не зависит — в этом её смысл.
/// ПРОД-РАСПИСАНИЕ: регистрируется там же, где забор (<c>HostingMode.DiscoveryScheduleEnabled</c>) — мерить надо адрес прода.
/// Любой исход пробы (и 429, и «закрыто», и сбой сети) — успешный прогон: следующий через интервал, а не через час.
/// После 429 до срока «закрыт до» проба запросов не шлёт (исход <c>blocked</c>) — правило Влада 17.12.2026 «при 429 не
/// делаешь больше запросов»; учащённого шага после 429 (замер блока) больше нет.
/// </summary>
public sealed class Loglig2053ProbeBackgroundService(
    IServiceScopeFactory scopeFactory,
    ILogger<Loglig2053ProbeBackgroundService> logger) : BackgroundService
{
    /// <summary>Как часто смотрим, пора ли (шаг пробы — часы): как у остальных задач, опоздание не больше 15 минут.</summary>
    private static readonly TimeSpan IdleCheck = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                var job = JobNames.Get(JobNames.Loglig2053Probe);
                if (job.IsEnabled(settings))
                {
                    await ScheduledJob.RunIfDueAsync(scopeFactory, job.Name, job.Interval(settings), async ct =>
                    {
                        var outcome = await scope.ServiceProvider.GetRequiredService<ILoglig2053ProbeService>().RunAsync(ct);
                        return new JobRunOutcome(JobRunSummaries.Loglig2053Probe(outcome), Loglig2053ProbeRules.Serialize(outcome));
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
                logger.LogWarning(ex, "Проба :2053 (фон): тик не удался");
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
