using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Заголовок User-Agent запроса пробы темпа :2053 (настройка <see cref="SettingKey"/>, решение Влада 16.12.2026). Наши
/// клиенты loglig User-Agent не шлют вовсе (умолчание .NET); гипотеза — защита перед loglig считает запросы без
/// User-Agent ботом и режет жёстче. Проба сравнивает два режима: сперва <see cref="Neutral"/> (умолчание), потом
/// <see cref="None"/> — без заголовка, как весь наш трафик сейчас. Выдавать себя за браузер, чтобы обойти защиту
/// loglig, — не делаем: такого варианта нет.
/// </summary>
public static class Loglig2053ProbeUserAgent
{
    public const string SettingKey = "Loglig2053ProbeUserAgent";

    /// <summary>Нейтральный User-Agent <see cref="NeutralValue"/>. Умолчание; пустое и незнакомое значение — тоже он.</summary>
    public const string Neutral = "neutral";

    /// <summary>Без User-Agent — как остальные запросы к loglig.</summary>
    public const string None = "none";

    /// <summary>
    /// Единственное место строки. Нейтральный: не называет SwimHub, без адреса и не браузер — форма роботов
    /// «Mozilla/5.0 (compatible; Имя/версия)», по которой видно, что это программа. Строку настоящего браузера
    /// намеренно не предлагаем.
    /// </summary>
    public const string NeutralValue = "Mozilla/5.0 (compatible; SwimStats/1.0)";

    public static readonly IReadOnlyList<string> All = [Neutral, None];

    /// <summary>Допустимое значение настройки — только из списка (не свободный текст).</summary>
    public static bool IsValid(string? value) => value is Neutral or None;

    /// <summary>Режим из значения настройки; пусто и незнакомое — <see cref="Neutral"/> (умолчание).</summary>
    public static string Parse(string? value) => value?.Trim() == None ? None : Neutral;

    /// <summary>Текущий режим по настройкам.</summary>
    public static string Current(ISettingsService settings) => Parse(settings.Get(SettingKey)?.Value);

    /// <summary>Значение заголовка для режима; null — заголовок не ставить.</summary>
    public static string? HeaderFor(string mode) => mode == None ? null : NeutralValue;
}
