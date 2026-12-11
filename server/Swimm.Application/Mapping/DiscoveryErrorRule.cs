using Swimm.Application.Constants;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Какая строка «Входящих» с <c>LastError</c> — повод посмотреть (решение Влада 11.12.2026). Одно правило
/// для счётчика «Discovery с ошибкой» на дашборде и списка <c>/Admin/Competitions?filter=discovery-error</c>:
/// число на чипе обязано совпадать со списком за ним.
///
/// Не считаются:
/// - строка, которую человек пометил «нет результатов» («∅» не от разбора) — он её уже принял;
/// - старт, который ещё не начался (по Израилю) — «результаты не опубликованы» там не ошибка.
/// </summary>
public static class DiscoveryErrorRule
{
    public static bool NeedsAttention(
        string? lastError, DateTime? emptySourceAt, string? emptySourceBy, DateTime dateStart, DateTime nowUtc)
    {
        if (lastError is null) return false;
        if (emptySourceAt is not null && emptySourceBy != UnifiedSiteInfo.EmptySourceByParse) return false;
        return dateStart.Date <= IsraelTime.ToLocal(nowUtc).Date;
    }
}
