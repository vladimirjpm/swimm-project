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

    // ---- Этап З3а: лестница ступеней (ReadApiDegrade) ----

    /// <summary>Раздел конфигурации ступеней (<c>Enabled</c>, <c>Stage1PerHour</c>, списки, …).</summary>
    public const string DegradeConfigSection = "ReadApi:Degrade";

    /// <summary>
    /// Ступень клиента. Считается по часовому счётчику учёта З2а; «тихая»: наружу ступень не видна
    /// ничем — ни заголовком, ни полем (план §6).
    /// </summary>
    public enum Stage
    {
        /// <summary>Норма.</summary>
        Normal = 0,
        /// <summary>«Медленно»: случайная задержка ответа.</summary>
        Slow = 1,
        /// <summary>
        /// «Без наших выводов». В З3а ведёт себя как <see cref="Slow"/>; урезание расчётных полей — этап З3б
        /// (читает ступень через <c>ReadApiDegrade.StageOf(HttpContext)</c>).
        /// </summary>
        NoDerived = 2,
        /// <summary>Отказ 429 — такой же, как у лимита частоты.</summary>
        Blocked = 3,
    }

    /// <summary>
    /// Ступень 1 — больше стольких запросов в час. Обычный пик ВСЕГО сайта по З0 — 300–400 в час: общий
    /// Wi-Fi бассейна (20 человек по 50 запросов) сюда ещё не попадает.
    /// </summary>
    public const int Stage1PerHour = 1000;

    /// <summary>Ступень 2 — больше стольких запросов в час.</summary>
    public const int Stage2PerHour = 2000;

    /// <summary>Ступень 3 (429) — больше стольких запросов в час.</summary>
    public const int Stage3PerHour = 5000;

    /// <summary>Нижняя граница случайной задержки ступеней 1–2, мс.</summary>
    public const int DelayMinMs = 1000;

    /// <summary>Верхняя граница случайной задержки ступеней 1–2, мс.</summary>
    public const int DelayMaxMs = 3000;

    /// <summary>
    /// Сколько запросов одного ключа может одновременно «спать» в задержке; сверх — сразу 429. Браузер на
    /// одну загрузку страницы шлёт до ~20 запросов разом (HTTP/2), общий Wi-Fi — несколько браузеров; 32 —
    /// запас. Без потолка вор сотнями параллельных запросов превратил бы нашу задержку в сотни открытых
    /// соединений и памяти под них.
    /// </summary>
    public const int MaxSleepingPerKey = 32;

    /// <summary>Сколько запросов всего может одновременно «спать»: страховка от наплыва с многих адресов.</summary>
    public const int MaxSleepingTotal = 1000;

    /// <summary>Сколько помним проверенного поискового робота (адрес у Google/Bing меняется редко).</summary>
    public static readonly TimeSpan SearchBotVerifiedTtl = TimeSpan.FromHours(24);

    /// <summary>Сколько помним неудачную проверку (поддельный робот, сбой DNS).</summary>
    public static readonly TimeSpan SearchBotRejectedTtl = TimeSpan.FromHours(1);

    /// <summary>Потолок проверки DNS: дольше — «не робот».</summary>
    public static readonly TimeSpan SearchBotDnsTimeout = TimeSpan.FromSeconds(2);

    /// <summary>Потолок записей кэша проверок роботов.</summary>
    public const int MaxSearchBotEntries = 10_000;

    /// <summary>
    /// Ступень по счётчику часа. Пороги строгие («больше 1 000»): 1 000-й запрос ещё норма, 1 001-й — ступень 1.
    /// Вошедшему все пороги умножаются на <paramref name="signedInMultiplier"/> (§5 п.2: вдвое выше, деградация есть).
    /// </summary>
    public static Stage DegradeStage(
        int hourRequests, bool signedIn, int stage1PerHour, int stage2PerHour, int stage3PerHour, int signedInMultiplier)
    {
        long k = signedIn && signedInMultiplier > 1 ? signedInMultiplier : 1;
        return hourRequests > stage3PerHour * k ? Stage.Blocked
            : hourRequests > stage2PerHour * k ? Stage.NoDerived
            : hourRequests > stage1PerHour * k ? Stage.Slow
            : Stage.Normal;
    }

    /// <summary>
    /// Разнообразие за час (З3в, решение Влада 08.12.2026): клиент, обошедший столько разных пловцов или соревнований,
    /// сразу получает ступень 2 «без наших выводов», сколько бы запросов он ни сделал. Повод — выкачка 07.12.2026:
    /// 232 запроса на 140 соревнований прошли ниже порогов по числу запросов. Пороги — те же, что у подозрения
    /// (<see cref="SuspectSwimmersPerHour"/>, <see cref="SuspectCompetitionsPerHour"/>): живой человек за час
    /// столько не открывает. Вошедшему пороги × <paramref name="signedInMultiplier"/>, как у ступеней по запросам.
    /// Порог нестрогий («100 разных — уже»), как у подозрения: запись и ступень срабатывают на одном запросе.
    /// </summary>
    /// <summary>Параметр /Admin/Settings: ступень 2 по разнообразию включена (умолчание true). Читается на каждый запрос.</summary>
    public const string DiversityStage2Key = "ReadApiDiversityStage2";

    /// <summary>Параметр /Admin/Settings: порог разных пловцов за час (умолчание <see cref="SuspectSwimmersPerHour"/>).</summary>
    public const string DiversitySwimmersKey = "ReadApiDiversitySwimmersPerHour";

    /// <summary>Параметр /Admin/Settings: порог разных соревнований за час (умолчание <see cref="SuspectCompetitionsPerHour"/>).</summary>
    public const string DiversityCompetitionsKey = "ReadApiDiversityCompetitionsPerHour";

    public static bool DiversityStage2(
        int hourSwimmers, int hourCompetitions, bool signedIn, int swimmersPerHour, int competitionsPerHour, int signedInMultiplier)
    {
        long k = signedIn && signedInMultiplier > 1 ? signedInMultiplier : 1;
        return hourSwimmers >= swimmersPerHour * k || hourCompetitions >= competitionsPerHour * k;
    }

    // ---- Этап З3д: свой потолок ботов и темп страниц (решение Влада 18.12.2026) ----
    //
    // Замер за 14 дней (04–18.12.2026): 99% клиентов, назвавшихся роботом, делают не больше 20 запросов в час;
    // выбивались ClaudeBot (1 806 в час, 1 000 пловцов), GPTBot (1 148 в час) и ещё один (327 в час, 212 пловцов) —
    // все ниже общих порогов 1 000–5 000 почти весь свой обход. Человек открывает не больше 3 страниц (HTML) в минуту
    // в 93% минут; «роботы под видом браузера» — 43, 333 и 364 страницы в минуту.

    /// <summary>Параметр /Admin/Settings: свой потолок ботов включён (умолчание true). Читается на каждый запрос бота.</summary>
    public const string BotLimitsKey = "ReadApiBotLimits";

    /// <summary>Параметр /Admin/Settings: ступень 1 бота — больше стольких запросов в час.</summary>
    public const string BotStage1Key = "ReadApiBotStage1PerHour";

    /// <summary>Параметр /Admin/Settings: ступень 2 бота — больше стольких запросов в час.</summary>
    public const string BotStage2Key = "ReadApiBotStage2PerHour";

    /// <summary>Параметр /Admin/Settings: ступень 3 (429) бота — больше стольких запросов в час.</summary>
    public const string BotStage3Key = "ReadApiBotStage3PerHour";

    /// <summary>Параметр /Admin/Settings: ступень 2 бота по разнообразию — разных пловцов ИЛИ соревнований за час.</summary>
    public const string BotDiversityKey = "ReadApiBotDiversityPerHour";

    /// <summary>Параметр /Admin/Settings: ступень 2 по темпу страниц включена (умолчание true).</summary>
    public const string PagePaceStage2Key = "ReadApiPagePaceStage2";

    /// <summary>Параметр /Admin/Settings: порог темпа — страниц (HTML) за минуту с одного клиента.</summary>
    public const string PagePacePerMinuteKey = "ReadApiPagePacePerMinute";

    /// <summary>
    /// Параметр /Admin/Settings: назвавшемуся роботом на ступени 2 SEO-тело страницы остаётся (умолчание true,
    /// решение Влада 21.12.2026: защита — от нагрузки, поиск и ИИ-поиск должны видеть страницу). Задержка остаётся.
    /// </summary>
    public const string BotKeepSeoBodyKey = "ReadApiBotKeepSeoBody";

    /// <summary>Ступень 1 бота: втрое выше обычного бота (p99 — 20 в час).</summary>
    public const int BotStage1PerHour = 60;

    /// <summary>Ступень 2 бота.</summary>
    public const int BotStage2PerHour = 120;

    /// <summary>Ступень 3 (429) бота.</summary>
    public const int BotStage3PerHour = 300;

    /// <summary>Разных пловцов или соревнований за час, после которых бот сразу на ступени 2.</summary>
    public const int BotDiversityPerHour = 30;

    // ---- Одновременные запросы ботов (ReadApiBotGate; решение Влада 22.12.2026) ----

    /// <summary>Параметр /Admin/Settings: одновременных запросов одного бота.</summary>
    public const string BotConcurrentPerClientKey = "ReadApiBotConcurrentPerClient";

    /// <summary>Параметр /Admin/Settings: одновременных запросов всех ботов вместе.</summary>
    public const string BotConcurrentTotalKey = "ReadApiBotConcurrentTotal";

    /// <summary>Параметр /Admin/Settings: сколько секунд лишний запрос бота ждёт места до 429.</summary>
    public const string BotConcurrentWaitKey = "ReadApiBotConcurrentWaitSeconds";

    /// <summary>Одновременных запросов одного бота (число Влада).</summary>
    public const int BotConcurrentPerClient = 2;

    /// <summary>Одновременных запросов всех ботов: бот ходит и с нескольких адресов.</summary>
    public const int BotConcurrentTotal = 4;

    /// <summary>Сколько секунд ждать места.</summary>
    public const int BotConcurrentWaitSeconds = 15;

    /// <summary>Потолок ожидания: App Service рвёт запрос на 230-й секунде, а ждущий держит соединение.</summary>
    public const int BotConcurrentMaxWaitSeconds = 60;

    /// <summary>Сколько запросов одного бота может ждать места; сверх — сразу 429.</summary>
    public const int BotMaxWaitingPerClient = 32;

    /// <summary>Сколько запросов ботов может ждать всего.</summary>
    public const int BotMaxWaitingTotal = 200;

    // ---- Одновременные расчёты обзора клуба (ClubOverviewGate) ----

    /// <summary>Параметр /Admin/Settings: сколько обзоров клубов считается одновременно.</summary>
    public const string ClubOverviewConcurrentKey = "ClubOverviewConcurrent";

    /// <summary>Обзоров клубов разом: каждый — десяток запросов к базе, а подключений у неё ~35 на всех.</summary>
    public const int ClubOverviewConcurrent = 3;

    /// <summary>
    /// Страниц (HTML) за минуту, после которых клиент — робот, как бы он ни назвался. Считаются только страницы:
    /// одна страница сама шлёт до <see cref="HeaviestPagePerMinute"/> запросов API, а переходы внутри сайта HTML не
    /// запрашивают. 20 — запас на общий Wi-Fi бассейна, где сайт разом открывают много людей.
    /// </summary>
    public const int PagePacePerMinute = 20;

    /// <summary>
    /// Потолок бота не бывает мягче общего: берётся меньшее из «своего» и общего порога (общий могли опустить
    /// настройкой App Service ниже ботового).
    /// </summary>
    public static int BotThreshold(int botPerHour, int generalPerHour) => Math.Min(botPerHour, generalPerHour);

    /// <summary>Разнообразие бота: один порог на пловцов и на соревнования, нестрогий, вошедшему × множитель.</summary>
    public static bool BotDiversityStage2(int hourSwimmers, int hourCompetitions, bool signedIn, int perHour, int signedInMultiplier)
    {
        long k = signedIn && signedInMultiplier > 1 ? signedInMultiplier : 1;
        return hourSwimmers >= perHour * k || hourCompetitions >= perHour * k;
    }

    /// <summary>
    /// Страниц за последнюю минуту — скользящая оценка по двум минутным корзинам: текущая целиком и та доля прошлой,
    /// что ещё попадает в окно. <paramref name="elapsed"/> — какая часть текущей минуты прошла (0..1). Простая корзина
    /// «с нуля каждую минуту» пропускала бы серию, легшую поперёк границы минут (19 + 19). Доля прошлой корзины
    /// округляется вверх: 3 страницы в 58-ю секунду и 3 в 1-ю следующей минуты — это 6, а не 5.
    /// </summary>
    public static int SlidingMinute(int current, int previous, double elapsed) =>
        current + (int)Math.Ceiling(previous * (1 - Math.Clamp(elapsed, 0, 1)));

    /// <summary>
    /// Темп страниц достигнут: пик скользящей минуты за час не ниже порога (нестрого: 20-я страница — уже).
    /// Вошедшему порог × <paramref name="signedInMultiplier"/>.
    /// </summary>
    public static bool PagePaceReached(int peakMinutePages, bool signedIn, int perMinute, int signedInMultiplier)
    {
        long k = signedIn && signedInMultiplier > 1 ? signedInMultiplier : 1;
        return peakMinutePages >= perMinute * k;
    }

    /// <summary>Поисковик, которым клиент представился в User-Agent.</summary>
    public enum SearchEngine
    {
        /// <summary>Не представился поисковым роботом.</summary>
        None,
        Google,
        Bing,
    }

    // Подстроки User-Agent роботов Google и Bing (их официальные имена).
    private static readonly string[] GoogleAgents =
        ["Googlebot", "Google-InspectionTool", "GoogleOther", "AdsBot-Google", "Mediapartners-Google", "Storebot-Google"];
    private static readonly string[] BingAgents = ["bingbot", "BingPreview", "adidxbot", "msnbot"];

    /// <summary>
    /// Кем клиент НАЗВАЛСЯ. Это не проверка — User-Agent подделывается; проверка — обратный и прямой DNS
    /// (<see cref="IsSearchEngineHost"/>).
    /// </summary>
    public static SearchEngine ClaimedSearchEngine(string? userAgent)
    {
        if (string.IsNullOrEmpty(userAgent)) return SearchEngine.None;
        foreach (var a in GoogleAgents)
            if (userAgent.Contains(a, StringComparison.OrdinalIgnoreCase)) return SearchEngine.Google;
        foreach (var a in BingAgents)
            if (userAgent.Contains(a, StringComparison.OrdinalIgnoreCase)) return SearchEngine.Bing;
        return SearchEngine.None;
    }

    /// <summary>
    /// Имя из обратного DNS принадлежит поисковику: Google — <c>*.googlebot.com</c> / <c>*.google.com</c>,
    /// Bing — <c>*.search.msn.com</c> (так велят их справки). ⚠ <c>*.googleusercontent.com</c> НЕ берём:
    /// такое имя у любой арендованной виртуалки Google Cloud — вор получил бы пропуск за $5.
    /// </summary>
    public static bool IsSearchEngineHost(SearchEngine engine, string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        var h = host.Trim().TrimEnd('.');
        return engine switch
        {
            SearchEngine.Google => EndsWithLabel(h, "googlebot.com") || EndsWithLabel(h, "google.com"),
            SearchEngine.Bing => EndsWithLabel(h, "search.msn.com"),
            _ => false,
        };
    }

    /// <summary>Имя кончается доменом <paramref name="domain"/> с точкой перед ним (не <c>evilgoogle.com</c>).</summary>
    private static bool EndsWithLabel(string host, string domain) =>
        host.Length > domain.Length + 1
        && host.EndsWith(domain, StringComparison.OrdinalIgnoreCase)
        && host[host.Length - domain.Length - 1] == '.';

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
