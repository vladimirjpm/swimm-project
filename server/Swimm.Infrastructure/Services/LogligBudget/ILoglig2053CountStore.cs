namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// Счётчик <c>Sys_Loglig2053Counts</c> (docs/plans/loglig-week-budget-plan.md §4). Свой интерфейс внутри Infrastructure:
/// пишут и читают его только потолок дня и писатель (тесты подставляют фейк); карточке дашборда (шаг 1г) — свой сервис чтения.
/// </summary>
public interface ILoglig2053CountStore
{
    /// <summary>Прибавить пачку: строка на ключ, <c>ON CONFLICT … DO UPDATE SET "Requests" = … + EXCLUDED…</c>.</summary>
    Task AddAsync(IReadOnlyCollection<Loglig2053CountDelta> deltas, CancellationToken ct = default);

    /// <summary>Сколько запросов процесса ушло в сеть за сутки — по всем задачам, видам и уровням.</summary>
    Task<int> SumRequestsAsync(DateOnly day, string process, CancellationToken ct = default);

    /// <summary>То же по видам (строкам таблицы «вид × уровень»): вид → запросов за сутки.</summary>
    Task<IReadOnlyDictionary<string, int>> SumByKindAsync(DateOnly day, string process, CancellationToken ct = default);

    /// <summary>Удалить строки старше <paramref name="before"/> (не включая её).</summary>
    Task PruneAsync(DateOnly before, CancellationToken ct = default);
}

/// <summary>Прирост одной строки счётчика (ключ — первые пять полей).</summary>
public sealed record Loglig2053CountDelta(
    DateOnly Day, string Process, string Job, string Kind, int Level,
    int Requests, int Refused429, int CapRefused, int Cap)
{
    public (DateOnly, string, string, string, int) Key => (Day, Process, Job, Kind, Level);
}
