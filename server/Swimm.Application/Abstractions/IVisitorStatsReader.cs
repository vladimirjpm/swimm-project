using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Посетители прод-сайта за неделю из телеметрии (см. <see cref="VisitorStats"/>). Только чтение, только
/// там, где есть админка. Сбой Azure не бросает — возвращает состояние подключения с текстом, как
/// <see cref="IAppInsightsReader"/>.
/// </summary>
public interface IVisitorStatsReader
{
    /// <param name="refresh">Мимо кэша (удачный ответ кэшируется на 2 минуты).</param>
    Task<VisitorStats> GetAsync(bool refresh = false, CancellationToken ct = default);
}
