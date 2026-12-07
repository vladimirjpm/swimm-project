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

    // ---- Этап З2а: учёт читающих клиентов (ReadApiWatch) ----

    /// <summary>Раздел конфигурации учёта (<c>Enabled</c>, <c>SuspectPerHour</c>, …).</summary>
    public const string WatchConfigSection = "ReadApi:Watch";

    /// <summary>
    /// Запросов в час с одного ключа, после которого он «подозрительный». Обычный пик ВСЕГО сайта
    /// по замеру З0 — 300–400 запросов в час; 1 500 с одного адреса живой человек не наберёт.
    /// </summary>
    public const int SuspectPerHour = 1500;

    /// <summary>
    /// Разных пловцов в час с одного ключа. Человек за час открывает единицы-десятки карточек;
    /// 200 — уже обход списка (медленная выкачка, которую лимит частоты не ловит).
    /// </summary>
    public const int SuspectSwimmersPerHour = 200;

    /// <summary>Разных соревнований в час с одного ключа: за сезон их около сотни, 100 — обход всех.</summary>
    public const int SuspectCompetitionsPerHour = 100;

    /// <summary>Как часто пишется сводка: 5 минут — достаточно мелко для графика, мало записей в логе.</summary>
    public const int SummaryEveryMinutes = 5;

    /// <summary>Потолок учитываемых ключей: страховка памяти от наплыва адресов.</summary>
    public const int MaxWatchedKeys = 50_000;

    /// <summary>Потолок id пловцов и соревнований на ключ: порог 200/100 достигается задолго до него.</summary>
    public const int MaxIdsPerKey = 1000;

    /// <summary>Потолок шаблонов пути на ключ: путей у сайта десятки, 50 хватает с запасом.</summary>
    public const int MaxPathTemplatesPerKey = 50;

    /// <summary>
    /// Путь, где каждый сегмент из одних цифр заменён на <c>N</c>
    /// (<c>/api/swimmers/123/swims</c> → <c>/api/swimmers/N/swims</c>). Без строки запроса.
    /// </summary>
    public static string PathTemplate(string path)
    {
        if (string.IsNullOrEmpty(path)) return path ?? "";
        System.Text.StringBuilder? sb = null;
        var i = 0;
        while (i < path.Length)
        {
            if (path[i] == '/')
            {
                sb?.Append('/');
                i++;
                continue;
            }
            var end = path.IndexOf('/', i);
            if (end < 0) end = path.Length;
            var segment = path.AsSpan(i, end - i);
            if (IsDigits(segment))
            {
                sb ??= new System.Text.StringBuilder(path.Length).Append(path, 0, i);
                sb.Append('N');
            }
            else sb?.Append(segment);
            i = end;
        }
        return sb?.ToString() ?? path;
    }

    /// <summary>
    /// Достаёт id пловцов (число после сегмента <c>swimmers</c>) и соревнований (после
    /// <c>competitions</c> / <c>start-list</c> / <c>upcoming</c>, а также параметры
    /// <c>competitionId</c>, <c>eventId</c>, <c>orgCompId</c>). Проход по span, без regex и Split.
    /// </summary>
    public static void CollectIds(string path, string? query, ICollection<int> swimmers, ICollection<int> competitions)
    {
        const System.Globalization.NumberStyles digits = System.Globalization.NumberStyles.None;
        var inv = System.Globalization.CultureInfo.InvariantCulture;

        if (!string.IsNullOrEmpty(path))
        {
            var span = path.AsSpan();
            var prevKind = 0; // 1 — пловец, 2 — соревнование
            while (!span.IsEmpty)
            {
                var slash = span.IndexOf('/');
                var segment = slash < 0 ? span : span[..slash];
                span = slash < 0 ? default : span[(slash + 1)..];
                if (segment.IsEmpty) continue;

                if (prevKind != 0 && int.TryParse(segment, digits, inv, out var id))
                    (prevKind == 1 ? swimmers : competitions).Add(id);

                prevKind = segment.Equals("swimmers", StringComparison.OrdinalIgnoreCase) ? 1
                    : segment.Equals("competitions", StringComparison.OrdinalIgnoreCase)
                      || segment.Equals("start-list", StringComparison.OrdinalIgnoreCase)
                      || segment.Equals("upcoming", StringComparison.OrdinalIgnoreCase) ? 2
                    : 0;
            }
        }

        if (string.IsNullOrEmpty(query)) return;
        var q = query.AsSpan();
        if (q[0] == '?') q = q[1..];
        while (!q.IsEmpty)
        {
            var amp = q.IndexOf('&');
            var pair = amp < 0 ? q : q[..amp];
            q = amp < 0 ? default : q[(amp + 1)..];

            var eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            var name = pair[..eq];
            if ((name.Equals("competitionId", StringComparison.OrdinalIgnoreCase)
                 || name.Equals("eventId", StringComparison.OrdinalIgnoreCase)
                 || name.Equals("orgCompId", StringComparison.OrdinalIgnoreCase))
                && int.TryParse(pair[(eq + 1)..], digits, inv, out var qid))
                competitions.Add(qid);
        }
    }

    private static bool IsDigits(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return false;
        foreach (var c in s)
            if (c is < '0' or > '9') return false;
        return true;
    }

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
