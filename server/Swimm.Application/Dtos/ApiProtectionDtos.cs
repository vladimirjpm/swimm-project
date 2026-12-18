namespace Swimm.Application.Dtos;

/// <summary>
/// Страница /Admin/ApiProtection — защита читающего API от выкачки (план З2б,
/// <c>docs/plans/api-scrape-protection-plan.md</c>). Источник — записи <c>Swimm.ReadApiWatch</c> в Log Analytics
/// (<c>AppTraces</c>, роль <c>swimhub-web</c>): сводка раз в 5 минут и «подозрительный клиент».
/// </summary>
/// <param name="Connection">Состояние чтения из Azure — как у /Admin/AppInsights.</param>
/// <param name="Range">Период: 1h | 24h | 7d.</param>
/// <param name="Limits">Лимиты З1 из последней сводки; null — сводок за период нет.</param>
/// <param name="Thresholds">Умолчания кода: прод в сводке свои пороги не присылает.</param>
/// <param name="BucketLabel">Подпись шага графика («5 минут», «1 час», «6 часов»).</param>
/// <param name="Clients">Клиенты из десятки сводок (самые активные), не более 30, частые первыми.</param>
/// <param name="Suspects">Записи «подозрительный клиент», свежие первыми, не более 50.</param>
/// <param name="Timeline">График: запросы и отказы 429 по интервалам.</param>
/// <param name="Degrades">Записи «ступень поднялась» (З3а): кого замедляли и блокировали, свежие первыми, не более 50.</param>
public sealed record ApiProtectionOverview(
    AppInsightsConnection Connection,
    string Range,
    DateTime GeneratedAt,
    ApiProtectionTotals Totals,
    ApiProtectionLimits? Limits,
    ApiProtectionThresholds Thresholds,
    string BucketLabel,
    IReadOnlyList<ApiProtectionClient> Clients,
    IReadOnlyList<ApiProtectionSuspect> Suspects,
    IReadOnlyList<ApiProtectionBucket> Timeline,
    IReadOnlyList<ApiProtectionDegrade> Degrades)
{
    /// <summary>
    /// Имена вошедших клиентов: id пользователя (как в записях сайта) → отображаемое имя. Заполняет контроллер
    /// и только в ProdAdmin: id в записях — из прод-базы, в локальной под тем же номером может быть другой человек.
    /// </summary>
    public IReadOnlyDictionary<string, string> UserNames { get; init; } = new Dictionary<string, string>();
}

/// <summary>Итоги периода по сводкам.</summary>
/// <param name="Requests">Читающих запросов всего (API + страницы).</param>
/// <param name="ApiRequests">Из них запросов API (<c>/api/…</c>).</param>
/// <param name="PageRequests">Из них открытий страниц (HTML с SEO-телом).</param>
/// <param name="Rejected">Отказов 429 по лимиту З1.</param>
/// <param name="PeakKeys">Больше всего разных клиентов (ключей) в одной сводке (за 5 минут).</param>
/// <param name="Summaries">Сколько сводок пришло; 0 — учёта не было (читающих запросов нет или он выключен).</param>
/// <param name="Suspects">Записей «подозрительный клиент» за период.</param>
/// <param name="LastSummaryAt">Время последней сводки; null — сводок нет.</param>
/// <param name="Slowed">Разных клиентов на ступенях 1–2 (замедляли) — по записям <c>read-api-degrade</c>.</param>
/// <param name="Blocked">Разных клиентов на ступени 3 (429 ступени) — оттуда же.</param>
/// <param name="Stripped">Ответов, отданных урезанными на ступени 2 (З3б, сумма <c>Stripped</c> сводок).</param>
public sealed record ApiProtectionTotals(
    long Requests, long ApiRequests, long PageRequests, long Rejected, long PeakKeys, long Summaries, long Suspects,
    DateTime? LastSummaryAt, long Slowed, long Blocked, long Stripped);

/// <summary>Лимиты З1 из последней сводки — настоящие прод-значения (анониму; вошедшему вдвое больше).</summary>
public sealed record ApiProtectionLimits(long PerMinute, long PerDay);

