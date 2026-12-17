using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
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
/// прогон не роняет — источники уже проверены.
///
/// У службы ДВЕ части, и идут они не обязательно в одном процессе (<see cref="RecordsCheckHosting"/>):
/// <list type="bullet">
/// <item>расписание (проверка + проба) — там, где точка запуска: прод под
///   <c>RecordsCheckOnProd:Enabled</c>, иначе ProdAdmin (<c>HostingMode.RecordsCheckScheduleEnabled</c>);</item>
/// <item>автопрогон всех стран (<see cref="RecordsWaitingAutoRun"/>, 17.12.2026) — только там, где
///   живёт очередь прогона, то есть в ProdAdmin: читает отметку «новая находка» последней пробы
///   из журнала и ставит прогон, если полного после неё не было. Apply остаётся человеку.</item>
/// </list>
///
/// Управляется RecordsCheckEnabled / RecordsCheckIntervalHours (Admin/Settings, читаются каждый тик).
/// </summary>
public sealed class RecordsCheckBackgroundService : BackgroundService
{
    /// <summary>Как часто перечитываем настройки/проверяем, не пора ли бежать.</summary>
    private static readonly TimeSpan IdleCheck = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RecordsCheckHosting _hosting;
    private readonly ILogger<RecordsCheckBackgroundService> _logger;

    /// <summary>Отметка находки, по которой этот процесс уже ставил прогон (второй раз не ставим).</summary>
    private DateTime? _autoRunHandled;

    public RecordsCheckBackgroundService(
        IServiceScopeFactory scopeFactory,
        RecordsCheckHosting hosting,
        ILogger<RecordsCheckBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _hosting = hosting;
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
                if (_hosting.RunsSchedule && job.IsEnabled(settings))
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

                        // Отметка «новая находка» (17.12.2026): по ней ProdAdmin ставит прогон всех стран.
                        // Прошлая проба читается до записи этого прогона, то есть это именно прошлая.
                        var result = probe.Result;
                        if (result is not null)
                        {
                            var jobRuns = scope.ServiceProvider.GetRequiredService<IJobRunStore>();
                            var previous = RecordsWaitingProbeDetails.Parse(
                                (await jobRuns.GetLatestWithDetailsAsync(JobNames.RecordsCheck, ct))?.Details);
                            result = result with { FreshAt = RecordsWaitingAutoRun.FreshAt(previous, result) };
                            if (result.FreshAt == result.CheckedAt) summary += " · " + RecordsWaitingAutoRun.FreshSummary;
                        }

                        _logger.LogInformation("Records check (фон): {Summary}", summary);
                        return new JobRunOutcome(summary, RecordsWaitingProbeDetails.Serialize(result));
                    }, _logger, stoppingToken);
                }

                if (_hosting.RunsCountryRuns && settings.GetValue(RecordsWaitingAutoRun.SettingKey, true))
                    await AutoRunCountriesAsync(scope.ServiceProvider, stoppingToken);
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

    /// <summary>
    /// Поставить прогон всех стран, если последняя проба (чья бы она ни была — прода или своя)
    /// несёт отметку новой находки, а полного прогона после неё не было. Дёшево: журнал читается
    /// раз в тик, живые ожидающие — только когда отметка уже подходит.
    /// </summary>
    private async Task AutoRunCountriesAsync(IServiceProvider services, CancellationToken ct)
    {
        var queue = services.GetRequiredService<IRecordCountryRunQueue>();
        if (queue.Snapshot().Any(r => r.State is RecordCountryRunState.Queued or RecordCountryRunState.Running))
            return;

        var probe = RecordsWaitingProbeDetails.Parse(
            (await services.GetRequiredService<IJobRunStore>().GetLatestWithDetailsAsync(JobNames.RecordsCheck, ct))?.Details);
        if (probe?.FreshAt is not { } fresh || fresh == _autoRunHandled) return;

        var lastFullRun = (await services.GetRequiredService<IRecordSourceCheckService>().GetFreshnessAsync(ct))
            .FirstOrDefault(f => f.Source == RecordSources.WorldRecordsCountries)?.LastAttemptAt;
        if (!RecordsWaitingAutoRun.ShouldRun(probe, lastFullRun, _autoRunHandled)) return;

        // Находку могли уже применить (прогон подмножеством + Apply) — тогда живой статус не «можно брать».
        var waiting = await services.GetRequiredService<ICountryRecordsBehindWorldQuery>().ListWaitingAsync(ct);
        if (RecordsWaitingStatus.Evaluate(waiting, probe).State != RecordsWaitingStates.Ready) return;

        _autoRunHandled = fresh;
        var runId = queue.Enqueue(null);
        _logger.LogInformation(
            "Records check (фон): проба от {Fresh:u} нашла новые национальные рекорды — поставлен прогон всех стран {RunId}",
            fresh, runId);
    }
}
