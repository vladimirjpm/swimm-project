using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Прогноз обращений расписаний к loglig и к :2053 на сутки вперёд (<see cref="LogligForecast"/>,
/// правила — <c>LogligForecastRules</c>). Только чтение: настройки, журнал задач, «Входящие» и замер
/// числа запросов за заход из телеметрии. Сбой телеметрии не бросает — строки остаются, без числа запросов.
/// </summary>
public interface ILogligForecastService
{
    /// <param name="refresh">Замер телеметрии мимо кэша.</param>
    Task<LogligForecast> GetAsync(bool refresh = false, CancellationToken ct = default);
}
