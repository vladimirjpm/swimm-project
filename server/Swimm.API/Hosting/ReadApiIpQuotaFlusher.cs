using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Hosting;

/// <summary>
/// Связь <see cref="ReadApiIpQuota"/> с базой (З3г): при старте подтягивает счёт текущих суток (база недоступна —
/// пробует каждый тик, счёт тем временем идёт по памяти), затем раз в <see cref="ReadApiIpQuotaRules.FlushInterval"/>
/// пишет прирост пачкой, раз в сутки срезает счёт старше <see cref="ReadApiIpQuotaRules.KeepDays"/>. На остановке —
/// последняя запись. Служба без флагов (как пинг БД, pre-push правило 14): наружу не ходит, без неё лимит
/// обнулялся бы каждым выкатом.
/// </summary>
public sealed class ReadApiIpQuotaFlusher(ReadApiIpQuota quota, IReadApiIpQuotaStore store,
    TimeProvider time, ILogger<ReadApiIpQuotaFlusher> logger) : BackgroundService
{
    private DateOnly _prunedDay;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(ReadApiIpQuotaRules.FlushInterval, time);
        do
        {
            await TickAsync(stoppingToken);
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try { return await timer.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await FlushAsync(cancellationToken); // выкат: не терять последние секунды счёта
    }

    internal async Task TickAsync(CancellationToken ct)
    {
        if (!quota.Loaded)
        {
            try
            {
                var day = quota.CurrentDay;
                quota.Load(day, await store.LoadDayAsync(day, ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "ReadApiIpQuota: счёт из базы не подтянулся, повтор через {Interval}", ReadApiIpQuotaRules.FlushInterval);
                return;
            }
        }

        await FlushAsync(ct);

        var today = quota.CurrentDay;
        if (_prunedDay == today) return;
        try
        {
            await store.PruneAsync(today.AddDays(-ReadApiIpQuotaRules.KeepDays), ct);
            _prunedDay = today;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "ReadApiIpQuota: старый счёт не срезан");
        }
    }

    private async Task FlushAsync(CancellationToken ct)
    {
        var pending = quota.TakePending();
        if (pending.Count == 0) return;
        try
        {
            await store.AddAsync(pending, ct);
        }
        catch (Exception ex)
        {
            quota.Restore(pending);
            if (ex is not OperationCanceledException)
                logger.LogWarning(ex, "ReadApiIpQuota: счёт не записан ({Count} правил), повтор следующим тиком", pending.Count);
        }
    }
}
