using System.Globalization;
using System.Text.Json;
using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>
/// Правила пробы темпа loglig.com:2053 (задача <c>loglig-2053-probe</c>, решение Влада 16.12.2026). Зачем: :2053 отвечает
/// 429 с длинным Retry-After и закрывает адрес на часы (16.12 ProdAdmin получил 429 на 4-м запросе дня, Retry-After
/// 45182 с) — проба раз в N часов шлёт ОДИН запрос и пишет, когда пришёл 429, сколько запросов процесс сделал до него и на
/// сколько закрыли. Чистые функции: исход, счёт «подряд без 429», итог строкой, JSON журнала, раздел карточки дашборда.
/// Запрос шлёт <c>Loglig2053ProbeService</c> (Infrastructure).
/// </summary>
public static class Loglig2053ProbeRules
{
    /// <summary>Ответ пришёл и он не 429 (200, редирект, 5xx — loglig ответил, не закрыл).</summary>
    public const string Ok = "ok";

    /// <summary>Ответ 429.</summary>
    public const string TooMany = "429";

    /// <summary>
    /// Только в старых строках журнала (16–17.12.2026): «всё ещё 429» убранного замера блока — повторный запрос мимо
    /// «закрыт до». Новых таких исходов нет (правило Влада 17.12.2026 «при 429 не делаешь больше запросов»); читаем как
    /// продолжение 429: счёт «подряд без 429» — ноль, событием 429 не считается.
    /// </summary>
    public const string LegacyStill = "still";

    /// <summary>Серия запросов до первого 429 или потолка (<see cref="Loglig2053ProbeSeriesRules"/>).</summary>
    public const string Series = "series";

    /// <summary>
    /// Процесс закрыт после прошлого 429 («закрыт до») — запрос не отправлялся. Мимо срока проба не ходит никогда.
    /// </summary>
    public const string Blocked = "blocked";

    /// <summary>Ответа нет: сеть, таймаут.</summary>
    public const string Error = "error";

    /// <summary>Прогон пробы упал целиком (исключение, подробностей нет) — статус для карточки.</summary>
    public const string Failed = "failed";

    /// <summary>Что запрашивает проба: корень :2053, одна страница без продолжения.</summary>
    public static readonly Uri Target = new("https://loglig.com:2053/");

    /// <summary>Сколько последних 429 показывает дашборд.</summary>
    public const int RecentLimit = 5;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Исход — событие 429: ответ 429 или серия, кончившаяся 429. Старое «всё ещё 429» замера — не событие.</summary>
    public static bool Is429Event(Loglig2053ProbeOutcome o) => o.Status == TooMany || Loglig2053ProbeSeriesRules.Ended429(o);

    /// <summary>Исход говорит «сейчас 429»: событие 429 или старое «всё ещё 429» (<see cref="LegacyStill"/>).</summary>
    public static bool Is429Now(Loglig2053ProbeOutcome o) => Is429Event(o) || o.Status == LegacyStill;

    /// <summary>Проб подряд без 429 до этой: у прошлой 429 (и старого «всё ещё 429») — ноль, иначе её счёт; проб не было — ноль.</summary>
    public static int StreakBefore(Loglig2053ProbeOutcome? previous) =>
        previous is null || Is429Now(previous) ? 0 : previous.ProbesSinceLast429;

    /// <summary>
    /// Последний известный 429 пробе до этой: сама прошлая, если она событие 429, иначе то, что она несла (у старого «всё
    /// ещё 429» — 429, открывший блок).
    /// </summary>
    public static DateTime? Last429Before(Loglig2053ProbeOutcome? previous) =>
        previous is null ? null : Is429Event(previous) ? previous.AtUtc : previous.Previous429AtUtc;

