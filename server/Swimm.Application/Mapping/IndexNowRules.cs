using System.Text.RegularExpressions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Правила протокола IndexNow (indexnow.org): ключ, адрес файла ключа, пределы запроса.
/// Ключ — не пароль: он лежит на сайте открытым файлом <c>/{ключ}.txt</c> и доказывает только,
/// что запрос прислал владелец сайта. Поэтому он в appsettings.json, а не в секретах.
/// </summary>
public static partial class IndexNowRules
{
    public const string EnabledKey = "IndexNow:Enabled";
    public const string KeyKey = "IndexNow:Key";

    /// <summary>Общая точка приёма: раздаёт адреса всем поисковикам-участникам (Bing, Yandex, Naver…).</summary>
    public const string Endpoint = "https://api.indexnow.org/indexnow";

    /// <summary>Предел протокола на один запрос.</summary>
    public const int MaxUrls = 10_000;

    /// <summary>Ключ по протоколу: 8–128 знаков, латиница, цифры и дефис.</summary>
    public static bool IsValidKey(string? key) => key is not null && KeyRx().IsMatch(key);

    /// <summary>Путь файла ключа от корня сайта.</summary>
    public static string KeyPath(string key) => $"/{key}.txt";

    [GeneratedRegex("^[A-Za-z0-9-]{8,128}$")]
    private static partial Regex KeyRx();
}
