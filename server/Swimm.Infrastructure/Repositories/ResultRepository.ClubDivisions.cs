using Swimm.Application.Dtos;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Services;

namespace Swimm.Infrastructure.Repositories;

// Два клубных зачёта чемпионата «לנוער ובוגרים» (решение Влада 04.12.2026, docs/data-integrity.md
// И-72): юниоры и взрослые — как федерация печатает «ניקוד נוער/בוגרים סופי». Очки строк считает
// YouthAdultClubPoints (через ContextClubPoints), здесь — только сборка таблиц для overview
// (`club_divisions`). Разбивка очков строки протокола (`club_points_youth/adult`, для разбора
// клуба на табе Clubs) — в ApplyClubPointsAsync, той же загрузкой, что и её club_points.
public partial class ResultRepository
{
    /// <summary>
    /// Таблицы двух зачётов выборки overview. null — схема не у всех соревнований выборки
    /// (сумма зачёта с соревнованием без деления — уже не таблица федерации) или очков нет.
    /// Ключ клуба и текущее название — те же, что у <c>top_clubs</c> (<see cref="BuildClubSummary"/>).
    /// </summary>
    private async Task<OverviewClubDivisionsDto?> BuildOverviewClubDivisionsAsync(
        OverviewData data, List<PointRuleClubs> rules)
    {
        if (!rules.Any(r => r.DivisionScheme == ClubPointDivisions.YouthAdult)) return null;

        var clubRows = OverviewClubRows(data);
        var competitions = clubRows
            .Select(x => (x.Row.CompetitionId, x.Row.RuleId, x.Row.IsMasters, Date: DateOnly.FromDateTime(x.Row.CompetitionDate), x.Row.CountryId))
            .DistinctBy(c => c.CompetitionId)
            .ToList();
        if (competitions.Count == 0) return null;
        var allDivided = competitions.All(c => CompetitionRuleResolver.Resolve(rules, c.RuleId, c.IsMasters, c.Date, c.CountryId)
            ?.DivisionScheme == ClubPointDivisions.YouthAdult);
        if (!allDivided) return null;

        var points = await ContextClubPoints.LoadDivisionsAsync(
            _db.Results, rules, competitions.Select(c => c.CompetitionId).ToList(), data.HomeCountryId);

        var scored = clubRows
            .Select(x => (x.Gender, x.Row, Club: FirstNonEmpty(x.Row.ClubName, x.Row.RelayTeamName, x.Row.ClubNameEn),
                Points: points.GetValueOrDefault(x.Row.Id)))
            .Where(x => x.Club is not null && x.Points.Total > 0)
            .ToList();
        if (scored.Count == 0) return null;

        List<OverviewClubDivisionLineDto> Table(Func<DivisionPoints, int> pick) => scored
            .GroupBy(x => x.Club!)
            .Select(g => new OverviewClubDivisionLineDto
            {
                Club = g.Key,
                ClubId = g.Select(x => x.Row.ClubId).FirstOrDefault(id => id > 0),
                ClubNow = g.Select(x => x.Row.ClubNow).FirstOrDefault(n => n != null && n != g.Key),
                Men = g.Where(x => x.Gender == "male").Sum(x => pick(x.Points)),
                Women = g.Where(x => x.Gender == "female").Sum(x => pick(x.Points)),
                Points = g.Sum(x => pick(x.Points)),
            })
            .Where(l => l.Points > 0)
            .OrderByDescending(l => l.Points).ThenBy(l => l.Club, StringComparer.Ordinal)
            .ToList();

        return new OverviewClubDivisionsDto
        {
            Scheme = ClubPointDivisions.YouthAdult,
            Youth = Table(p => p.Youth),
            Adult = Table(p => p.Adult),
        };
    }
}
