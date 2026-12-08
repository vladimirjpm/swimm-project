namespace Swimm.Application.Abstractions;

/// <summary>Счёт правила за сутки: пропущено и отбито.</summary>
public sealed record ReadApiIpQuotaCount(string Rule, int Used, int Rejected);

/// <summary>Прирост счёта правила с прошлой записи.</summary>
public sealed record ReadApiIpQuotaDelta(DateOnly Day, string Rule, int Used, int Rejected);

/// <summary>
/// Суточный счёт лимитов по адресам (З3г, <see cref="Mapping.ReadApiIpQuotaRules"/>) в <c>Sys_ReadApiIpQuotaCounts</c>.
/// Пишет сайт пачкой раз в <see cref="Mapping.ReadApiIpQuotaRules.FlushInterval"/>, читают сайт при старте и /Admin/ApiProtection.
/// </summary>
public interface IReadApiIpQuotaStore
{
    /// <summary>Счёт всех правил за сутки.</summary>
    Task<IReadOnlyList<ReadApiIpQuotaCount>> LoadDayAsync(DateOnly day, CancellationToken ct = default);

    /// <summary>Прибавляет приросты (строки нет — заводит).</summary>
    Task AddAsync(IReadOnlyCollection<ReadApiIpQuotaDelta> deltas, CancellationToken ct = default);

    /// <summary>Удаляет счёт старше <paramref name="before"/>.</summary>
    Task PruneAsync(DateOnly before, CancellationToken ct = default);
}
