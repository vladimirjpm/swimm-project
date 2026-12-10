using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// Фоновый писатель счётчика <c>Sys_Loglig2053Counts</c> (docs/plans/loglig-week-budget-plan.md §4). Запрос к :2053 не
/// ждёт базы: потолок кладёт отметку в канал (<see cref="Add"/>), а писатель раз в <see cref="FlushInterval"/> сводит
/// накопленное по ключу и пишет одним upsert на строку. Сбой базы — Warning в лог, отметки пачки теряются (счёт дня в
/// памяти потолка от этого не страдает). Раз в сутки срезает строки старше <see cref="Loglig2053BudgetRules.KeepDays"/>.
/// На остановке — последняя запись. Служба без флагов (как пинг БД, pre-push правило 14): наружу не ходит.
/// ⚠ CLI (<c>--…</c> команды) хостовых служб не запускает: отметки CLI-прогона пишет один финальный
/// <see cref="FlushAsync"/> в <c>CliCommands.TryRunAsync</c>.
/// </summary>
public sealed class Loglig2053CountWriter(
    ILoglig2053CountStore store, ILogger<Loglig2053CountWriter> logger, TimeProvider? time = null) : BackgroundService
{
    public static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Channel<Loglig2053CountDelta> _pending =
        Channel.CreateUnbounded<Loglig2053CountDelta>(new UnboundedChannelOptions { SingleReader = true });
    private DateOnly _prunedDay;

    /// <summary>Положить отметку. Не ждёт и не бросает.</summary>
    public void Add(Loglig2053CountDelta delta) => _pending.Writer.TryWrite(delta);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(FlushInterval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await FlushAsync(stoppingToken);
                await PruneIfDueAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await FlushAsync(CancellationToken.None); // выкат: не терять последние секунды счёта
    }

    /// <summary>Свести накопленное по ключу и записать. Возвращает число строк пачки (0 — нечего было писать).</summary>
    public async Task<int> FlushAsync(CancellationToken ct)
    {
        var batch = new Dictionary<(DateOnly, string, string, string, int), Loglig2053CountDelta>();
        while (_pending.Reader.TryRead(out var d))
            batch[d.Key] = batch.TryGetValue(d.Key, out var sum)
                ? sum with
                {
                    Requests = sum.Requests + d.Requests,
                    Refused429 = sum.Refused429 + d.Refused429,
                    CapRefused = sum.CapRefused + d.CapRefused,
                    Cap = d.Cap,
                }
                : d;
        if (batch.Count == 0) return 0;

        try
        {
            await store.AddAsync(batch.Values, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Счётчик loglig.com:2053: пачка не записана ({Count} строк, {Requests} запросов) — потеряна",
                batch.Count, batch.Values.Sum(d => d.Requests));
        }
        return batch.Count;
    }

    /// <summary>Раз в сутки (по Израилю) — срезать счёт старше <see cref="Loglig2053BudgetRules.KeepDays"/> дней.</summary>
    public async Task PruneIfDueAsync(CancellationToken ct)
    {
        var today = Loglig2053BudgetRules.Day(_time.GetUtcNow());
        if (_prunedDay == today) return;
        try
        {
            await store.PruneAsync(today.AddDays(-Loglig2053BudgetRules.KeepDays), ct);
            _prunedDay = today;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Счётчик loglig.com:2053: старые строки не срезаны, повтор следующим тиком");
        }
    }
}
