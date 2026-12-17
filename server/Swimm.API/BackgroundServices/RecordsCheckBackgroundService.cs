using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.BackgroundServices;

/// <summary>
/// Проверка источников справочника рекордов по расписанию (docs/plans/records-freshness-plan.md
/// §4): раз в RecordsCheckIntervalHours делает ровно то, что кнопка «🔎 Проверить все источники»
/// на /Admin/Import, — <see cref="IRecordSourceCheckService.CheckAllAsync"/>: скачать каждый
/// источник, построить dry-run дифф, записать строку в <c>Sys_RecordSourceChecks</c>.
///
/// Apply НЕ делает: применяет человек на /Admin/Import, джоб только освежает «проверено» и
/// «ждёт Apply» на дашборде. Упавший источник — строка <c>failed</c> в его журнале, а не упавший
/// прогон: остальные источники проверены, дашборд подсветит упавший сам.
///
/// Хвост прогона — проба ожидающих стран (<see cref="IRecordsWaitingProbe"/>, 11.12.2026):
/// только когда есть национальные рекорды медленнее мирового своего же пловца. Её итог — в
/// подробностях прогона (<c>Sys_JobRunLog.Details</c>), оттуда его читает дашборд; сбой пробы
/// прогон не роняет — источники уже проверены. Нашла новую обновлённую строку — ставит в очередь
/// прогон всех стран (<see cref="RecordsWaitingAutoRun"/>, 17.12.2026); Apply остаётся человеку.
///
/// Управляется RecordsCheckEnabled / RecordsCheckIntervalHours (Admin/Settings, читаются каждый
/// тик); работает только при включённых фоновых расписаниях (ProdAdmin) — как loglig-verify.
/// </summary>
public sealed class RecordsCheckBackgroundService : BackgroundService
{
    /// <summary>Как часто перечитываем настройки/проверяем, не пора ли бежать.</summary>
    private static readonly TimeSpan IdleCheck = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RecordsCheckBackgroundService> _logger;

    public RecordsCheckBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<RecordsCheckBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();

                var job = JobNames.Get(JobNames.RecordsCheck);
                if (job.IsEnabled(settings))
                {
                    await ScheduledJob.RunIfDueAsync(_scopeFactory, JobNames.RecordsCheck, job.Interval(settings), async ct =>
                    {
                        var checks = scope.ServiceProvider.GetRequiredService<IRecordSourceCheckService>();
                        // Упавшие источники — ещё раз через минуту (RecordsCheckRun).
                        var results = await RecordsCheckRun.RunAsync(checks, RecordsCheckRun.RetryDelay, ct);
                        var summary = JobRunSummaries.RecordsCheck(results);

                        // Проба ожидающих — после источников и не чаще раза за заход.
                        var probe = await scope.ServiceProvider.GetRequiredService<IRecordsWaitingProbe>().RunAsync(ct);
                        if (RecordsWaitingStatus.ProbeSummary(probe) is { } tail) summary += " · " + tail;

                        // Проба нашла новую обновлённую строку — полный прогон ставим сами (17.12.2026).
                        // Прошлая проба читается до записи этого прогона, то есть это именно прошлая.
                        if (probe.Result is not null && settings.GetValue(RecordsWaitingAutoRun.SettingKey, true))
                        {
                            var jobRuns = scope.ServiceProvider.GetRequiredService<IJobRunStore>();
                            var previous = RecordsWaitingProbeDetails.Parse(
                                (await jobRuns.GetLatestWithDetailsAsync(JobNames.RecordsCheck, ct))?.Details);
                            if (RecordsWaitingAutoRun.ShouldRun(previous, probe.Result))
                            {
                                scope.ServiceProvider.GetRequiredService<IRecordCountryRunQueue>().Enqueue(null);
                                summary += " · " + RecordsWaitingAutoRun.StartedSummary;
                            }
                        }

                        _logger.LogInformation("Records check (фон): {Summary}", summary);
                        return new JobRunOutcome(summary, RecordsWaitingProbeDetails.Serialize(probe.Result));
                    }, _logger, stoppingToken);
                }
            }
            catch (OperationCanceledException)
            {
                // приложение останавливается
            }
            catch (Exception ex)
            {
                // Сюда — только сбой журнала/настроек (база лежит): ошибки проверки ловит ScheduledJob.
                _logger.LogWarning(ex, "Records check (фон): тик не удался");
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
