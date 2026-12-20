using Swimm.Application.Abstractions;
using Swimm.Application.Constants;

namespace Swimm.API.BackgroundServices;

/// <summary>
/// Фоновое занесение стартового листа из папки Azure (И2, docs/plans/azure-inbox-plan.md §9; решение
/// Влада 20.12.2026 — «фоновой задачей», отчёт друга разбора не ждёт). Таймера нет: служба спит, пока её не
/// разбудит <see cref="IInboxImportSignal"/> — отчёт <c>found</c> по <c>comp…SL_ALL</c> или запрос статуса,
/// увидевший незанесённую версию файла. К loglig не ходит: читает своё хранилище и пишет в базу.
/// Итог — в журнале <c>Sys_InboxFiles</c> (done / failed с причиной) и в заборах <c>Sys_StartListPulls</c>.
/// </summary>
public sealed class InboxStartListImportBackgroundService(
    IServiceScopeFactory scopeFactory,
    IInboxImportSignal signal,
    TimeProvider time,
    ILogger<InboxStartListImportBackgroundService> logger) : BackgroundService
{
    /// <summary>Пауза после сигнала: несколько отчётов подряд собираются в один проход.</summary>
    private static readonly TimeSpan SignalSettle = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await signal.WaitAsync(stoppingToken);
                await Task.Delay(SignalSettle, stoppingToken);

                await using var scope = scopeFactory.CreateAsyncScope();
                var today = DateOnly.FromDateTime(IsraelTime.ToLocal(time.GetUtcNow().UtcDateTime));
                var report = await scope.ServiceProvider.GetRequiredService<IInboxStartListImportService>()
                    .RunAsync(today, stoppingToken);
                foreach (var line in report.Lines) logger.LogInformation("Стартовый лист из папки: {Line}", line);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Папка или база не ответили: следующий сигнал (запрос статуса) повторит проход.
                logger.LogWarning(ex, "Стартовый лист из папки (фон): проход не удался");
            }
        }
    }
}
