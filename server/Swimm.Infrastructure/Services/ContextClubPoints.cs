using Microsoft.EntityFrameworkCore;
using Swimm.Domain;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Клубные очки правил «по заплыву целиком» (<see cref="PointRulesClubsScoring.NeedsContext"/>,
/// схема Красного моря) для мест, которые считают очки построчно: зачёт Overview, очки строк
/// протокола, материализованный зачёт, лучшие пловцы клуба.
///
/// Вызывающему мало своих строк: абсолютное место и размер категории зависят от ВСЕХ участников
/// заплыва, а у него бывает страница протокола или один клуб. Поэтому соревнования с таким
/// правилом догружаются целиком — отдельным запросом и только когда такое правило вообще есть
/// (их единицы), — и вызывающий берёт очки строки отсюда по её Id вместо
/// <see cref="PointRulesClubsScoring.RelayPointsFor"/>.
/// </summary>
public static class ContextClubPoints
{
    private static readonly IReadOnlyDictionary<long, int> Empty = new Dictionary<long, int>();

    /// <summary>Id соревнований из набора, чьё правило (привязка важнее подбора) требует контекста.</summary>
    public static IReadOnlyCollection<int> CompetitionsNeedingContext(
        IReadOnlyCollection<PointRuleClubs> rules,
        IEnumerable<(int CompetitionId, int? RuleId, bool IsMasters, DateOnly Date, int? CountryId)> competitions)
    {
        if (!rules.Any(PointRulesClubsScoring.NeedsContext)) return [];
        return competitions
            .Where(c => PointRulesClubsScoring.NeedsContext(
                CompetitionRuleResolver.Resolve(rules, c.RuleId, c.IsMasters, c.Date, c.CountryId)))
            .Select(c => c.CompetitionId)
            .ToHashSet();
    }

    /// <summary>Очки всех строк указанных соревнований: Id строки → очки.</summary>
    /// <param name="homeCountryId">Своя страна (<see cref="HomeCountry.IdAsync"/>) — для соревнований без страны.</param>
    public static async Task<IReadOnlyDictionary<long, int>> LoadAsync(
        IQueryable<ResultRecord> results, IReadOnlyCollection<PointRuleClubs> rules,
        IReadOnlyCollection<int> competitionIds, int? homeCountryId, CancellationToken ct = default)
    {
        if (competitionIds.Count == 0) return Empty;
        return (await LoadWithDivisionsAsync(results, rules, competitionIds, homeCountryId, ct)).Points;
    }

    /// <summary>
    /// Очки строк по ДВУМ зачётам — у соревнований, чьё правило делит зачёт по схеме
    /// <see cref="ClubPointDivisions.YouthAdult"/> (чемпионат «לנוער ובוגרים», И-72): Id строки →
    /// (юниоры, взрослые). Остальные соревнования набора в словарь не попадают.
    /// </summary>
    public static async Task<IReadOnlyDictionary<long, DivisionPoints>> LoadDivisionsAsync(
        IQueryable<ResultRecord> results, IReadOnlyCollection<PointRuleClubs> rules,
        IReadOnlyCollection<int> competitionIds, int? homeCountryId, CancellationToken ct = default) =>
        (await LoadWithDivisionsAsync(results, rules, competitionIds, homeCountryId, ct)).Divisions;

    /// <summary>Очки строк и разбивка по зачётам — одной загрузкой.</summary>
    /// <param name="Points">Id строки → очки (у схемы с делением — сумма зачётов).</param>
    /// <param name="Divisions">Id строки → (юниоры, взрослые); только соревнования со схемой
    /// <see cref="ClubPointDivisions.YouthAdult"/>. Сумма пары равна очкам строки в <paramref name="Points"/>.</param>
    public sealed record Loaded(IReadOnlyDictionary<long, int> Points, IReadOnlyDictionary<long, DivisionPoints> Divisions);

    /// <summary>
    /// Очки строк указанных соревнований вместе с разбивкой по зачётам — для мест, которым
    /// нужно и то и другое (строки протокола), без второй загрузки соревнования целиком.
    /// </summary>
    public static async Task<Loaded> LoadWithDivisionsAsync(
        IQueryable<ResultRecord> results, IReadOnlyCollection<PointRuleClubs> rules,
        IReadOnlyCollection<int> competitionIds, int? homeCountryId, CancellationToken ct = default)
    {
        var points = new Dictionary<long, int>();
        var divisions = new Dictionary<long, DivisionPoints>();
        if (competitionIds.Count == 0) return new Loaded(points, divisions);

        foreach (var (rule, set) in await LoadSetsAsync(results, rules, competitionIds, homeCountryId, ct))
        {
            if (rule.DivisionScheme == ClubPointDivisions.YouthAdult)
            {
                // Тот же расчёт, что внутри PointRulesClubsScoring.PointsForSet, — один раз на оба вида.
                foreach (var (id, p) in YouthAdultClubPoints.PointsForSet(rule, set))
                {
                    divisions[id] = p;
                    points[id] = p.Total;
                }
                continue;
            }

            foreach (var (id, p) in PointRulesClubsScoring.PointsForSet(rule, set)) points[id] = p;
        }

        return new Loaded(points, divisions);
    }

    /// <summary>Строки каждого соревнования набора вместе с его правилом (только правила «по заплыву целиком»).</summary>
    private static async Task<List<(PointRuleClubs Rule, List<ClubPointsContextRow> Rows)>> LoadSetsAsync(
        IQueryable<ResultRecord> results, IReadOnlyCollection<PointRuleClubs> rules,
        IReadOnlyCollection<int> competitionIds, int? homeCountryId, CancellationToken ct)
    {
        var rows = await results.AsNoTracking()
            .Where(r => competitionIds.Contains(r.CompetitionId))
            .Select(r => new
            {
                r.Id,
                r.CompetitionId,
                r.StyleId,
                r.Distance,
                r.Gender,
                r.EventCategory,
                // Тот же фильтр незачётных раундов, что у построчного расчёта (Р34, Р43).
                Position = r.HeatType == "prelim" || r.HeatType == "extra" || r.Round == ResultRounds.FinalOpen
                    ? null : r.Position,
                Awarding = r.HeatType != "prelim" && r.HeatType != "extra",
                r.TimeMillisecond,
                r.TimeFail,
                r.TimeFailNote,
                IsRelay = r.RelayId != null,
                r.Competition.IsMasters,
                RuleId = r.Competition.PointRuleClubsId,
                CountryId = r.Competition.CountryId,
                r.CompetitionDate,
                r.Swimmer.BirthYear,
                r.Round,
                r.HeatType,
                r.AgeGroup,
            })
            .ToListAsync(ct);

        var sets = new List<(PointRuleClubs, List<ClubPointsContextRow>)>();
        foreach (var competition in rows.GroupBy(r => r.CompetitionId))
        {
            var head = competition.First();
            var rule = CompetitionRuleResolver.Resolve(
                rules, head.RuleId, head.IsMasters, DateOnly.FromDateTime(head.CompetitionDate),
                HomeCountry.Effective(head.CountryId, homeCountryId));
            if (rule is null || !PointRulesClubsScoring.NeedsContext(rule)) continue;

            sets.Add((rule, competition.Select(r => new ClubPointsContextRow(
                r.Id, $"{r.StyleId}|{r.Distance}|{r.Gender}", r.Distance, r.EventCategory,
                r.Position, r.TimeMillisecond, r.TimeFail, r.TimeFailNote, r.IsRelay, r.Awarding,
                SeasonMath.AgeInSeason(SeasonMath.StartYearOf(r.CompetitionDate), r.BirthYear),
                r.Round, r.HeatType, r.AgeGroup)).ToList()));
        }

        return sets;
    }
}
