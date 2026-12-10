using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <inheritdoc cref="ILogligRowsNightService"/>
public sealed class LogligRowsNightService(SwimmDbContext db) : ILogligRowsNightService
{
    public async Task<IReadOnlyList<LogligRowsNightDay>> PendingDaysAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var since = nowUtc.AddDays(-LogligRowsNightRules.LookbackDays);

        // Помеченные «затянуто без :2053» (10.12.2026) ждут и вне окна: :2053 был закрыт или уровень 1 обход не
        // пускал, а за 3 дня они выпали бы из окна навсегда. Ночью после пометки — одна попытка.
        var flagged = await FlaggedNotTriedAsync(ct);

        // Последний импорт дня: переимпорт тоже открывает окно (он снимает игрока у строк с новым временем).
        var imported = await db.ImportHistory.AsNoTracking()
            .Where(h => h.ImportDate >= since || flagged.Contains(h.CompetitionId))
            .GroupBy(h => h.CompetitionId)
            .Select(g => new { CompetitionId = g.Key, At = g.Max(h => h.ImportDate) })
            .ToListAsync(ct);
        if (imported.Count == 0) return [];

        var ids = imported.Select(i => i.CompetitionId).ToList();
        // «Ни у одной личной строки нет игрока» — то же правило, что у CLI --stamp-row-players --season:
        // шаг, который сопоставил хоть что-то, уже прошёл; остаток (неоднозначные строки) ночь не спасёт.
        var days = await db.Competitions.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Where(c => db.Results.Any(r => r.CompetitionId == c.Id && r.RelayId == null))
            .Where(c => !db.Results.Any(r => r.CompetitionId == c.Id && r.RelayId == null && r.LogligPlayerId != null))
            .Select(c => new { c.Id, c.OrgCompId, EventOrg = c.Event != null ? c.Event.OrgCompId : null })
            .ToListAsync(ct);
        if (days.Count == 0) return [];

        var orgs = days.Select(d => d.OrgCompId ?? d.EventOrg).OfType<int>().Distinct().ToList();
        var logligByOrg = (await db.DiscoveredCompetitions.AsNoTracking()
                .Where(d => orgs.Contains(d.OrgCompId) && d.LogligId != null)
                .Select(d => new { d.OrgCompId, d.LogligId })
                .ToListAsync(ct))
            .GroupBy(d => d.OrgCompId)
            .ToDictionary(g => g.Key, g => g.First().LogligId);

        var siblings = await SiblingLogligIdsAsync(days.Select(d => d.Id).ToList(), ct);
        var at = imported.ToDictionary(i => i.CompetitionId, i => i.At);

        return days.Select(d =>
        {
            var org = d.OrgCompId ?? d.EventOrg;
            return new LogligRowsNightDay(d.Id, d.OrgCompId, d.EventOrg,
                org is int o ? logligByOrg.GetValueOrDefault(o) : null,
                siblings.TryGetValue(d.Id, out var s) ? s : null, at[d.Id]);
        }).ToList();
    }

    /// <summary>
    /// Помеченные «без :2053», по которым ночной обход после пометки ещё не прогонял шаг игроков. Одна попытка —
    /// потолок повторов, как 3 ночи у окна: старт, где страницы без ссылок на игроков, не будет обходиться каждую
    /// ночь. Аудит шага пишется на первый день compID, поэтому попытка засчитывается всем дням события.
    /// </summary>
    private async Task<List<int>> FlaggedNotTriedAsync(CancellationToken ct)
    {
        var marked = await db.Competitions.AsNoTracking()
            .Where(c => c.Loglig2053SkippedAt != null)
            .Select(c => new { c.Id, c.EventId, At = c.Loglig2053SkippedAt!.Value })
            .ToListAsync(ct);
        if (marked.Count == 0) return [];

        var from = marked.Min(m => m.At);
        var tries = (await db.AdminAudits.AsNoTracking()
                .Where(a => a.Action == LogligRowPlayerRules.AuditAction && a.ActorName == LogligRowsNightRules.ActorName
                            && a.EntityType == "Competition" && a.EntityId != null && a.CreatedAt >= from)
                .Select(a => new { a.EntityId, a.CreatedAt })
                .ToListAsync(ct))
            .Select(a => (Id: int.TryParse(a.EntityId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : 0, a.CreatedAt))
            .Where(a => a.Id > 0)
            .ToList();
        if (tries.Count == 0) return marked.Select(m => m.Id).ToList();

        // День → все дни его события (или он сам): попытка по compID события — попытка каждого его дня.
        var eventIds = marked.Select(m => m.EventId).OfType<int>().Distinct().ToList();
        var eventDays = (await db.Competitions.AsNoTracking()
                .Where(c => c.EventId != null && eventIds.Contains(c.EventId.Value))
                .Select(c => new { c.Id, EventId = c.EventId!.Value })
                .ToListAsync(ct))
            .GroupBy(c => c.EventId)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Id).ToHashSet());

        return marked
            .Where(m =>
            {
                var days = m.EventId is int e && eventDays.TryGetValue(e, out var set) ? set : [m.Id];
                return !tries.Any(t => t.CreatedAt >= m.At && days.Contains(t.Id));
            })
            .Select(m => m.Id)
            .ToList();
    }

    /// <summary>
    /// Р124: номер соседа на loglig у дней, затянутых кнопкой «Затянуть этот день». Он нигде, кроме
    /// аудита <see cref="SiblingDayPullService.AuditAction"/> (стадия imported), не хранится, а без него
    /// страниц дня не найти: у записи федерации номер другого дня.
    /// </summary>
    private async Task<Dictionary<int, int>> SiblingLogligIdsAsync(List<int> dayIds, CancellationToken ct)
    {
        var keys = dayIds.Select(id => id.ToString(CultureInfo.InvariantCulture)).ToList();
        var rows = await db.AdminAudits.AsNoTracking()
            .Where(a => a.Action == SiblingDayPullService.AuditAction && a.EntityType == "Competition"
                        && a.EntityId != null && keys.Contains(a.EntityId) && a.DetailsJson != null)
            .OrderBy(a => a.Id)
            .Select(a => new { a.EntityId, a.DetailsJson })
            .ToListAsync(ct);

        var result = new Dictionary<int, int>();
        foreach (var row in rows)
            if (SiblingLogligId(row.DetailsJson) is int loglig)
                result[int.Parse(row.EntityId!, CultureInfo.InvariantCulture)] = loglig;
        return result;
    }

    /// <summary>SiblingLogligId из подробностей аудита стадии imported, где день стал новым (NewCompetitionId).</summary>
    internal static int? SiblingLogligId(string? detailsJson)
    {
        if (string.IsNullOrWhiteSpace(detailsJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(detailsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("Stage", out var stage) || stage.GetString() != "imported") return null;
            // Аудит пишется и на день, который лежал (ExistingCompetitionId): у него свои страницы.
            if (!root.TryGetProperty("NewCompetitionId", out var created) || created.ValueKind != JsonValueKind.Number) return null;
            return root.TryGetProperty("SiblingLogligId", out var id) && id.ValueKind == JsonValueKind.Number
                ? id.GetInt32() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
