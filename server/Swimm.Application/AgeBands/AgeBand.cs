namespace Swimm.Application.AgeBands;

/// <summary>
/// Возрастная полоса клубного зачёта — строка таблицы <c>Categories</c>, у которой задан
/// <c>MinAge</c> (решение Влада 28.11.2026: источник правды один — таблица категорий, вторых
/// констант в коде нет). Категории без возраста (Maccabiah, Age 8-99) полосой не бывают.
/// </summary>
/// <param name="Key">Ключ категории (<c>results-youth-team</c>) — он же значение <c>?ageBand=</c>.</param>
/// <param name="Name">Название категории («Young», «Masters») — для подписи открытой полосы.</param>
/// <param name="MinAge">Низ полосы, возраст в сезоне включительно.</param>
/// <param name="MaxAge">Верх полосы включительно; null — открыта сверху.</param>
public sealed record AgeBand(string Key, string Name, int MinAge, int? MaxAge);
