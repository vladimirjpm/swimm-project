using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Ночная служба <see cref="JobNames.LogligRowsNight"/>: кого обойти. Только база, без сети.
/// </summary>
public interface ILogligRowsNightService
{
    /// <summary>
    /// Дни, затянутые за последние <see cref="LogligRowsNightRules.LookbackDays"/> дня, у которых есть
    /// личные строки и ни у одной нет игрока loglig, — сырьё для <see cref="LogligRowsNightRules.Plan"/>.
    /// Плюс помеченные «затянуто без :2053» (<c>Competitions.Loglig2053SkippedAt</c>) с теми же условиями — вне
    /// окна, одна попытка ночью после пометки (10.12.2026).
    /// </summary>
    Task<IReadOnlyList<LogligRowsNightDay>> PendingDaysAsync(DateTime nowUtc, CancellationToken ct = default);
}

/// <summary>
/// Ночь :2053 (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §7): постановка в очередь (без сети), затем шаги
/// (<see cref="ILogligNightStep"/>) в порядке таблицы «вид × уровень», каждый — не больше остатка своего вида. Первый
/// отказ потолка или 429 обрывает ночь. Отмена — наружу.
/// </summary>
public interface ILogligRowsNightRunner
{
    /// <param name="dryRun">Без сети: постановка и что сделала бы ночь при нынешнем остатке (CLI <c>--loglig-night --dry-run</c>).</param>
    Task<LogligNightReport> RunAsync(CancellationToken ct = default, bool dryRun = false);

    /// <summary>Только постановка в очередь — без сети (уровень 1 и CLI <c>--loglig-night-enqueue</c>).</summary>
    Task<LogligNightEnqueueReport> EnqueueAsync(CancellationToken ct = default);
}
