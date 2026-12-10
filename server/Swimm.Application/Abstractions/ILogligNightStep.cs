using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Шаг ночи :2053 (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §7): одна строка таблицы «вид × уровень» —
/// <c>club-new</c>, <c>heat-pages</c>, <c>gender-card</c>, <c>verify</c>, <c>scale</c>. Раннер (<see cref="ILogligRowsNightRunner"/>)
/// спрашивает у счёта дня остаток вида (<see cref="ILoglig2053Budget.RoomAsync"/>) и отдаёт его шагу; шаг тратит не больше
/// и сам ведёт свои элементы очереди. Пометку цели (<see cref="Loglig2053Purpose"/>) и наблюдение за отказом
/// (<see cref="Loglig2053Stop"/>) ставит раннер.
/// </summary>
public interface ILogligNightStep
{
    /// <summary>Строка таблицы (<see cref="Loglig2053Rows"/>).</summary>
    string Row { get; }

    /// <param name="room">Сколько запросов можно потратить (&gt; 0).</param>
    Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct);
}
