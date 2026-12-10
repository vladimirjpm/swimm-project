using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <inheritdoc cref="ILogligNightQueue"/>
public sealed class LogligNightQueueService(
    SwimmDbContext db, ILogligRowsNightService pending, ILogger<LogligNightQueueService> logger) : ILogligNightQueue
{
    public async Task<LogligNightEnqueueReport> EnqueueAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var days = await pending.PendingDaysAsync(nowUtc, ct);
        var (targets, noLoglig) = LogligRowsNightRules.Plan(days);

        var items = await db.LogligNightQueue.ToListAsync(ct);
        var keys = items.Select(i => Key(i.Kind, i.OrgCompId, i.DayId)).ToHashSet();
        var added = 0;

        void Add(string kind, int org, int? day, int? loglig)
        {
            if (!keys.Add(Key(kind, org, day))) return;
            db.LogligNightQueue.Add(new LogligNightItem
            {
                Kind = kind, OrgCompId = org, DayId = day, LogligId = loglig,
                State = LogligNightQueueRules.Pending, QueuedAt = nowUtc,
            });
            added++;
        }

        // Пол спрашивают у карточек с подтверждённым loglig-id — его даёт шаг страниц: ставятся парой.
        foreach (var t in targets)
        {
            Add(Loglig2053Rows.HeatPages, t.OrgCompId, t.DayId, t.LogligId);
            Add(Loglig2053Rows.GenderCard, t.OrgCompId, t.DayId, t.LogligId);
        }
        foreach (var org in await ScaleCandidatesAsync(nowUtc, ct))
            Add(Loglig2053Rows.Scale, org, null, null);

        // Промежуточные (этап 3): прогон с ответом пробы «есть» и строками без отрезков; план составит шаг ночи.
        foreach (var (org, loglig) in await LogligNightSplitsCandidates.WantedAsync(db, nowUtc, ct))
            Add(Loglig2053Rows.Splits, org, null, loglig);
        var reopened = await ReopenAsync(items, ct);
        var expired = items.Where(i => LogligNightQueueRules.Expired(i, nowUtc)).ToList();
        db.LogligNightQueue.RemoveRange(expired);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Параллельная постановка (второй экземпляр) успела вставить тот же элемент — UNIQUE; следующая ночь доставит.
            db.ChangeTracker.Clear();
            logger.LogWarning(ex, "Ночная очередь :2053: постановка не сохранена (параллельный прогон?)");
            return new LogligNightEnqueueReport(0, 0, 0, noLoglig);
        }
        return new LogligNightEnqueueReport(added, reopened, expired.Count, noLoglig);
    }

    /// <summary>
    /// Шкала очков: соревнование, затянутое за окно ночи, с официальным зачётом, у которого правило очков не выбрано, и с
    /// loglig-id. Ровно эти соревнования фон пропускает: на уровне 1 шкала фоном не читается
    /// (<see cref="Loglig2053BudgetRules.ScalePagesOff"/>) — зачёт помечен «есть», правило не подставлено. Ставится один раз.
    /// </summary>
    private async Task<List<int>> ScaleCandidatesAsync(DateTime nowUtc, CancellationToken ct)
    {
        var since = nowUtc.AddDays(-LogligRowsNightRules.LookbackDays);
        var recent = db.ImportHistory.Where(h => h.ImportDate >= since).Select(h => h.CompetitionId);
        var orgs = await db.Competitions.AsNoTracking()
            .Where(c => recent.Contains(c.Id) && c.HasOfficialClubStanding == true && c.PointRuleClubsId == null)
            .Select(c => c.OrgCompId ?? (c.Event != null ? c.Event.OrgCompId : null))
            .Where(o => o != null)
            .Select(o => o!.Value)
            .Distinct()
            .ToListAsync(ct);
        if (orgs.Count == 0) return [];
        return await db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => orgs.Contains(d.OrgCompId) && d.LogligId != null)
            .Select(d => d.OrgCompId).Distinct().OrderBy(o => o).ToListAsync(ct);
    }

    /// <summary>Сделанные <c>heat-pages</c> / <c>gender-card</c>, чьи дни переимпортированы после прогона, — обратно в очередь.</summary>
    private async Task<int> ReopenAsync(List<LogligNightItem> items, CancellationToken ct)
    {
        var done = items.Where(i => i.State == LogligNightQueueRules.Done && i.Kind != Loglig2053Rows.Scale).ToList();
        if (done.Count == 0) return 0;

        var reopened = 0;
        foreach (var item in done)
        {
            var dayIds = await DayIdsAsync(item, ct);
            var last = await db.ImportHistory.AsNoTracking()
                .Where(h => dayIds.Contains(h.CompetitionId))
                .MaxAsync(h => (DateTime?)h.ImportDate, ct);
            if (!LogligNightQueueRules.ReopensOnReimport(item, last)) continue;
            LogligNightQueueRules.Reopen(item, $"переимпорт {last:dd.MM HH:mm} UTC — снова в очереди");
            reopened++;
        }
        return reopened;
    }

    /// <summary>Дни элемента: день-сосед — он сам; иначе дни с этим compID (своим или события).</summary>
    internal async Task<List<int>> DayIdsAsync(LogligNightItem item, CancellationToken ct) =>
        item.DayId is int day
            ? [day]
            : await db.Competitions.AsNoTracking()
                .Where(c => c.OrgCompId == item.OrgCompId || (c.Event != null && c.Event.OrgCompId == item.OrgCompId))
                .Select(c => c.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<LogligNightItemDto>> ListAsync(CancellationToken ct = default)
    {
        var items = await db.LogligNightQueue.AsNoTracking().ToListAsync(ct);
        var orgs = items.Where(i => i.DayId is null).Select(i => (int?)i.OrgCompId).Distinct().ToList();
        var dayIds = items.Where(i => i.DayId is not null).Select(i => i.DayId!.Value).Distinct().ToList();
        var comps = await db.Competitions.AsNoTracking()
            .Where(c => dayIds.Contains(c.Id) || orgs.Contains(c.OrgCompId) || (c.Event != null && orgs.Contains(c.Event.OrgCompId)))
            .Select(c => new { c.Id, c.Name, c.OrgCompId, EventOrg = c.Event != null ? c.Event.OrgCompId : null })
            .ToListAsync(ct);

        (int? Id, string? Name) Head(LogligNightItem i)
        {
            var c = i.DayId is int d
                ? comps.FirstOrDefault(x => x.Id == d)
                : comps.Where(x => (x.OrgCompId ?? x.EventOrg) == i.OrgCompId).MinBy(x => x.Id);
            return (c?.Id, c?.Name);
        }

        return items
            .OrderBy(i => Rank(i.State)).ThenBy(i => i.QueuedAt).ThenBy(i => i.Id)
            .Select(i =>
            {
                var (id, name) = Head(i);
                return new LogligNightItemDto(i.Id, i.Kind, i.OrgCompId, i.DayId, i.LogligId, i.State,
                    DateTime.SpecifyKind(i.QueuedAt, DateTimeKind.Utc), LogligNightQueueRules.PagesLeft(i), i.PagesTotal,
                    i.Requests, i.Nights, i.IdleNights,
                    i.LastRunAt is DateTime r ? DateTime.SpecifyKind(r, DateTimeKind.Utc) : null, i.LastNote, id, name);
            })
            .ToList();
    }

    public async Task<LogligNightQueueCounts> CountsAsync(CancellationToken ct = default)
    {
        var rows = await db.LogligNightQueue.AsNoTracking()
            .Select(i => new { i.Kind, i.State, i.PagesJson }).ToListAsync(ct);
        var live = rows.Where(r => LogligNightQueueRules.IsLive(r.State)).ToList();
        var heat = live.Where(r => r.Kind == Loglig2053Rows.HeatPages).ToList();
        var splits = live.Where(r => r.Kind == Loglig2053Rows.Splits).ToList();
        var cutoff = SwimmerClubRepeatRules.Cutoff(DateTime.UtcNow);
        return new LogligNightQueueCounts(
            live.Count,
            rows.Count(r => r.State == LogligNightQueueRules.Partial),
            rows.Count(r => r.State == LogligNightQueueRules.GaveUp),
            rows.Count(r => r.State == LogligNightQueueRules.Done),
            heat.Sum(r => LogligNightQueueRules.ReadPages(r.PagesJson)?.Count ?? 0),
            heat.Count(r => LogligNightQueueRules.ReadPages(r.PagesJson) is null),
            live.Count(r => r.Kind == Loglig2053Rows.Scale),
            live.Count(r => r.Kind == Loglig2053Rows.GenderCard),
            await db.SwimmerClubCandidates.AsNoTracking().CountAsync(c => c.Verdict == null, ct),
            await db.Swimmers.AsNoTracking().CountAsync(s => s.LogligIdStatus == "Suggested" && s.LogligId != null, ct),
            splits.Sum(r => LogligNightQueueRules.ReadPages(r.PagesJson)?.Count ?? 0),
            splits.Count(r => LogligNightQueueRules.ReadPages(r.PagesJson) is null),
            await db.SwimmerClubCandidates.AsNoTracking().CountAsync(c => c.Verdict != null && c.CheckedAt != null && c.CheckedAt <= cutoff, ct));
    }

    public async Task<bool> ReturnAsync(int id, CancellationToken ct = default)
    {
        var item = await db.LogligNightQueue.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (item is not { State: LogligNightQueueRules.GaveUp }) return false;
        LogligNightQueueRules.Reopen(item, "возвращён в очередь кнопкой на /Admin/Jobs");
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static int Rank(string state) => state switch
    {
        LogligNightQueueRules.Partial => 0,
        LogligNightQueueRules.Pending => 1,
        LogligNightQueueRules.GaveUp => 2,
        _ => 3,
    };

    private static string Key(string kind, int org, int? day) => $"{kind}|{org}|{day?.ToString() ?? "-"}";
}
