using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.LogligBudget;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>
/// Кто ждёт ночных промежуточных (этап 3, спецификация §4): прогоны соревнований, затянутые за
/// <see cref="LogligSplitsNightRules.LookbackDays"/> дней. Только чтение базы; решает <see cref="LogligSplitsNightRules.Wanted"/>.
/// Дни прогона — как у пробы (<see cref="LogligSplitProbeCandidates.LoadAsync"/>): без дней с чужим compID.
/// </summary>
internal static class LogligNightSplitsCandidates
{
    /// <summary>compID → loglig-id тех, кого надо поставить в очередь.</summary>
    public static async Task<List<(int OrgCompId, int LogligId)>> WantedAsync(SwimmDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var wanted = new List<(int, int)>();
        foreach (var org in await LogligSplitProbeCandidates.RecentOrgCompIdsAsync(db, nowUtc, ct, LogligSplitsNightRules.LookbackDays))
        {
            var target = await LogligSplitProbeCandidates.LoadAsync(db, org, ct);
            if (target?.LogligId is not > 0) continue;
            var answers = await db.Competitions.AsNoTracking()
                .Where(c => target.DayIds.Contains(c.Id)).Select(c => c.LogligHasSplits).ToListAsync(ct);
            bool? hasSplits = answers.Any(a => a == true) ? true : answers.Any(a => a == false) ? false : null;
            var facts = new LogligSplitsNightFacts(hasSplits, true,
                hasSplits == true && await MissingSplitsAsync(db, target.DayIds, ct), target.Facts.LastImportAt);
            if (LogligSplitsNightRules.Wanted(facts, nowUtc)) wanted.Add((org, target.LogligId.Value));
        }
        return wanted;
    }

    /// <summary>Есть личные результаты длиннее 50 м без отрезков или эстафеты, у которых нет отрезка хоть у одного этапа.</summary>
    public static async Task<bool> MissingSplitsAsync(SwimmDbContext db, IReadOnlyList<int> dayIds, CancellationToken ct)
    {
        var distances = await db.Results.AsNoTracking()
            .Where(r => dayIds.Contains(r.CompetitionId) && r.RelayId == null && r.TimeSplit == "")
            .Select(r => r.Distance).Distinct().ToListAsync(ct);
        if (distances.Any(d => int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m > 50)) return true;
        return await db.RelayMembers.AsNoTracking().AnyAsync(m =>
            (m.SplitTime == null || m.SplitTime == "")
            && db.Results.Any(r => r.RelayId == m.RelayId && dayIds.Contains(r.CompetitionId)), ct);
    }

    /// <summary>Хоть один отрезок у личных или ног эстафет этих дней.</summary>
    public static async Task<bool> AnySplitsAsync(SwimmDbContext db, IReadOnlyList<int> dayIds, CancellationToken ct) =>
        await db.Results.AsNoTracking().AnyAsync(r => dayIds.Contains(r.CompetitionId) && r.RelayId == null && r.TimeSplit != "", ct)
        || await db.RelayMembers.AsNoTracking().AnyAsync(m =>
            m.SplitTime != null && m.SplitTime != ""
            && db.Results.Any(r => r.RelayId == m.RelayId && dayIds.Contains(r.CompetitionId)), ct);
}
