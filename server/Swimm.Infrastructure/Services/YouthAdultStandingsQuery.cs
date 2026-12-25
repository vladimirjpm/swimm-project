using Microsoft.EntityFrameworkCore;
using Swimm.Domain;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Два зачёта схемы <see cref="ClubPointDivisions.YouthAdult"/> по клубам: сумма очков юниоров и
/// взрослых, с разбивкой по полу — в том виде, в каком федерация печатает «ניקוד נוער/בוגרים סופי».
/// Только читает. Считает тем же <see cref="YouthAdultClubPoints"/>, что и общий зачёт, поэтому
/// сумма двух зачётов клуба равна его очкам в <c>ClubCompetitionStandings</c>.
/// </summary>
public static class YouthAdultStandingsQuery
{
    /// <summary>Очки клуба в одном зачёте: мужчины, женщины и всего (всего включает смешанные эстафеты).</summary>
    public sealed record ClubLine(int ClubId, string Club, int Male, int Female, int Total);

    /// <summary>Таблицы двух зачётов, каждая — по убыванию очков.</summary>
    public sealed record Tables(IReadOnlyList<ClubLine> Youth, IReadOnlyList<ClubLine> Adult);

    /// <summary>Посчитать оба зачёта по дням одного события правилом <paramref name="rule"/>.</summary>
    public static async Task<Tables> LoadAsync(
        IQueryable<ResultRecord> results, PointRuleClubs rule,
        IReadOnlyCollection<int> competitionIds, CancellationToken ct = default)
    {
        var rows = await results.AsNoTracking()
            .Where(r => competitionIds.Contains(r.CompetitionId))
            .Select(r => new
            {
                r.Id,
                r.CompetitionId,
                r.ClubId,
                Club = r.Club!.Name,
                r.StyleId,
                r.Distance,
                r.Gender,
                r.EventCategory,
                r.CompetitionDate,
                BirthYear = (int?)r.Swimmer!.BirthYear,
                // Тот же фильтр незачётных раундов, что у ContextClubPoints (Р34, Р43).
                Position = r.HeatType == "prelim" || r.HeatType == "extra" || r.Round == ResultRounds.FinalOpen
                    ? null : r.Position,
                r.TimeMillisecond,
                r.TimeFail,
                r.TimeFailNote,
                IsRelay = r.RelayId != null,
                r.Round,
                r.HeatType,
                r.AgeGroup,
            })
            .ToListAsync(ct);

        var byId = rows.ToDictionary(r => r.Id);
        var scored = new List<(int ClubId, string Club, string Gender, DivisionPoints Points)>();
        foreach (var day in rows.GroupBy(r => r.CompetitionId))
        {
            var points = YouthAdultClubPoints.PointsForSet(rule, day.Select(r => new ClubPointsContextRow(
                r.Id, $"{r.StyleId}|{r.Distance}|{r.Gender}", r.Distance, r.EventCategory,
                r.Position, r.TimeMillisecond, r.TimeFail, r.TimeFailNote, r.IsRelay,
                Age: r.BirthYear is { } born
                    ? SeasonMath.AgeInSeason(SeasonMath.StartYearOf(r.CompetitionDate), born) : null,
                Round: r.Round, HeatType: r.HeatType, AgeGroup: r.AgeGroup)));
            foreach (var (id, p) in points)
                if (p.Total > 0)
                    scored.Add((byId[id].ClubId, byId[id].Club, byId[id].Gender, p));
        }

        return new Tables(Table(scored, p => p.Youth), Table(scored, p => p.Adult));
    }

    private static List<ClubLine> Table(
        IEnumerable<(int ClubId, string Club, string Gender, DivisionPoints Points)> scored,
        Func<DivisionPoints, int> pick) =>
        scored.GroupBy(s => (s.ClubId, s.Club))
            .Select(g => new ClubLine(g.Key.ClubId, g.Key.Club,
                g.Where(s => s.Gender == "male").Sum(s => pick(s.Points)),
                g.Where(s => s.Gender == "female").Sum(s => pick(s.Points)),
                g.Sum(s => pick(s.Points))))
            .Where(l => l.Total > 0)
            .OrderByDescending(l => l.Total).ThenBy(l => l.Club, StringComparer.Ordinal)
            .ToList();
}
