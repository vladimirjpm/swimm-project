using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>
/// Шаг <c>gender-card</c> (Р125): пол с карточек loglig для строк без пола — после страниц того же соревнования (их
/// привязки Р132 дают карточкам подтверждённый id). Элемент ждёт, пока сосед <c>heat-pages</c> не сделан и не сдался.
/// </summary>
public sealed class LogligNightGenderStep(
    SwimmDbContext db, ILogligCardGenderService genders, ILogger<LogligNightGenderStep> logger) : ILogligNightStep
{
    public string Row => Loglig2053Rows.GenderCard;

    public async Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct)
    {
        var label = LogligNightRules.Label(Row);
        var items = await LogligNightItems.LiveAsync(db, Row, ct);
        if (items.Count == 0) return new(Row, 0, $"{label}: очередь пуста");

        // Сосед heat-pages ещё жив — пол подождёт: его кандидатов даёт шаг страниц.
        var liveHeat = (await LogligNightItems.LiveAsync(db, Loglig2053Rows.HeatPages, ct))
            .Select(i => (i.OrgCompId, i.DayId)).ToHashSet();
        var ready = items.Where(i => !liveHeat.Contains((i.OrgCompId, i.DayId))).ToList();
        if (ready.Count == 0) return new(Row, 0, $"{label}: ждут страниц {items.Count}");

        int left = room, requests = 0, set = 0, started = 0, notReached = 0;
        var stopped = false;
        foreach (var item in ready)
        {
            if (left <= 0 || stopped) { notReached++; continue; }
            var outcome = await OneAsync(item, left, ct);
            await LogligNightItems.RecordAsync(db, item.Id, outcome.Outcome, ct);
            started++;
            requests += outcome.Outcome.Requests;
            left -= outcome.Outcome.Requests;
            set += outcome.Set;
            stopped = outcome.Outcome.Stopped;
        }
        var text = $"{label} {set}" + (started > 1 ? $" ({started} старт.)" : "") +
                   (notReached > 0 ? $", не дошли до {notReached}" : "") +
                   (items.Count > ready.Count ? $", ждут страниц {items.Count - ready.Count}" : "");
        return new(Row, requests, text, stopped);
    }

    private async Task<(LogligNightOutcome Outcome, int Set)> OneAsync(LogligNightItem item, int room, CancellationToken ct)
    {
        var target = LogligNightItems.Target(item);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(LogligCardGenderRule.Timeout);
            var r = item.DayId is int day
                ? await genders.FillDayAfterImportAsync(day, cts.Token, room)
                : await genders.FillAfterImportAsync(item.OrgCompId, cts.Token, room);
            if (r is null) return (new(0, 0, true, false, "строк без пола нет"), 0);
            var stopped = r.Stopped is not null;
            // Сделан, когда до всех кандидатов дошли; не открывшиеся карточки ночь не повторяет — это делает кнопка.
            var finished = r.OverLimit == 0 && !stopped && !r.Interrupted;
            var progress = r.Requests + r.FromCache;
            return (new(r.Requests, progress, finished, stopped, r.Message), r.Set);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Ночь :2053, пол с карточек {Target} не взят", target.Label);
            return (new(0, 0, false, Loglig2053Stop.Requested, $"сбой: {ex.Message}"), 0);
        }
    }
}
