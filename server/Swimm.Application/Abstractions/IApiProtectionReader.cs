using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Защита читающего API от выкачки: клиенты, отказы 429, подозрительные — из записей сайта в Log Analytics
/// (страница /Admin/ApiProtection). Только чтение, только там, где есть админка. Сбой Azure не бросает —
/// возвращает состояние подключения с текстом, как <see cref="IVisitorStatsReader"/>.
/// </summary>
public interface IApiProtectionReader
{
    /// <param name="range">Период (1 ч / 24 ч / 7 дней, см. <see cref="AppInsightsRanges"/>).</param>
    /// <param name="refresh">Мимо кэша (удачный ответ кэшируется на 2 минуты, отдельно по периодам).</param>
    Task<ApiProtectionOverview> GetOverviewAsync(TimeSpan range, bool refresh = false, CancellationToken ct = default);
}
