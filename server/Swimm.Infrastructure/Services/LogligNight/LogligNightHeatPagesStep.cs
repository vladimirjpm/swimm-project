using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>
/// Шаг <c>heat-pages</c> (П2, spec §6): элементы очереди старые первыми. Без плана — сетка дисциплин (1 запрос) и план
/// страниц по стилю + дистанции + полу строк без игрока; затем страницы плана, пока есть остаток. Недочитанное остаётся
/// в плане элемента до следующей ночи; строки без времени ночью игрока не получают (allowUntimed:false).
/// </summary>
public sealed class LogligNightHeatPagesStep(
    SwimmDbContext db, ILogligRowPlayerService players, ILogger<LogligNightHeatPagesStep> logger) : ILogligNightStep
{
    public string Row => Loglig2053Rows.HeatPages;

    public async Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct)
    {
        var items = await LogligNightItems.LiveAsync(db, Row, ct);
        var label = LogligNightRules.Label(Row);
        if (items.Count == 0) return new(Row, 0, $"{label}: очередь пуста");

        int left = room, requests = 0, started = 0, read = 0, finished = 0, notReached = 0, pagesLeft = 0;
        var stopped = false;
        foreach (var item in items)
        {
            if (left <= 0 || stopped)
            {
                notReached++;
                pagesLeft += LogligNightQueueRules.PagesLeft(item) ?? 0;
                continue;
            }
            var outcome = await OneAsync(item, left, ct);
            await LogligNightItems.RecordAsync(db, item.Id, outcome, ct);
            started++;
            requests += outcome.Requests;
            left -= outcome.Requests;
            read += Math.Max(0, outcome.Progress);
            if (outcome.Finished) finished++;
            else pagesLeft += outcome.PagesLeft?.Count ?? LogligNightQueueRules.PagesLeft(item) ?? 0;
            stopped = outcome.Stopped;
        }

        var text = $"{label}: {started} старт., {read} стр." +
                   (finished > 0 ? $", готово {finished}" : "") +
                   (notReached > 0 ? $", не дошли до {notReached}" : "") +
                   (pagesLeft > 0 ? $" (осталось {pagesLeft} стр.)" : "");
        return new(Row, requests, text, stopped);
    }

    /// <summary>Одна ночь элемента: план (если нет), затем страницы плана в пределах <paramref name="room"/>.</summary>
    private async Task<LogligNightOutcome> OneAsync(LogligNightItem item, int room, CancellationToken ct)
    {
        var target = LogligNightItems.Target(item);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(LogligRowPlayerRules.Timeout);

            var pages = LogligNightQueueRules.ReadPages(item.PagesJson);
            int requests = 0, planned = 0;
            int? total = null;
            if (pages is null)
            {
                var plan = await players.PlanPagesAsync(target, cts.Token);
                requests += plan.Requests;
                if (plan.Stopped) return new(requests, 0, false, true, $"сетка не прочитана — {plan.Message}");
                if (!plan.Ok) return new(requests, 0, false, false, plan.Message);
                if (plan.Pages.Count == 0)
                    return new(requests, 1, true, false, plan.Wanted == 0 ? "строк без игрока нет" : $"нужных страниц нет: {plan.Message}", [], 0);
                pages = plan.Pages;
                total = pages.Count;
                planned = 1;   // план составлен — продвижение, даже если на страницы остатка не хватило
            }

            if (room - requests <= 0)
                return new(requests, planned, false, false, $"план {pages.Count} стр., на чтение остатка не хватило", pages, total);

            var stamp = await players.StampPagesAsync(target, pages, room - requests, LogligRowsNightRules.Trigger, cts.Token);
            requests += stamp.Requests;
            var done = stamp.Ok && stamp.PagesLeft.Count == 0;
            var note = $"прочитано {stamp.PagesRead} стр., осталось {stamp.PagesLeft.Count}: {stamp.Message}";
            return new(requests, stamp.PagesRead + planned, done, stamp.Stopped, note, stamp.PagesLeft, total);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Ночь :2053, страницы заплывов {Target} сорвались", target.Label);
            return new(0, 0, false, Loglig2053Stop.Requested, $"сбой: {ex.Message}");
        }
    }
}
