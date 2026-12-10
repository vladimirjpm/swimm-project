using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>
/// Шаг <c>scale</c>: шкала очков официального клубного зачёта — страницы заплывов (до 2 × 12), «всё или ничего»: элемент
/// берётся, только если остатка хватает на <see cref="LogligNightQueueRules.ScalePagesNeeded"/> страниц. Шкала совпала с
/// правилом — оно подставляется соревнованию (всем дням) с пересчётом зачёта; не совпала — элемент сделан, правило
/// выбирают вручную. Программа и страница зачёта идут своими строками таблицы, страницы заплывов LogligClient сам
/// помечает «шкалой».
/// </summary>
public sealed class LogligNightScaleStep(
    SwimmDbContext db, IOfficialClubStandingService standing, IPointRulesAdminRepository rules,
    ILogger<LogligNightScaleStep> logger) : ILogligNightStep
{
    public string Row => Loglig2053Rows.Scale;

    public async Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct)
    {
        var label = LogligNightRules.Label(Row);
        var items = await LogligNightItems.LiveAsync(db, Row, ct);
        if (items.Count == 0) return new(Row, 0, $"{label}: очередь пуста");

        int left = room, requests = 0, matched = 0, started = 0, notReached = 0;
        var stopped = false;
        foreach (var item in items)
        {
            if (left < LogligNightQueueRules.ScalePagesNeeded || stopped) { notReached++; continue; }
            var before = Loglig2053Stop.Sent;
            var (outcome, ruleSet) = await OneAsync(item, ct);
            var spent = Loglig2053Stop.Sent - before;
            outcome = outcome with { Requests = spent };
            await LogligNightItems.RecordAsync(db, item.Id, outcome, ct);
            started++;
            requests += spent;
            left -= spent;
            if (ruleSet) matched++;
            stopped = outcome.Stopped;
        }
        var text = $"{label}: {started} соревн." + (matched > 0 ? $", правило подставлено {matched}" : "") +
                   (notReached > 0 ? $", не дошли до {notReached}" : "");
        return new(Row, requests, text, stopped);
    }

    private async Task<(LogligNightOutcome, bool)> OneAsync(LogligNightItem item, CancellationToken ct)
    {
        try
        {
            var loglig = item.LogligId ?? await db.DiscoveredCompetitions.AsNoTracking()
                .Where(d => d.OrgCompId == item.OrgCompId && d.LogligId != null)
                .Select(d => d.LogligId).FirstOrDefaultAsync(ct);
            if (loglig is not int id) return (new(0, 0, false, false, "loglig-id соревнования неизвестен"), false);

            var head = await db.Competitions.AsNoTracking()
                .Where(c => c.OrgCompId == item.OrgCompId || (c.Event != null && c.Event.OrgCompId == item.OrgCompId))
                .OrderBy(c => c.Id).Select(c => new { c.Id, c.PointRuleClubsId }).FirstOrDefaultAsync(ct);
            if (head is null) return (new(0, 0, true, false, "соревнования у нас нет"), false);
            if (head.PointRuleClubsId is not null) return (new(0, 0, true, false, "правило уже выбрано"), false);

            var probe = await standing.ProbeAsync(id, ct);
            if (probe.Unavailable) return (new(0, 0, false, Loglig2053Stop.Requested, probe.Message), false);
            if (probe.MatchedRuleId is not int ruleId) return (new(0, 1, true, false, probe.Message), false);

            await rules.ReassignCompetitionsAsync(PointRuleKind.Clubs, [new PointRuleReassignItem(head.Id, ruleId)]);
            return (new(0, 1, true, false, probe.Message), true);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Ночь :2053, шкала compID {Org} не снята", item.OrgCompId);
            return (new(0, 0, false, Loglig2053Stop.Requested, $"сбой: {ex.Message}"), false);
        }
    }
}
