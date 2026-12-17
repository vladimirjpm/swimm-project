using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Автозапуск прогона всех стран по пробе ожидающих (просьба Влада 17.12.2026). Проба дешёвая
/// (шесть запросов на ожидающую страну), полный прогон — полтора часа. Источник обновляет
/// национальные списки разом, поэтому ждать, пока проба увидит ВСЕ ожидающие, незачем: хватит
/// одной обновлённой строки, которой не было в прошлой пробе.
///
/// Пробует и запускает НЕ обязательно один процесс: проба идёт там, где расписание records-check
/// (прод или ProdAdmin), а очередь прогона живёт только с админкой. Поэтому проба лишь ставит
/// отметку <see cref="RecordsWaitingProbeResult.FreshAt"/> «новая находка с такого-то времени»,
/// а ProdAdmin, когда открыт, сверяет её с журналом: полного прогона после отметки не было —
/// ставит его. Отметка переносится из пробы в пробу, пока находка та же, — строка остаётся
/// «обновлённой» до Apply, и без этого джоб гонял бы прогон каждые сутки.
/// Прогон только ставится в очередь: дифф и Apply — как у кнопки «Прогнать все страны».
/// </summary>
public static class RecordsWaitingAutoRun
{
    /// <summary>Выключатель в Admin/Settings (умолчание — включён).</summary>
    public const string SettingKey = "RecordsWaitingAutoRunEnabled";

    /// <summary>Хвост итога прогона records-check, когда проба нашла новое.</summary>
    public const string FreshSummary = "новая находка — нужен прогон всех стран";

    /// <summary>
    /// В пробе есть строка, которой (с этим временем источника) не было в прошлой.
    /// <paramref name="previous"/> null — проб ещё не было.
    /// </summary>
    public static bool IsNewFinding(RecordsWaitingProbeResult? previous, RecordsWaitingProbeResult? current)
    {
        if (current is not { Error: null, Updated.Count: > 0 }) return false;
        if (previous is null) return true;

        var seen = previous.Updated.ToHashSet();
        return current.Updated.Any(u => !seen.Contains(u));
    }

    /// <summary>
    /// Отметка для новой пробы: новая находка — время этой пробы; находка прежняя — отметка
    /// прошлой; обновлённых нет или проба упала — null.
    /// </summary>
    public static DateTime? FreshAt(RecordsWaitingProbeResult? previous, RecordsWaitingProbeResult current)
    {
        if (current is not { Error: null, Updated.Count: > 0 }) return null;
        return IsNewFinding(previous, current) ? current.CheckedAt : previous?.FreshAt;
    }

    /// <summary>
    /// Ставить ли прогон: у последней пробы есть отметка, полного прогона стран после неё не было
    /// (<paramref name="lastFullRunAt"/> — последняя попытка из журнала <c>worldrecords-countries</c>)
    /// и этот процесс её ещё не отрабатывал (<paramref name="handled"/> — защита от круга, если
    /// прогон падает, не дойдя до журнала).
    /// </summary>
    public static bool ShouldRun(RecordsWaitingProbeResult? probe, DateTime? lastFullRunAt, DateTime? handled) =>
        probe is { Error: null, Updated.Count: > 0, FreshAt: { } fresh }
        && fresh != handled
        && (lastFullRunAt is null || lastFullRunAt < fresh);
}
