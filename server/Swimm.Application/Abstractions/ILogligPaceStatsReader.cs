using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Статистика обращений к loglig за неделю из телеметрии (см. <see cref="LogligPaceStats"/>).
/// Только чтение, только там, где есть админка. Сбой Azure не бросает — возвращает состояние
/// подключения с текстом, как <see cref="IAppInsightsReader"/>.
/// </summary>
public interface ILogligPaceStatsReader
{
    /// <param name="refresh">Мимо кэша (удачный ответ кэшируется на 2 минуты).</param>
    Task<LogligPaceStats> GetAsync(bool refresh = false, CancellationToken ct = default);
}
