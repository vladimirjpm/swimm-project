using System.Collections.Concurrent;
using Swimm.API.Services;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;

namespace Swimm.API.BackgroundServices;

/// <summary>
/// Обрабатывает очередь задач импорта JSON в фоне.
/// Singleton-lifetime через IHostedService; для IImportService (scoped) создаём scope вручную.
///
/// Две последовательные петли:
/// <list type="bullet">
/// <item>импорт — задача за задачей: импорт, статус «imported» строке входящих, проба клубного
///   зачёта (один запрос);</item>
/// <item>доклейка промежуточных — она ходит на loglig по запросу на дисциплину. Своя очередь с ОДНИМ
///   читателем: на loglig всегда идёт один старт за раз (пачка до 30 — не шквал запросов), а
///   следующий импорт пачки её не ждёт.</item>
/// </list>
/// Страницы дисциплин loglig (<c>AthleticsDisciplineResults</c>) импорт из админки НЕ обходит
/// (решение Влада 08.12.2026, prod-auto-pull-plan, «Страницы заплывов после импорта»): loglig-id по
/// имени (<see cref="ILogligStampService"/>) после импорта не идёт вовсе — привязку делает Р132 в шаге
/// игроков; игроков по строкам (Р122) и пол с карточек (Р125) прод добирает ночью
/// (<see cref="JobNames.LogligRowsNight"/>). Админка — это ProdAdmin на домашнем адресе Влада, а
/// loglig с 03.12 отвечает 429 на частые запросы.
///
/// Все пост-шаги — только после импорта, который что-то записал (<see cref="ImportPostStepRules"/>):
/// отказ («Дубль», Р119, откат) их не запускает. Сбой пост-шага итог импорта не меняет.
/// </summary>
public sealed class ImportBackgroundService : BackgroundService
{
    private readonly ImportJobQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ImportBackgroundService> _logger;

    /// <summary>Доклейка промежуточных после импорта задачи <paramref name="JobId"/>.</summary>
    /// <param name="DayId">Р124: день-сосед — доклейка только по нему и по <paramref name="LogligId"/> (номер соседа, а не записи федерации).</param>
    internal sealed record LogligStep(Guid JobId, int OrgCompId, int? DayId = null, int? LogligId = null);

    private readonly ConcurrentQueue<LogligStep> _logligSteps = new();
    private readonly SemaphoreSlim _stepSignal = new(0);

    public ImportBackgroundService(
        IImportJobQueue queue,
        IServiceScopeFactory scopeFactory,
        ILogger<ImportBackgroundService> logger)
    {
        // IImportJobQueue зарегистрирован как ImportJobQueue (singleton); кастуем безопасно.
        _queue = (ImportJobQueue)queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunImportsAsync(stoppingToken), RunLogligStepsAsync(stoppingToken));