    /// <summary>
    /// С каких суток (по Израилю) считать «запросов с прошлого 429». Счётчик <c>Sys_Loglig2053Counts</c> суточный, поэтому
    /// берутся сутки прошлого 429 целиком — вместе с запросами, что были в те сутки ДО него: точнее счётчик не умеет.
    /// null — 429 ещё не было, считать с начала счётчика.
    /// </summary>
    public static DateOnly? SinceDay(Loglig2053ProbeOutcome? previous) =>
        Last429Before(previous) is { } at ? DateOnly.FromDateTime(IsraelTime.ToLocal(at)) : null;

    /// <summary>Retry-After в секундах: число — как есть, дата — сколько до неё (не меньше 0); заголовка нет — null.</summary>
    public static long? RetryAfterSeconds(TimeSpan? delta, DateTimeOffset? date, DateTime nowUtc) =>
        delta is { } d ? (long)d.TotalSeconds
        : date is { } at ? (long)Math.Max(0, (at.UtcDateTime - nowUtc).TotalSeconds)
        : null;

    /// <summary>
    /// Исход этой пробы по прошлой и по тому, что случилось с запросом.
    /// </summary>
    public static Loglig2053ProbeOutcome Next(
        Loglig2053ProbeOutcome? previous, Loglig2053ProbeAttempt attempt, DateTime nowUtc, string process,
        int? requestsToday, int? requestsSince)
    {
        var status = attempt.Status;
        var before = StreakBefore(previous);
        var streak = status switch
        {
            Ok => before + 1,
            Series => before + (attempt.Series?.Ok ?? 0),
            _ => before,
        };
        return new Loglig2053ProbeOutcome(
            status, nowUtc, process, attempt.HttpStatus, attempt.RetryAfterSeconds, attempt.BlockedUntilUtc,
            streak, requestsToday, requestsSince, SinceDay(previous), Last429Before(previous), attempt.ErrorMessage,
            Loglig2053ProbeUserAgent.Parse(attempt.UserAgent), attempt.Denial, attempt.Series);
    }

    /// <summary>
    /// Итог одной строкой для истории /Admin/Jobs: «200 · проб подряд без 429: 7 · запросов процесса за сутки: 3»,
    /// «429 · Retry-After 45182 с (до 17.12 00:00 IL) · запросов с прошлого 429: 23 (проб 7) · дальше — ждём срока, запросов нет»,
    /// «серия: 429 на 23-м запросе за 2 мин 12 с …», «закрыто до 17.12 00:00 IL — запрос не отправлен»,
    /// «сбой: … — ответа нет». У отправленного запроса в конце — «· UA: neutral» / «· UA: none».
    /// </summary>
    public static string Summary(Loglig2053ProbeOutcome o) => o.Status == Blocked ? Body(o) : $"{Body(o)} · UA: {Loglig2053ProbeUserAgent.Parse(o.UserAgent)}";

    /// <summary>Итог без режима User-Agent (у «закрыто» запроса не было — режим не пишется).</summary>
    private static string Body(Loglig2053ProbeOutcome o) => o.Status switch
    {
        Ok => $"{o.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "ответ"} · проб подряд без 429: {o.ProbesSinceLast429}"
              + (o.RequestsTodayProcess is { } today ? $" · запросов процесса за сутки: {today}" : ""),
        TooMany => "429 · "
                   + (o.RetryAfterSeconds is { } s ? $"Retry-After {s} с" : "без Retry-After")
                   + (o.BlockedUntilUtc is { } until ? $" (до {Il(until)})" : "")
                   + (o.Previous429AtUtc is null ? " · запросов с начала счётчика: " : " · запросов с прошлого 429: ")
                   + (o.RequestsSinceLast429Process?.ToString(CultureInfo.InvariantCulture) ?? "?")
                   + $" (проб {o.ProbesSinceLast429})"
                   + (o.Denial is { } d ? $" · {OutboundDenialRules.Text(d)}" : "")
                   + AfterTooMany,
        LegacyStill => "всё ещё 429 (старый замер блока)",
        Series => Loglig2053ProbeSeriesRules.Text(o),
        Blocked => o.BlockedUntilUtc is { } until
            ? $"закрыто до {Il(until)} — запрос не отправлен"
            : "закрыто — запрос не отправлен",
        _ => $"сбой: {o.ErrorMessage ?? "?"} — ответа нет",
    };

