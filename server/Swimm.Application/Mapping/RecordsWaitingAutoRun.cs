using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Автозапуск прогона всех стран по пробе ожидающих (просьба Влада 17.12.2026). Проба дешёвая
/// (шесть запросов на ожидающую страну), полный прогон — полтора часа. Источник обновляет
/// национальные списки разом, поэтому ждать, пока проба увидит ВСЕ ожидающие, незачем: хватит
/// одной обновлённой строки, которой не было в прошлой пробе.
///
/// «Не было в прошлой» — защита от повтора: обновлённая строка остаётся «обновлённой» до Apply,
/// а Apply делает человек. Без сравнения джоб гонял бы полтора часа запросов каждые сутки, пока
/// дифф ждёт. Применённая строка из ожидающих выпадает сама и в сравнение не попадает.
/// Прогон только ставится в очередь: дифф и Apply — как у кнопки «Прогнать все страны».
/// </summary>
public static class RecordsWaitingAutoRun
{
    /// <summary>Выключатель в Admin/Settings (умолчание — включён).</summary>
    public const string SettingKey = "RecordsWaitingAutoRunEnabled";

    /// <summary>Хвост итога прогона records-check, когда прогон поставлен.</summary>
    public const string StartedSummary = "запущен прогон всех стран";

    /// <summary>
    /// Ставить ли прогон: проба состоялась и нашла строку, которой (с этим временем источника)
    /// не было в прошлой пробе. <paramref name="previous"/> null — проб ещё не было.
    /// </summary>
    public static bool ShouldRun(RecordsWaitingProbeResult? previous, RecordsWaitingProbeResult? current)
    {
        if (current is not { Error: null, Updated.Count: > 0 }) return false;
        if (previous is null) return true;

        var seen = previous.Updated.ToHashSet();
        return current.Updated.Any(u => !seen.Contains(u));
    }
}
