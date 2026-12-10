using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>Соревнование (compID) глазами пробы: дни прогона, loglig-id, факты для правила.</summary>
internal sealed record LogligProbeTarget(
    int OrgCompId, IReadOnlyList<int> DayIds, int? LogligId, bool Championship, LogligSplitProbeFacts Facts);

/// <summary>
/// Читает из базы, кто ждёт пробы (этап 2а, спецификация §5): соревнования, затянутые за <see cref="LogligSplitProbeRules.LookbackDays"/>
/// дней, и факты по каждому. Решает правило <see cref="LogligSplitProbeRules.IsCandidate"/>; здесь только чтение.
/// Дни одного прогона — <see cref="CompetitionIdentity.ResolveDaysAsync"/> без дней с чужим compID (окружные чемпионаты).
/// </summary>
internal static class LogligSplitProbeCandidates
{
    private const string DateFormat = "dd/MM/yyyy";

    /// <summary>compID недавно затянутых соревнований (у дня — свой штамп или штамп события).</summary>
    public static async Task<List<int>> RecentOrgCompIdsAsync(
        SwimmDbContext db, DateTime nowUtc, CancellationToken ct, int lookbackDays = LogligSplitProbeRules.LookbackDays)
    {
        var since = nowUtc.AddDays(-lookbackDays);
        var ids = await db.ImportHistory.AsNoTracking()
            .Where(h => h.ImportDate >= since)
            .Select(h => h.CompetitionId).Distinct().ToListAsync(ct);
        var rows = await db.Competitions.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.OrgCompId, EventOrg = c.Event != null ? c.Event.OrgCompId : null })
            .ToListAsync(ct);
        return rows.Select(r => r.OrgCompId ?? r.EventOrg).Where(o => o != null).Select(o => o!.Value).Distinct().ToList();
    }

    public static async Task<LogligProbeTarget?> LoadAsync(SwimmDbContext db, int orgCompId, CancellationToken ct)
    {
        var days = (await CompetitionIdentity.ResolveDaysAsync(db, orgCompId, ct))
            .Where(c => c.OrgCompId is null || c.OrgCompId == orgCompId)
            .ToList();
        if (days.Count == 0) return null;
        var dayIds = days.Select(d => d.Id).ToList();

        var disc = await db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => d.OrgCompId == orgCompId)
            .Select(d => new { d.LogligId, d.DateEnd }).FirstOrDefaultAsync(ct);
        var lastImport = await db.ImportHistory.AsNoTracking()
            .Where(h => dayIds.Contains(h.CompetitionId))
            .Select(h => (DateTime?)h.ImportDate).MaxAsync(ct);
        var individual = await db.Results.AsNoTracking()
            .AnyAsync(r => dayIds.Contains(r.CompetitionId) && r.RelayId == null, ct);

        var loaded = days
            .Select(d => DateOnly.TryParseExact(d.Date?.Trim(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var x)
                ? (DateOnly?)x : null)
            .Where(d => d != null).Select(d => d!.Value).ToList();
        DateOnly? end = disc is null || disc.DateEnd == default ? null : DateOnly.FromDateTime(disc.DateEnd);
        // Однодневное: дата окончания совпадает с началом или её нет — ждать некого.
        var complete = LogligSplitProbeRules.LastDayLoaded(days.Count > 1 || days.Any(d => d.EventId != null) ? end : null, loaded);

        var facts = new LogligSplitProbeFacts(
            individual, days.Any(d => d.LogligHasSplits != null), lastImport, complete,
            disc?.LogligId is > 0, days.Max(d => d.LogligSplitsProbeTries));
        return new LogligProbeTarget(orgCompId, dayIds, disc?.LogligId, days.Any(d => d.IsChampionship), facts);
    }
}