    /// <summary>
    /// Начала тревожных итогов (<see cref="Body"/>, <see cref="Loglig2053ProbeSeriesRules.Text"/>): 429, серия с 429 или
    /// сбоем, «закрыто — запрос не отправлен», сбой без ответа; «всё ещё 429» — строки старого замера блока.
    /// </summary>
    private static readonly string[] WarningStarts = ["429 ", "всё ещё 429", "серия: 429", "серия: сбой", "закрыто", "сбой:"];

    /// <summary>Итог пробы — тревога для /Admin/Jobs (<see cref="JobRunWarnings"/>): всё, кроме ответа без 429 и чистой серии.</summary>
    public static bool IsWarningSummary(string? summary) =>
        summary is not null && WarningStarts.Any(s => summary.StartsWith(s, StringComparison.Ordinal));

    /// <summary>
    /// Хвост итога после 429: до срока «закрыт до» проба (и всё остальное к :2053) запросов не шлёт (правило Влада 17.12.2026
    /// «при 429 не делаешь больше запросов»).
    /// </summary>
    public const string AfterTooMany = " · дальше — ждём срока, запросов нет";

    /// <summary>Время по Израилю для итогов и дашборда: «17.12 00:00 IL».</summary>
    public static string Il(DateTime utc) =>
        IsraelTime.ToLocal(utc).ToString("dd.MM HH:mm", CultureInfo.InvariantCulture) + " IL";

    /// <summary>Срок человеческими словами: «45 с», «12 мин», «12 ч 33 мин», «1 д 2 ч».</summary>
    public static string Duration(long seconds)
    {
        if (seconds < 60) return $"{Math.Max(0, seconds)} с";
        var t = TimeSpan.FromSeconds(seconds);
        if (t.TotalDays >= 1) return t.Hours > 0 ? $"{(int)t.TotalDays} д {t.Hours} ч" : $"{(int)t.TotalDays} д";
        if (t.TotalHours >= 1) return t.Minutes > 0 ? $"{(int)t.TotalHours} ч {t.Minutes} мин" : $"{(int)t.TotalHours} ч";
        return $"{t.Minutes} мин";
    }

    public static string Serialize(Loglig2053ProbeOutcome o) => JsonSerializer.Serialize(o, Json);

