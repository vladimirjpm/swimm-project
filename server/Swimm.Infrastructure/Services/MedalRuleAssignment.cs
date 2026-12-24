using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Привязывает правило «по медалям» (<see cref="ClubScoringMethods.Medals"/>) к зарубежному
/// событию, у которого клубных очков взять неоткуда (решение Влада 24.12.2026): правила у страны
/// нет, либо оно складывает очки пловцов из протокола, а протокол их не напечатал.
///
/// Решается по СОБЫТИЮ целиком — у его дней зачёт один. Своей страны не касается. Правило, которое
/// поставил человек, не трогает; своё снимает само, если очки в протоколе потом появились.
/// Зовёт <see cref="CompetitionRecalculationService"/> — после импорта и любой правки.
/// </summary>
public static class MedalRuleAssignment
{
    /// <param name="competitionIds">Все дни одного события.</param>
    public static async Task ApplyAsync(
        SwimmDbContext db, IReadOnlyCollection<int> competitionIds, CancellationToken ct = default)
    {
        var homeCountryId = await HomeCountry.IdAsync(db.Countries, ct);
        var days = await db.Competitions.Where(c => competitionIds.Contains(c.Id)).ToListAsync(ct);
        if (days.Count == 0 || days.Any(d => d.CountryId is null || d.CountryId == homeCountryId)) return;

        var rules = await db.PointRulesClubs.AsNoTracking().ToListAsync(ct);
        var medalRule = rules
            .Where(r => ClubScoringMethods.IsMedals(r.ScoringMethod))
            .OrderByDescending(r => r.EffectiveFrom)
            .FirstOrDefault();
        if (medalRule is null) return;

        // Хоть один день с другим правилом — зачёт события выбрал человек.
        if (days.Any(d => d.PointRuleClubsId is int id && id != medalRule.Id)) return;

        int? target = days.Any(d => d.IsAward) && await HasNoPointsAsync(db, competitionIds, days, rules, ct)
            ? medalRule.Id
            : null;
        if (days.All(d => d.PointRuleClubsId == target)) return;

        foreach (var day in days) day.PointRuleClubsId = target;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Правило, которое досталось бы дням само, очков не даёт ни одному из них.</summary>
    private static async Task<bool> HasNoPointsAsync(
        SwimmDbContext db, IReadOnlyCollection<int> competitionIds, IReadOnlyCollection<Competition> days,
        IReadOnlyCollection<PointRuleClubs> rules, CancellationToken ct)
    {
        var defaults = days
            .Select(d => CompetitionRuleResolver.SelectByDate(rules, d.IsMasters, ParseDate(d.Date), d.CountryId))
            .OfType<PointRuleClubs>()
            .ToList();
        if (defaults.Any(r => !ClubScoringMethods.IsSwimmerPoints(r.ScoringMethod))) return false;

        return defaults.Count == 0
            || !await db.Results.AnyAsync(r => competitionIds.Contains(r.CompetitionId) && r.SeriesPoints > 0, ct);
    }

    private static DateOnly ParseDate(string? date) =>
        DateOnly.TryParseExact(date, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : DateOnly.MinValue;
}
