namespace Swimm.Application.Mapping;

/// <summary>
/// Как фоновая задача start-list забирает посев (решение Влада 09.12.2026: «зачем читать все дисциплины,
/// если можно взять один общий файл SL»). Настройка <see cref="SettingKey"/>, переключатель — в панели
/// задачи на /Admin/Jobs, бейдж — в её строке. Кнопка «Затянуть» в /Admin/Competitions и CLI режим не
/// смотрят: ручной забор всегда полный.
/// </summary>
public static class StartListModes
{
    public const string SettingKey = "StartListMode";

    /// <summary>
    /// «Full SL»: общий лист дня — проверка, есть ли посев и изменился ли; изменился — обход страниц всех
    /// заплывов (настоящие id заплывов loglig, loglig-id пловцов, эстафеты). Десятки–сотни запросов к :2053.
    /// </summary>
    public const string Full = "full";

    /// <summary>
    /// «Just SL»: только общий лист за каждый день — заявки берутся из него же, как при ручной загрузке
    /// PDF. Пловец — по имени и году, заплыв — по номеру события, эстафет нет до результатов. 2–4 запроса.
    /// </summary>
    public const string Sheet = "sheet";

    public const string Default = Full;

    public static string Parse(string? value) =>
        value?.Trim().ToLowerInvariant() == Sheet ? Sheet : Full;

    public static string Label(string mode) => mode == Sheet ? "Just SL" : "Full SL";

    /// <summary>Коротко для переключателя в панели задачи.</summary>
    public static string Hint(string mode) => mode == Sheet
        ? "Только общий лист дня (SL): 2–4 запроса к :2053 на старт. Пловцы — по имени и году, эстафет до результатов нет."
        : "SL — проверка посева; изменился — страницы всех заплывов: loglig-id пловцов и эстафеты, но десятки–сотни запросов к :2053.";

    /// <summary>Переключатель для панели задачи на /Admin/Jobs.</summary>
    public static Dtos.JobModeSwitch Switch(string? stored)
    {
        var mode = Parse(stored);
        return new(SettingKey, mode, Label(mode), stored is null,
            [new(Sheet, Label(Sheet), Hint(Sheet)), new(Full, Label(Full), Hint(Full))]);
    }
}
