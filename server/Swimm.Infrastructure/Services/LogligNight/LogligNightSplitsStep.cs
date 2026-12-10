using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>
/// Шаг <c>splits</c> (этап 3, спецификация §5): элементы очереди старые первыми. У каждого — сетка дисциплин (1 запрос,
/// памяти у неё нет), затем столько дисциплин, сколько даёт остаток, и тут же доклейка прочитанного. Недочитанное остаётся
/// в <c>PagesJson</c> (номера дисциплин). Все запросы шага идут под целью <see cref="Loglig2053Rows.Splits"/> — её ставит раннер.
/// Пишет только <c>Results.TimeSplit</c> и <c>RelayMembers.SplitTime</c> (через <see cref="ISplitAttachService.AttachSourceAsync"/>).
/// </summary>
public sealed class LogligNightSplitsStep(
    SwimmDbContext db, ISplitSourceProvider source, ISplitAttachService attach, IAdminAuditService audit,
    ILogger<LogligNightSplitsStep> logger) : ILogligNightStep
{
    public string Row => Loglig2053Rows.Splits;

    public async Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct)
    {
        var items = await LogligNightItems.LiveAsync(db, Row, ct);
        var label = LogligNightRules.Label(Row);
        if (items.Count == 0) return new(Row, 0, $"{label}: очередь пуста");

        int left = room, requests = 0, notReached = 0;
        var stopped = false;
        var lines = new List<string>();
        foreach (var item in items)
        {
            if (left < LogligNightRules.SplitsMinRoom || stopped) { notReached++; continue; }
            var outcome = await OneAsync(item, left, ct);
            await LogligNightItems.RecordAsync(db, item.Id, outcome, ct);
            requests += outcome.Requests;
            left -= outcome.Requests;
            stopped = outcome.Stopped;
            var total = outcome.PagesTotal ?? (item.PagesTotal > 0 ? item.PagesTotal : outcome.PagesLeft?.Count ?? 0);
            var rest = outcome.PagesLeft?.Count ?? 0;
            lines.Add(outcome.Finished ? $"compID {item.OrgCompId} — готово" : LogligSplitsNightRules.Line(item.OrgCompId, Math.Max(0, total - rest), total, rest));
        }

        var text = $"{label}: " + (lines.Count > 0 ? string.Join("; ", lines) : "никого не взяли") +
                   (notReached > 0 ? $", не дошли до {notReached}" : "");
        return new(Row, requests, text, stopped);
    }

    private async Task<LogligNightOutcome> OneAsync(LogligNightItem item, int room, CancellationToken ct)
    {
        try
        {
            var days = (await CompetitionIdentity.ResolveDaysAsync(db, item.OrgCompId, ct))
                .Where(c => c.OrgCompId is null || c.OrgCompId == item.OrgCompId).Select(c => c.Id).ToList();
            if (days.Count == 0) return new(0, 1, true, false, "дней с этим compID в базе нет", [], 0);
            var loglig = item.LogligId
                ?? await db.DiscoveredCompetitions.AsNoTracking().Where(d => d.OrgCompId == item.OrgCompId).Select(d => d.LogligId).FirstOrDefaultAsync(ct);
            if (loglig is not > 0) return new(0, 0, false, false, "loglig-id неизвестен");
            // Отрезки уже стоят (ручная доклейка закрыла работу) — запросов не тратим.
            if (!await LogligNightSplitsCandidates.MissingSplitsAsync(db, days, ct))
                return new(0, 1, true, false, "отрезки уже стоят — читать нечего", [], 0);

            var stored = LogligNightQueueRules.ReadPages(item.PagesJson);
            IReadOnlyList<SplitSourceDiscipline> plan;
            try { plan = await source.PlanAsync(loglig.Value, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                return Failure(1, ex, "сетка не прочитана");
            }
            var rest = LogligSplitsNightRules.Remaining(plan, stored);
            var first = stored is null;
            int? total = first ? plan.Count : null;
            if (rest.Count == 0)
                return new(1, 1, true, false, "дисциплин для чтения нет", [], total);
            var restIds = rest.Select(d => d.DisciplineId).ToList();

            var max = room - 1;
            if (max <= 0)
                return new(1, first ? 1 : 0, false, false, $"план {restIds.Count} дисц., на чтение остатка не хватило", restIds, total);

            var portion = await source.FetchPortionAsync(loglig.Value, rest, max, ct);
            var requests = 1 + portion.Read.Count + (portion.Stopped || portion.Error is not null ? 1 : 0);
            var write = portion.Read.Count > 0
                ? await attach.AttachSourceAsync(days.Min(), loglig.Value, portion.Source, apply: true, ct, days)
                : null;
            if (write is { Applied: false })
                return new(requests, 0, false, portion.Stopped, $"доклейка не удалась: {write.Message}", restIds, total);

            var left = LogligSplitsNightRules.After(restIds, portion.Read);
            var finished = left.Count == 0;
            await AuditAsync(item, write, portion, left.Count, ct);

            var note = $"прочитано {portion.Read.Count} дисц., осталось {left.Count}"
                       + (portion.Error is not null ? $"; {portion.Error}" : "")
                       + (write is not null ? $"; {write.Report}" : "");
            if (finished && LogligSplitsNightRules.NothingFound(
                    true, await LogligNightSplitsCandidates.AnySplitsAsync(db, days, ct),
                    (total ?? item.PagesTotal), portion.Missing.Count, portion.Read.Count))
            {
                await MarkNoSplitsAsync(item, days, ct);
                note += "; отрезков нет ни в одной дисциплине — ответ «нет»";
            }
            return new(requests, portion.Read.Count + (first ? 1 : 0), finished, portion.Stopped, note, left, total);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            return Failure(0, ex, "сбой");
        }
    }

    private LogligNightOutcome Failure(int requests, Exception ex, string what)
    {
        var refused = Loglig2053Stop.Requested || ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests };
        logger.LogWarning(ex, "Ночь :2053, промежуточные: {What}", what);
        return new(requests, 0, false, refused, $"{what}: {ex.Message}");
    }

    /// <summary>Строка аудита <c>competition.attach-splits</c> каждому дню, куда ночь что-то записала.</summary>
    private async Task AuditAsync(LogligNightItem item, SplitAttachResult? write, SplitSourcePortion portion, int left, CancellationToken ct)
    {
        if (write is null) return;
        foreach (var d in write.Days.Where(d => d.LegWrites + d.SwimWrites > 0))
            await audit.LogAsync(SplitAutoAttachRules.AuditAction, "Competition", d.CompetitionId.ToString(),
                SplitAutoAttachRules.AuditSummary(d.CompetitionId, SplitAutoKind.Attached, d.SwimWrites, d.LegWrites, LogligSplitsNightRules.Trigger),
                new
                {
                    Trigger = LogligSplitsNightRules.Trigger,
                    Kind = SplitAutoAttachRules.Code(SplitAutoKind.Attached),
                    SwimWrites = d.SwimWrites, LegWrites = d.LegWrites, write.LogligId,
                    Message = $"прочитано дисциплин {portion.Read.Count}, осталось {left}",
                    item.OrgCompId,
                }, CancellationToken.None);
    }

    /// <summary>Прочитаны все дисциплины, отрезков нет нигде: <c>LogligHasSplits = false</c> всем дням прогона + аудит.</summary>
    private async Task MarkNoSplitsAsync(LogligNightItem item, List<int> days, CancellationToken ct)
    {
        var comps = await db.Competitions.Where(c => days.Contains(c.Id)).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var c in comps) { c.LogligHasSplits = false; c.LogligSplitsProbedAt = now; }
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(SplitAutoAttachRules.AuditAction, "Competition", days.Min().ToString(),
            $"Промежуточные по ночам (compID {item.OrgCompId}): на loglig отрезков нет — ответ «нет»",
            new { Trigger = LogligSplitsNightRules.Trigger, Kind = SplitAutoAttachRules.Code(SplitAutoKind.NothingOnLoglig), item.OrgCompId },
            CancellationToken.None);
    }
}