    private async Task RunImportsAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var (jobId, data, fileName, categoryKeys, eventOptions, discoveredId, orgCompId) in _queue.ConsumeAsync(stoppingToken))
            {
                _queue.SetRunning(jobId);
                _logger.LogInformation("Import job {JobId} started: {FileName}", jobId, fileName);

                ImportResult result;
                LogligStep? logligStep;
                int? siblingOrgCompId = null;
                await using var scope = _scopeFactory.CreateAsyncScope();
                try
                {
                    var importService = scope.ServiceProvider.GetRequiredService<IImportService>();

                    using var stream = new MemoryStream(data, writable: false);
                    result = await importService.ImportAsync(stream, fileName, categoryKeys, eventOptions, orgCompId);

                    // Р124: день-сосед — собрать в событие и аудит ДО Completed: панель по Completed
                    // перезагружается и должна увидеть уже собранное событие.
                    var sibling = eventOptions?.SiblingDay is { } target
                        ? await CompleteSiblingDayAsync(scope.ServiceProvider, jobId, target, result)
                        : null;
                    // День вошёл в событие соседа — флаг клубного зачёта он получит вместе с ним (по compID соседа).
                    if (sibling is { Joined: true }) siblingOrgCompId = eventOptions!.SiblingDay!.OrgCompId;

                    // «Доклейка в очереди» — ДО Completed: страница перезагружается по Completed и
                    // должна уже видеть, что за импортом идёт доклейка (иначе шаг 9 молчит).
                    logligStep = sibling is { CompetitionId: int dayId }
                        ? PlanLogligStep(scope.ServiceProvider, jobId, result, eventOptions!.SiblingDay!.OrgCompId) is { } s
                            ? s with { DayId = dayId, LogligId = eventOptions.SiblingDay.LogligId }
                            : null
                        : PlanLogligStep(scope.ServiceProvider, jobId, result, orgCompId);
                    _queue.SetCompleted(jobId, result);
                    _logger.LogInformation("Import job {JobId} completed: {Created} created, {Errors} errors",
                        jobId, result.Created, result.Errors);
                }
                catch (Exception ex)
                {
                    _queue.SetFailed(jobId, ex.Message);
                    _logger.LogError(ex, "Import job {JobId} failed", jobId);
                    // Р124: день-сосед — аудит «не записан» и снять замок «день затягивается».
                    if (eventOptions?.SiblingDay is { } failedSibling)
                        await SiblingImportFailedAsync(scope.ServiceProvider, jobId, failedSibling, ex.Message);
                    continue;
                }

                // Импорт уже Completed — что бы ни случилось дальше, его итог не меняется.
                try
                {
                    await AfterImportAsync(scope.ServiceProvider, jobId, result, discoveredId, orgCompId, logligStep,
                        stoppingToken, siblingOrgCompId);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Import job {JobId}: пост-шаги сорвались", jobId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Штатная остановка хоста: ReadAllAsync бросает OperationCanceledException при отмене токена.
            // Это не ошибка — просто выходим из цикла.
        }
    }

    private async Task SiblingImportFailedAsync(IServiceProvider sp, Guid jobId, SiblingDayTarget target, string error)
    {
        try
        {
            if (sp.GetService<ICurrentActor>() is HttpCurrentActor actor) actor.BackgroundName = "auto:pull-sibling-day";
            await sp.GetRequiredService<ISiblingDayPullService>().ImportFailedAsync(target, error);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Import job {JobId}: аудит упавшего дня-соседа не записан", jobId);
        }
    }

    /// <summary>
    /// Р124: после импорта дня-соседа — сбор в событие и аудит (<see cref="ISiblingDayPullService.CompleteAsync"/>).
    /// Итог — строкой <see cref="ImportResult.FollowUp"/> (её покажет панель) и в журнал задачи.
    /// Сбой не меняет итог импорта: день записан, собрать его можно руками (--join-days).
    /// </summary>
    private async Task<SiblingDayCompletion?> CompleteSiblingDayAsync(IServiceProvider sp, Guid jobId,
        SiblingDayTarget target, ImportResult result)
    {
        if (sp.GetService<ICurrentActor>() is HttpCurrentActor actor)
            actor.BackgroundName = "auto:pull-sibling-day";
        try
        {
            var done = await sp.GetRequiredService<ISiblingDayPullService>().CompleteAsync(target, result);
            result.FollowUp = done.Message;
            result.FollowUpEventId = done.EventId;
            result.DiagnosticLog.Add("Р124: " + done.Message);
            return done;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Import job {JobId}: день-сосед loglig {LogligId} — сбор в событие сорвался", jobId, target.LogligId);
            result.FollowUp = $"⚠ День записан, но сбор в событие сорвался: {ex.Message}. Соберите руками (--join-days).";
            return null;
        }
    }

    /// <summary>
    /// Пойдёт ли за этим импортом доклейка промежуточных; если да — сразу «в очереди» у задачи.
    /// null — нет: импорт ничего не записал, нет compID или тумблер выключен.
    /// Сбой чтения настроек импорт не роняет — доклейки просто не будет.
    /// </summary>
    private LogligStep? PlanLogligStep(IServiceProvider sp, Guid jobId, ImportResult result, int? orgCompId)
    {
        if (!ImportPostStepRules.Succeeded(result) || orgCompId is not int compId) return null;
        try
        {
            var settings = sp.GetRequiredService<ISettingsService>();
            if (!settings.GetValue(SplitAutoAttachRules.SettingKey, true)) return null;
            // Промежуточные — целиком loglig.com:2053; выключен (решение Влада 09.12.2026) — не ставим вовсе.
            if (!OutboundPaceRules.Loglig2053Allowed(settings))
            {
                _logger.LogInformation("Import job {JobId}: промежуточные compID {OrgCompId} — {Skipped}",
                    jobId, compId, OutboundPaceRules.Loglig2053SkippedText(settings));
                return null;
            }
            _queue.SetSplits(jobId, new ImportSplitsStatus { State = "queued" });
            return new LogligStep(jobId, compId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Import job {JobId}: настройки шагов loglig не прочитаны — шаги пропущены", jobId);
            return null;
        }
    }

    /// <summary>
    /// Есть ли у соревнования ОФИЦИАЛЬНЫЙ клубный зачёт (דירוג מועדונים). Знать это нужно сразу:
    /// без него наши клубные очки не с чем сверять, а с ним расхождение значимо. Сбой проверки
    /// импорт не роняет — флаг просто останется «не проверяли», добирается прогоном
    /// `--probe-club-standings`.
    /// </summary>
    private async Task ProbeClubStandingAsync(IServiceProvider sp, Guid jobId, int compId, CancellationToken stoppingToken)
    {
        try
        {
            // Зачёт читается со страниц loglig.com:2053; выключен (09.12.2026) — флаг останется «не проверяли».
            if (!OutboundPaceRules.Loglig2053Allowed(sp.GetRequiredService<ISettingsService>()))
            {
                _logger.LogInformation("Import job {JobId}: клубный зачёт compID {OrgCompId} — {Skipped}",
                    jobId, compId, OutboundPaceRules.Loglig2053SkippedText(sp.GetRequiredService<ISettingsService>()));
                return;
            }

            var standings = sp.GetRequiredService<IOfficialClubStandingService>();
            var probe = await standings.ProbeAndStampAsync(compId, stoppingToken);
            _logger.LogInformation("Import job {JobId}: клубный зачёт compID {OrgCompId} — {Message}",
                jobId, compId, probe?.Message ?? "проверить не удалось");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Import job {JobId}: не удалось проверить клубный зачёт compID {OrgCompId}", jobId, compId);
        }
    }

    /// <summary>
    /// Быстрые пост-шаги в петле импорта и постановка доклейки промежуточных во вторую очередь.
    /// <paramref name="siblingOrgCompId"/> — Р124: день-сосед, собранный в событие; compID соседа
    /// нужен только проверке клубного зачёта (доклейка идёт по номеру соседа).
    /// </summary>
    internal async Task AfterImportAsync(IServiceProvider sp, Guid jobId, ImportResult result,
        int? discoveredId, int? orgCompId, LogligStep? logligStep, CancellationToken stoppingToken,
        int? siblingOrgCompId = null)
    {
        // Отказ («Дубль», Р119, пустой JSON, откат на ошибках строк) — не импорт: строка входящих
        // не должна стать «✓ имп.», а loglig не должен получить сотню запросов впустую.
        if (!ImportPostStepRules.Succeeded(result))
        {
            _logger.LogInformation("Import job {JobId}: импорт ничего не записал ({Message}) — пост-шаги пропущены",
                jobId, result.Message);
            return;
        }

        if (discoveredId is int id)
        {
            try
            {
                var discovery = sp.GetRequiredService<ICompetitionDiscoveryService>();
                await discovery.SetStatusAsync(id, "imported", stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Import job {JobId}: не удалось проставить статус imported для discovery {DiscoveredId}", jobId, id);
            }
        }

        // Р124: день-сосед идёт без compID (штамп у лежащего дня), его шаги loglig — по дню и номеру соседа.
        if (orgCompId is not int compId)
        {
            // Флаг зачёта — свойство соревнования: проверка по compID соседа штампует все дни его
            // события, и новый тоже. Без этого день-сосед навсегда оставался «не проверяли»
            // (1899, 1901, 1911 — 30.11.2026).
            if (siblingOrgCompId is int siblingCompId)
                await ProbeClubStandingAsync(sp, jobId, siblingCompId, stoppingToken);

            if (logligStep is { DayId: not null })
            {
                _logligSteps.Enqueue(logligStep);
                _stepSignal.Release();
            }
            return;
        }

        // Шаги ниже знают соревнование по compID: файл с /Admin/Import (без compID) их не получает.

        await ProbeClubStandingAsync(sp, jobId, compId, stoppingToken);

        if (logligStep is not null)
        {
            _logligSteps.Enqueue(logligStep);
            _stepSignal.Release();
        }
    }

    private async Task RunLogligStepsAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                stoppingToken.ThrowIfCancellationRequested();
                if (_logligSteps.TryDequeue(out var step))
                {
                    await GuardedAsync(step, async () =>
                    {
                        // Свой scope (свой DbContext): сорвавшаяся посреди записи доклейка не должна
                        // оставить следующей трекер с недописанными изменениями.
                        await using var scope = _scopeFactory.CreateAsyncScope();
                        await AttachSplitsAsync(scope.ServiceProvider, step, stoppingToken);
                    }, stoppingToken);
                    continue;
                }
                await _stepSignal.WaitAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Штатная остановка хоста.
        }
    }

    private async Task GuardedAsync(LogligStep step, Func<Task> run, CancellationToken stoppingToken)
    {
        try
        {
            await run();
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Import job {JobId}: шаги loglig сорвались", step.JobId);
        }
    }

    // Промежуточные — тем же сервисом, что у кнопки «Промежуточные» и CLI `--attach-splits`
    // (решение Влада 23.11.2026: доклеиваются сами, как loglig-id). Импорт их не пишет (решение
    // 20.09.2026), поэтому это отдельный шаг: сбой или таймаут — запись в журнал задачи и
    // «не удалось — повторите кнопкой» у шага 9.
    private async Task AttachSplitsAsync(IServiceProvider sp, LogligStep step, CancellationToken stoppingToken)
    {
        _queue.SetSplits(step.JobId, new ImportSplitsStatus { State = "running" });
        // Аудит автозапуска — актором auto:import, а не «cli».
        if (sp.GetService<ICurrentActor>() is HttpCurrentActor actor)
            actor.BackgroundName = SplitAutoAttachRules.ActorName;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        cts.CancelAfter(SplitAutoAttachRules.Timeout);
        try
        {
            var attach = sp.GetRequiredService<ISplitAutoAttachService>();
            var outcome = step is { DayId: int day, LogligId: int lg }
                ? await attach.AttachDayAfterImportAsync(day, lg, step.JobId, cts.Token)
                : await attach.AttachAfterImportAsync(step.OrgCompId, step.JobId, cts.Token);
            _queue.SetSplits(step.JobId, new ImportSplitsStatus
            {
                State = "done",
                Kind = SplitAutoAttachRules.Code(outcome.Kind),
                Text = SplitAutoAttachRules.Text(outcome.Kind, outcome.SwimWrites, outcome.LegWrites),
                Message = outcome.Message,
            });
            _logger.LogInformation("Import job {JobId}: промежуточные compID {OrgCompId} — {Text}. {Message}",
                step.JobId, step.OrgCompId, SplitAutoAttachRules.Text(outcome.Kind, outcome.SwimWrites, outcome.LegWrites),
                outcome.Message);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            _queue.SetSplits(step.JobId, new ImportSplitsStatus
            {
                State = "done",
                Kind = SplitAutoAttachRules.Code(SplitAutoKind.Failed),
                Text = SplitAutoAttachRules.Text(SplitAutoKind.Failed, 0, 0),
                Message = ex.Message,
            });
            _logger.LogWarning(ex, "Import job {JobId}: не удалось доклеить промежуточные compID {OrgCompId}", step.JobId, step.OrgCompId);
        }
    }
}
