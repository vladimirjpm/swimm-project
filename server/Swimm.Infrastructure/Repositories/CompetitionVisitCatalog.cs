using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Repositories;

/// <summary><see cref="ICompetitionVisitCatalog"/>: соревнования и события из публичных таблиц.</summary>
public sealed class CompetitionVisitCatalog(SwimmReadDbContext db) : ICompetitionVisitCatalog
{
    public async Task<CompetitionVisitKeys> LoadKeysAsync(CancellationToken ct = default)
    {
        var days = await db.Competitions.AsNoTracking()
            .Select(c => new { c.Id, c.EventId, c.OrgCompId }).ToListAsync(ct);
        var events = await db.CompetitionEvents.AsNoTracking()
            .Select(e => new { e.Id, e.OrgCompId }).ToListAsync(ct);

        var byCompetition = days.ToDictionary(c => c.Id, c => c.EventId is { } e
            ? CompetitionVisitKeys.EventKey(e) : CompetitionVisitKeys.CompetitionKey(c.Id));

        // Номер isr.org.il у события не уникален (CompetitionEvent.OrgCompId) — берём первое; день точнее события.
        var byOrg = new Dictionary<int, string>();
        foreach (var c in days.Where(c => c.OrgCompId is not null).OrderBy(c => c.Id))
            byOrg.TryAdd(c.OrgCompId!.Value, byCompetition[c.Id]);
        foreach (var e in events.Where(e => e.OrgCompId is not null).OrderBy(e => e.Id))
            byOrg.TryAdd(e.OrgCompId!.Value, CompetitionVisitKeys.EventKey(e.Id));

        return new(events.Select(e => e.Id).ToHashSet(), byCompetition, byOrg);
    }

    public async Task<IReadOnlyDictionary<string, string>> LoadNamesAsync(
        IReadOnlyCollection<string> keys, CancellationToken ct = default)
    {
        var names = new Dictionary<string, string>();
        var events = Ids(keys, 'e');
        var days = Ids(keys, 'c');
        var startLists = Ids(keys, 's');

        if (events.Count > 0)
            foreach (var e in await db.CompetitionEvents.AsNoTracking().Where(e => events.Contains(e.Id))
                         .Select(e => new { e.Id, e.Name }).ToListAsync(ct))
                names[CompetitionVisitKeys.EventKey(e.Id)] = e.Name;
        if (days.Count > 0)
            foreach (var c in await db.Competitions.AsNoTracking().Where(c => days.Contains(c.Id))
                         .Select(c => new { c.Id, c.Name }).ToListAsync(ct))
                names[CompetitionVisitKeys.CompetitionKey(c.Id)] = c.Name;
        if (startLists.Count > 0)
            foreach (var s in await db.CompetitionEntries.AsNoTracking().Where(e => startLists.Contains(e.OrgCompId))
                         .GroupBy(e => e.OrgCompId).Select(g => new { g.Key, Name = g.Max(e => e.CompName) }).ToListAsync(ct))
                if (!string.IsNullOrEmpty(s.Name)) names[CompetitionVisitKeys.StartListKey(s.Key)] = s.Name;
        return names;
    }

    private static List<int> Ids(IEnumerable<string> keys, char kind) =>
        keys.Select(k => CompetitionVisitKeys.Id(k, kind)).OfType<int>().Distinct().ToList();
}
