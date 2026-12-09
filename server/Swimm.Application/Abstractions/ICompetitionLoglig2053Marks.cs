namespace Swimm.Application.Abstractions;

/// <summary>
/// Пометка «затянуто без loglig.com:2053» (<c>Competitions.Loglig2053SkippedAt</c>, 09.12.2026): что импорт
/// или ночной обход не добрали из-за выключателя, чтобы потом перезатянуть с открытым :2053.
/// </summary>
public interface ICompetitionLoglig2053Marks
{
    /// <summary>Пометить соревнования (у уже помеченных время не меняется). Возвращает, сколько помечено впервые.</summary>
    Task<int> MarkAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct = default);

    /// <summary>Помеченные, свежие сверху.</summary>
    Task<IReadOnlyList<Loglig2053SkippedCompetition>> ListAsync(CancellationToken ct = default);
}

/// <summary>Соревнование, затянутое без :2053: id, название, дата как в протоколе, compID, когда помечено.</summary>
public sealed record Loglig2053SkippedCompetition(int Id, string Name, string Date, int? OrgCompId, DateTime SkippedAt);
