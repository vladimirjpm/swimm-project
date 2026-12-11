using Microsoft.EntityFrameworkCore;
using Swimm.Application.Constants;
using Swimm.Application.Validation;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Р141: база для <see cref="ProtocolDateRule"/> — день по календарю федерации
/// (<c>Sys_DiscoveredCompetitions</c>) и дни заплывов старт-листа (<c>CompetitionEntries</c>).
/// Одна функция на превью и импорт, чтобы они не разошлись (правило 1 data-integrity).
/// </summary>
public static class ProtocolDateGuard
{
    public static async Task<ProtocolDateFinding?> DetectAsync(
        SwimmDbContext db, int orgCompId, IEnumerable<string?> fileDates, CancellationToken ct = default)
    {
        var dates = fileDates.Select(d => d?.Trim()).Where(d => !string.IsNullOrEmpty(d)).Distinct().ToList();
        if (dates.Count != 1) return null;

        var calendar = await db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => d.OrgCompId == orgCompId)
            .Select(d => new { d.DateStart, d.DateEnd })
            .FirstOrDefaultAsync(ct);
        if (calendar is null) return null;

        var heatStarts = await db.CompetitionEntries.AsNoTracking()
            .Where(e => e.OrgCompId == orgCompId && e.HeatStartAt != null)
            .Select(e => e.HeatStartAt!.Value)
            .Distinct()
            .ToListAsync(ct);
        if (heatStarts.Count == 0) return null;

        // Календарный день в Sys_DiscoveredCompetitions лежит полуночью UTC — берём его как дату,
        // без перевода в пояс. Момент заплыва, наоборот, настоящий UTC: день — по местным часам.
        return ProtocolDateRule.Detect(dates, calendar.DateStart, calendar.DateEnd,
            heatStarts.Select(IsraelTime.ToLocal));
    }
}