    /// <summary>Исход из <c>Details</c> журнала; null — нет, пусто или чужой формат.</summary>
    public static Loglig2053ProbeOutcome? Parse(string? details)
    {
        if (string.IsNullOrWhiteSpace(details)) return null;
        try
        {
            var o = JsonSerializer.Deserialize<Loglig2053ProbeOutcome>(details, Json);
            return o is { Status.Length: > 0 } ? o : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Раздел «Проба :2053» карточки дашборда: включатель и шаг, последняя проба, счёт подряд без 429, следующая, последняя
    /// серия и до <see cref="RecentLimit"/> последних 429 из журнала (журнал держит 50 прогонов задачи — старее не видно).
    /// Старые строки замера блока (<see cref="LegacyStill"/>) читаются как продолжение 429: счёт «подряд» — ноль.
    /// </summary>
    /// <param name="runsNewestFirst">Прогоны задачи из <c>Sys_JobRunLog</c>, свежие первыми.</param>
    public static Loglig2053ProbeCard Card(
        Loglig2053ProbeConfig config, DateTime? lastAttempt, DateTime? lastSuccess,
        IReadOnlyList<Loglig2053ProbeRun> runsNewestFirst, DateTime nowUtc)
    {
        var enabled = config.Enabled;
        var intervalHours = Math.Max(1, config.IntervalHours);
        var last = runsNewestFirst.Count > 0 ? runsNewestFirst[0] : null;
        var lastOutcome = last is null ? null : Parse(last.Details);
        var parsed = runsNewestFirst.Select(r => Parse(r.Details)).OfType<Loglig2053ProbeOutcome>().ToList();
        var latestParsed = parsed.Count > 0 ? parsed[0] : null;
        var streak = latestParsed is null || Is429Now(latestParsed) ? 0 : latestParsed.ProbesSinceLast429;

        var recent = parsed
            .Where(Is429Event)
            .Take(RecentLimit)
            .Select(o => new Loglig2053Probe429(
                o.AtUtc, Il(o.AtUtc), o.Process, o.ProbesSinceLast429, o.RequestsSinceLast429Process, o.RequestsSinceDay,
                o.RetryAfterSeconds, o.RetryAfterSeconds is { } s ? Duration(s) : "нет",
                o.BlockedUntilUtc, o.BlockedUntilUtc is { } u ? Il(u) : null, Loglig2053ProbeUserAgent.Parse(o.UserAgent),
                o.Denial?.Source, o.Denial is { } d ? OutboundDenialRules.Text(d) : null))
            .ToList();

        var interval = TimeSpan.FromHours(intervalHours);
        var next = enabled ? JobSchedule.NextDueAt(lastSuccess, lastAttempt, interval, JobSchedule.RetryAfterFailure) : null;
        var nextText = !enabled ? "выключена"
            : next is not { } due || due <= nowUtc ? "пора — при ближайшей проверке журнала"
            : Il(due);
        var lastSeries = parsed.FirstOrDefault(o => o.Status == Series);

        return new Loglig2053ProbeCard(
            enabled, JobNames.Loglig2053ProbeEnabledKey, intervalHours, JobNames.Loglig2053ProbeIntervalKey,
            last?.StartedAt, last is null ? null : Il(last.StartedAt),
            last is null ? null : !last.Success ? Failed : lastOutcome?.Status,
            last is null ? null : last.Success ? last.Summary : last.Error ?? last.Summary,
            streak, enabled ? next : null, nextText, recent, config.ProbeOnly,
            UserAgent: Loglig2053ProbeUserAgent.Parse(config.UserAgent), ByUserAgent: Tally(runsNewestFirst),
            SeriesEnabled: config.SeriesEnabled, SeriesMax: config.SeriesMax, SeriesGapSeconds: config.SeriesGapSeconds,
            LastSeries: lastSeries is null ? null : Loglig2053ProbeSeriesRules.Line(lastSeries));
    }

    /// <summary>Карточка по старым параметрам (серия выключена).</summary>
    public static Loglig2053ProbeCard Card(
        bool enabled, int intervalHours, DateTime? lastAttempt, DateTime? lastSuccess,
        IReadOnlyList<Loglig2053ProbeRun> runsNewestFirst, DateTime nowUtc, bool probeOnly = false,
        string userAgent = Loglig2053ProbeUserAgent.Neutral) =>
        Card(new Loglig2053ProbeConfig(enabled, intervalHours, ProbeOnly: probeOnly, UserAgent: userAgent),
            lastAttempt, lastSuccess, runsNewestFirst, nowUtc);

    /// <summary>
    /// Счёт по режиму User-Agent за журнал: запросы, на которые пришёл ответ (ok и 429), и сколько из них 429. Порядок —
    /// <see cref="Loglig2053ProbeUserAgent.All"/>; режим без проб не показывается.
    /// </summary>
    public static IReadOnlyList<Loglig2053ProbeUaTally> Tally(IReadOnlyList<Loglig2053ProbeRun> runs)
    {
        var answered = runs.Select(r => Parse(r.Details)).Where(o => o is { Status: Ok or TooMany }).ToList();
        return Loglig2053ProbeUserAgent.All
            .Select(mode => (mode, rows: answered.Where(o => Loglig2053ProbeUserAgent.Parse(o!.UserAgent) == mode).ToList()))
            .Where(x => x.rows.Count > 0)
            .Select(x => new Loglig2053ProbeUaTally(x.mode, x.rows.Count, x.rows.Count(o => o!.Status == TooMany)))
            .ToList();
    }
}