/// <summary>
/// Пороги за час: «подозрительного» и ступеней З3а (анониму; вошедшему вдвое выше). Это умолчания кода: на проде
/// их может переопределять <c>ReadApi__Watch__*</c> / <c>ReadApi__Degrade__*</c>.
/// </summary>
public sealed record ApiProtectionThresholds(
    int SuspectPerHour, int SuspectSwimmersPerHour, int SuspectCompetitionsPerHour,
    int Stage1PerHour, int Stage2PerHour, int Stage3PerHour);

/// <summary>
/// Клиент из десятки сводок. Ключ — суточный хэш (соль меняется каждые сутки по Израилю), поэтому на периоде
/// в несколько дней один и тот же клиент идёт разными строками.
/// </summary>
/// <param name="Key">Суточный хэш клиента (адрес или пользователь; наружу только он).</param>
/// <param name="PeakHour">Пик запросов за час (минутного пика в данных нет).</param>
/// <param name="UserAgentClass">Класс User-Agent (браузер, скрипт, робот…).</param>
/// <param name="Flagged">Хотя бы раз помечен подозрительным.</param>
/// <param name="Swimmers">Разных пловцов (максимум по сводкам).</param>
/// <param name="Competitions">Разных соревнований (максимум по сводкам).</param>
/// <param name="Stripped">Ответов клиенту, отданных урезанными (ступень 2, З3б).</param>
public sealed record ApiProtectionClient(
    string Key, long Requests, long Rejected, long PeakHour, string UserAgentClass, bool SignedIn, bool Flagged,
    long Swimmers, long Competitions, long Stripped, DateTime FirstSeen, DateTime LastSeen,
    // Id вошедшего пользователя (сайт пишет с 11.12.2026); у не вошедшего и у старых сводок пусто.
    string UserId = "",
    // Пик страниц (HTML) за минуту (З3д; сайт пишет с 18.12.2026, у старых сводок 0).
    long PagesPerMinute = 0);

/// <summary>Запись «подозрительный клиент».</summary>
/// <param name="Reason">requests | swimmers | competitions — какой порог пробит.</param>
/// <param name="TopPaths">Топ шаблонов путей клиента, текст с переводами строк как пишет сайт.</param>
/// <param name="UserId">Id вошедшего пользователя; пусто у анонима и у записей до выката этого поля.</param>
/// <param name="Ip">Адрес запроса, пробившего порог; пусто у записей до выката этого поля.</param>
/// <param name="Country">Страна по адресу — Azure определяет её у запроса (<c>AppRequests</c>), сюда доезжает по id операции; может быть пусто.</param>
/// <param name="City">Город по адресу, оттуда же.</param>
public sealed record ApiProtectionSuspect(
    DateTime At, string Key, string Reason, long Requests, long Rejected, long Swimmers, long Competitions,
    string UserAgentClass, bool SignedIn, string TopPaths, string UserId, string Ip, string Country, string City);

/// <summary>Запись «ступень поднялась» (З3а): одна на клиента на ступень в час.</summary>
/// <param name="Stage">1 — задержка, 2 — задержка и урезание наших выводов (З3б), 3 — 429.</param>
/// <param name="Reason">threshold (порог за час) | diversity | bot-threshold | bot-diversity (потолок ботов, З3д) | pace (темп страниц) | force-stage2 | force-stage3 (ручной список).</param>
/// <param name="Requests">Запросов клиента за час на момент записи (0 — учёт З2а выключен).</param>
/// <param name="UserId">Id вошедшего; пусто у анонима.</param>
/// <param name="Ip">Адрес запроса, поднявшего ступень (как у подозрительных — решение Влада 07.12.2026).</param>
public sealed record ApiProtectionDegrade(
    DateTime At, string Key, long Stage, string Reason, long Requests, string UserAgentClass, bool SignedIn,
    string UserId, string Ip, string Country, string City);

/// <summary>Один интервал графика.</summary>
public sealed record ApiProtectionBucket(DateTime At, long Requests, long Rejected, long PeakKeys);
