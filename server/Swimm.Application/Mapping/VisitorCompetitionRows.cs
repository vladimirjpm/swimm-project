using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Строки «люди по соревнованиям»: стартовый лист, протокол которого с тех пор загружен, — в строку самого
/// соревнования. Человек, смотревший в день загрузки и лист, и результаты, в такой строке посчитан дважды.
/// </summary>
public static class VisitorCompetitionRows
{
    public static IReadOnlyList<VisitorCompetition> Merge(IReadOnlyList<VisitorCompetition> rows, CompetitionVisitKeys keys) =>
        rows.GroupBy(r => (r.Day, Key: CompetitionVisitKeys.Id(r.Key, 's') is { } org
                && keys.ByOrgCompId.TryGetValue(org, out var known) ? known : r.Key))
            .Select(g => new VisitorCompetition(g.Key.Day, g.Key.Key, null, g.Sum(r => r.Humans), g.Sum(r => r.Israel)))
            .OrderByDescending(r => r.Day).ThenByDescending(r => r.Israel).ThenByDescending(r => r.Humans)
            .ToList();
}
