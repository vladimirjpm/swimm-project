using Microsoft.Extensions.DependencyInjection;
using Swimm.Application.Abstractions;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// Резерв заборам у потолка дня (docs/plans/loglig-week-budget-plan.md §3): обязательные запросы к :2053, которые
/// расписание ещё сделает сегодня, — сегодняшняя строка прогноза по дням (<see cref="ILogligDayForecastService"/>, только
/// то, что впереди). Синглтон, как и <see cref="Loglig2053DayBudget"/>; прогнозу нужен scoped DbContext — поэтому свой
/// скоуп на вызов (прогноз сам кэшируется на 5 минут). Исключения не глотаются: бюджет трактует сбой как
/// «резерв = потолок» (необязательное не идёт, заборы идут).
/// </summary>
public sealed class Loglig2053ForecastReserve(IServiceScopeFactory scopes) : ILoglig2053Reserve
{
    public async Task<int> TodayAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var forecast = await scope.ServiceProvider.GetRequiredService<ILogligDayForecastService>().GetDaysAsync(1, ct);
        return forecast.RemainingToday.Total;
    }
}
