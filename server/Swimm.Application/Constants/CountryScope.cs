namespace Swimm.Application.Constants;

/// <summary>
/// Фильтр страны на витрине (решение Влада 21.12.2026, Р142): сайт общий, страна — фильтр.
///
/// Параметр <c>country</c> ручек: не задан — «своя» страна (Израиль), <c>all</c> — без отбора,
/// иначе код alpha-3. ⚠ У «своей» страны отбор шире равенства: почти все израильские
/// соревнования лежат БЕЗ страны (365 из 387 на 21.12.2026 — страну начали ставить поздно),
/// поэтому «Израиль» = код ISR ИЛИ страна не задана. Отбор идёт по стране СОРЕВНОВАНИЯ, а не
/// пловца: иностранцы на Маккабиаде остаются в израильских списках, как и раньше.
/// </summary>
public static class CountryScope
{
    /// <summary>Значение параметра «без отбора».</summary>
    public const string All = "all";

    /// <summary>
    /// Ключ отбора из параметра ручки: <c>null</c> — без отбора, иначе код alpha-3.
    /// Пустой параметр — своя страна.
    /// </summary>
    public static string? Key(string? country)
    {
        var code = CountryCodes.Normalize(country);
        if (code.Length == 0) return CountryCodes.Israel;
        return string.Equals(code, All, StringComparison.OrdinalIgnoreCase) ? null : code;
    }

    /// <summary>То же для старых ручек, где пустой параметр значил «без отбора» (их контракт не меняем).</summary>
    public static string? KeyOrAll(string? country) =>
        string.IsNullOrWhiteSpace(country) ? null : Key(country);

    /// <summary>Часть ключа кэша.</summary>
    public static string CacheKey(string? key) => key ?? All;

    public static bool IsHome(string? key) =>
        string.Equals(key, CountryCodes.Israel, StringComparison.OrdinalIgnoreCase);

    /// <summary>Подходит ли соревнование с таким кодом страны (пусто — не задана) под ключ отбора.</summary>
    public static bool Matches(string? key, string? competitionCountryCode)
    {
        if (key is null) return true;
        var code = CountryCodes.Normalize(competitionCountryCode);
        if (code.Length == 0) return IsHome(key);
        return string.Equals(code, key, StringComparison.OrdinalIgnoreCase);
    }
}
