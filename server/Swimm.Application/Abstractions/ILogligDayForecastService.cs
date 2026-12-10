using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Прогноз обязательных запросов к <c>loglig.com:2053</c> по дням (docs/plans/loglig-week-budget-plan.md §6): SL,
/// регламент, зачёт, программа, проба — по дню (дата по Израилю), сегодня — только то, что ещё впереди. Только база
/// («Входящие», журнал заборов, настройки, сохранённые регламенты), без телеметрии — работает и на проде. Результат
/// кэшируется в памяти на 5 минут; сбой базы — исключение (не кэшируется): потолок дня трактует его как «резерв = потолок».
/// </summary>
public interface ILogligDayForecastService
{
    /// <param name="days">Сколько дней от сегодняшнего (1..31).</param>
    Task<LogligDaysForecast> GetDaysAsync(int days, CancellationToken ct = default);
}
