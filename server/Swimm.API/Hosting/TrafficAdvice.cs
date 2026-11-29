namespace Swimm.API.Hosting;

/// <summary>
/// <c>/.well-known/traffic-advice</c> — ответ для предзагрузки Chrome через прокси Google (private prefetch
/// proxy): из выдачи Google браузер заранее подгружает страницу, клик открывает её почти сразу, а адрес
/// человека сайту не виден. Прокси перед предзагрузкой спрашивает этот файл. Без файла предзагрузка и так
/// разрешена, но каждый запрос давал 404 в телеметрии (решение Влада 29.11.2026: «добавь»).
/// <c>fraction: 1.0</c> — разрешено всё; ограничить — уменьшить долю, запретить — <c>"disallow": true</c>.
/// </summary>
internal static class TrafficAdvice
{
    internal const string Path = "/.well-known/traffic-advice";

    /// <summary>Тип, который ждёт прокси; с другим он файл не примет.</summary>
    internal const string ContentType = "application/trafficadvice+json";

    internal const string Body = """[{"user_agent":"prefetch-proxy","fraction":1.0}]""";
}
