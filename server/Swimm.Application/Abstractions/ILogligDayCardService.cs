using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Карточка «loglig» дашборда /Admin (docs/plans/loglig-week-budget-plan.md §7): счётчик <c>Sys_Loglig2053Counts</c> за
/// прошедшие 7 суток и сегодня (по процессам), прогноз обязательных на 7 будущих суток, остаток и цвет. Только чтение.
/// Прогноз не посчитался — карточка всё равно отдаётся, с пометкой.
/// </summary>
public interface ILogligDayCardService
{
    Task<LogligDayCard> GetAsync(CancellationToken ct = default);
}
