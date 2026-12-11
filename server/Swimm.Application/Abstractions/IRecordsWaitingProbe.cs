using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Проба ожидающих стран — хвост расписания <c>records-check</c> (решение Влада 11.12.2026):
/// сходить в источник за странами из <see cref="ICountryRecordsBehindWorldQuery"/> и узнать,
/// обновил ли он их национальные рекорды. Только смотрит: ничего не применяет, в <c>Records</c>
/// и в журнал свежести не пишет.
/// </summary>
public interface IRecordsWaitingProbe
{
    /// <summary>
    /// Не бросает ничего, кроме отмены: сбой источника или базы — итог с <c>Error</c>, чтобы
    /// проба не уронила прогон records-check, который уже проверил источники.
    /// </summary>
    Task<RecordsWaitingProbeOutcome> RunAsync(CancellationToken ct = default);
}
