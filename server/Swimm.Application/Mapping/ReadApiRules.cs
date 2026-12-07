namespace Swimm.Application.Mapping;

/// <summary>
/// Лимит частоты на ЧТЕНИЕ сайта — этап З1 защиты от выкачки базы
/// (<c>docs/plans/api-scrape-protection-plan.md</c>). Читающий API открыт без входа, и без
/// лимита базу можно выкачать скриптом за несколько тысяч запросов.
///
/// Числа — из замера З0 (07.12.2026): один посетитель даёт до 70 запросов в минуту, весь
/// сайт — максимум 114 в минуту и 2 852 в сутки. Лимит ставим с большим запасом над живым
/// человеком (в разы), но ниже скрипта: ощутимого изменения для посетителя нет.
///
/// Считаются <c>GET</c>/<c>HEAD</c> двух видов: API (<c>/api/…</c>) и страницы (их HTML
/// содержит те же таблицы — SEO-тело). Чистая функция без ASP.NET-типов: слой Application на
/// ASP.NET не ссылается; сборка самого лимитера — в Swimm.API (<c>ReadApiRateLimiter</c>).
/// </summary>
public static class ReadApiRules
{
    /// <summary>Раздел конфигурации с переопределениями (<c>Enabled</c>, <c>PerMinute</c>, …).</summary>
    public const string ConfigSection = "ReadApi:RateLimit";

    /// <summary>
    /// Запросов в минуту с одного ключа (анонима — по IP). Самая тяжёлая страница по замеру —
    /// 70 в минуту; 300 — запас больше чем в 4 раза, общий Wi-Fi на соревновании пройдёт.
    /// </summary>
    public const int PerMinute = 300;

    /// <summary>
    /// Запросов в сутки с одного ключа. Весь сайт за сутки — 2 852; 15 000 с одного адреса
    /// живой человек не наберёт, скрипт-выкачка — наберёт.
    /// </summary>
    public const int PerDay = 15_000;

    /// <summary>Во сколько раз вошедшему можно больше, чем анониму.</summary>
    public const int SignedInMultiplier = 2;

    /// <summary>Самая тяжёлая страница по замеру З0 (запросов в минуту) — для проверки бюджета в тестах.</summary>
    public const int HeaviestPagePerMinute = 70;

    /// <summary>Что за запрос с точки зрения лимита.</summary>
    public enum ReadKind
    {
        /// <summary>Мимо лимита.</summary>
        None,
        /// <summary>Читающий API.</summary>
        Api,
        /// <summary>HTML-страница сайта.</summary>
        Page,
    }

    // Разделы /api, которые не читают публичные данные.
    private static readonly string[] ApiExcluded =
        ["/api/admin", "/api/dev", "/api/antiforgery", "/api/db-status"];

    // Не страницы: служебные пути (сегмент-точно, кроме /signin-).
    private static readonly string[] PageExcluded =
        ["/api", "/auth", "/admin", "/healthz", "/readyz", "/version", "/error", "/.well-known"];

    /// <summary>Решает, считается ли запрос и каким видом. Без аллокаций.</summary>
    public static ReadKind Classify(string method, string? path)
    {
        if (string.IsNullOrEmpty(path)) return ReadKind.None;
        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase))
            return ReadKind.None;

        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var prefix in ApiExcluded)
                if (HasSegmentPrefix(path, prefix)) return ReadKind.None;
            return ReadKind.Api;
        }

        if (path.StartsWith("/signin-", StringComparison.OrdinalIgnoreCase)) return ReadKind.None;
        foreach (var prefix in PageExcluded)
            if (HasSegmentPrefix(path, prefix)) return ReadKind.None;

        // Расширение у последнего сегмента — статика (assets/app.js, sitemap.xml, …).
        var lastSlash = path.LastIndexOf('/');
        if (path.AsSpan(lastSlash + 1).Contains('.')) return ReadKind.None;

        return ReadKind.Page;
    }

    /// <summary>Путь равен префиксу или продолжает его следующим сегментом (без учёта регистра).</summary>
    private static bool HasSegmentPrefix(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        && (path.Length == prefix.Length || path[prefix.Length] == '/');
}
