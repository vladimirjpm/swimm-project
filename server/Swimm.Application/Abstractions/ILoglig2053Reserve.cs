namespace Swimm.Application.Abstractions;

/// <summary>
/// Резерв заборам: сколько обязательных запросов к <c>loglig.com:2053</c> расписание этого процесса ещё сделает сегодня
/// (docs/plans/loglig-week-budget-plan.md §3, §6). Необязательный запрос идёт, только пока <c>ушло + резерв &lt; потолок</c>.
/// Спрашивается, только если в процессе идут заборы (<c>Loglig2053Process.RunsPulls</c>); иначе резерв 0.
/// Настоящий прогноз — шаг 1в; до него — заглушка «0». Сбой (исключение) потолок трактует как «резерв = потолок»:
/// необязательное не идёт, заборы идут.
/// </summary>
public interface ILoglig2053Reserve
{
    Task<int> TodayAsync(CancellationToken ct);
}
