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

    /// <summary>Замер блока: проверка снова получила 429 — НЕ новое событие 429 (<see cref="Loglig2053ProbeBlockRules"/>).</summary>
    public const string Still = "still";

    /// <summary>Серия запросов до первого 429 или потолка (<see cref="Loglig2053ProbeSeriesRules"/>).</summary>
    public const string Series = "series";

    /// <summary>
    /// Процесс закрыт после прошлого 429 («закрыт до») — запрос не отправлялся. С замером блока
    /// (<see cref="Loglig2053ProbeSettings.BlockCheckMinutesKey"/> &gt; 0) проба идёт мимо «закрыт до», и такого исхода нет.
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

    /// <summary>Исход — событие 429: ответ 429 или серия, кончившаяся 429. «Всё ещё 429» замера — не событие.</summary>
    public static bool Is429Event(Loglig2053ProbeOutcome o) => o.Status == TooMany || Loglig2053ProbeSeriesRules.Ended429(o);

    /// <summary>Проб подряд без 429 до этой: у прошлой 429 (и «всё ещё 429») — ноль, иначе её счёт; проб не было — ноль.</summary>
    public static int StreakBefore(Loglig2053ProbeOutcome? previous) =>
        previous is null || Is429Event(previous) || previous.Status == Still ? 0 : previous.ProbesSinceLast429;

    /// <summary>
    /// Последний известный 429 пробе до этой: сама прошлая, если она событие 429, иначе то, что она несла (у «всё ещё
    /// 429» — 429, открывший блок).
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
    /// Исход этой пробы по прошлой и по тому, что случилось с запросом. <paramref name="measure"/> — замер блока включён
    /// (<see cref="Loglig2053ProbeSettings.BlockCheckMinutesKey"/> &gt; 0): 429 открывает замер, повторный 429 при открытом
    /// замере — <see cref="Still"/> (счёт «подряд» и «с прошлого 429» не трогает), первый ответ не 429 закрывает его.
    /// </summary>
    public static Loglig2053ProbeOutcome Next(
        Loglig2053ProbeOutcome? previous, Loglig2053ProbeAttempt attempt, DateTime nowUtc, string process,
        int? requestsToday, int? requestsSince, bool measure = false)
    {
        var open = measure && Loglig2053ProbeBlockRules.IsMeasuring(previous) ? previous!.Block : null;
        var status = open is not null && attempt.Status == TooMany ? Still : attempt.Status;
        var before = StreakBefore(previous);
        var streak = status switch
        {
            Ok => before + 1,
            Series => before + (attempt.Series?.Ok ?? 0),
            _ => before,
        };
        var is429Event = status == TooMany || status == Series && attempt.Series?.First429At is not null;
        var block = Loglig2053ProbeBlockRules.After(open, status, is429Event, attempt.RetryAfterSeconds, nowUtc, measure);
        return new Loglig2053ProbeOutcome(
            status, nowUtc, process, attempt.HttpStatus, attempt.RetryAfterSeconds, attempt.BlockedUntilUtc,
            streak, requestsToday, requestsSince, SinceDay(previous), Last429Before(previous), attempt.ErrorMessage,
            Loglig2053ProbeUserAgent.Parse(attempt.UserAgent), attempt.Denial, block, attempt.Series);
    }

    /// <summary>
    /// Итог одной строкой для истории /Admin/Jobs: «200 · проб подряд без 429: 7 · запросов процесса за сутки: 3»,
    /// «429 · Retry-After 45182 с (до 17.12 00:00 IL) · запросов с прошлого 429: 23 (проб 7)»,
    /// «всё ещё 429 · блок длится ≥ 45 мин (проверка 3)», «200 · блок длился ≤ 1 ч 15 мин (Retry-After обещал …)»,
    /// «серия: 429 на 23-м запросе за 2 мин 12 с …», «закрыто до 17.12 00:00 IL — запрос не отправлен»,
    /// «сбой: … — ответа нет». У отправленного запроса в конце — «· UA: neutral» / «· UA: none».
    /// </summary>
    public static string Summary(Loglig2053ProbeOutcome o) => o.Status == Blocked ? Body(o) : $"{Body(o)} · UA: {Loglig2053ProbeUserAgent.Parse(o.UserAgent)}";

    /// <summary>Итог без режима User-Agent (у «закрыто» запроса не было — режим не пишется).</summary>
    private static string Body(Loglig2053ProbeOutcome o) => o.Status switch
    {
        Ok when o.Block is { MeasuredSeconds: not null } b => Loglig2053ProbeBlockRules.ClosedText(o.HttpStatus, b),
        Ok => $"{o.HttpStatus?.ToString(CultureInfo.InvariantCulture) ?? "ответ"} · проб подряд без 429: {o.ProbesSinceLast429}"
              + (o.RequestsTodayProcess is { } today ? $" · запросов процесса за сутки: {today}" : ""),
        TooMany => "429 · "
                   + (o.RetryAfterSeconds is { } s ? $"Retry-After {s} с" : "без Retry-After")
                   + (o.BlockedUntilUtc is { } until ? $" (до {Il(until)})" : "")
                   + (o.Previous429AtUtc is null ? " · запросов с начала счётчика: " : " · запросов с прошлого 429: ")
                   + (o.RequestsSinceLast429Process?.ToString(CultureInfo.InvariantCulture) ?? "?")
                   + $" (проб {o.ProbesSinceLast429})"
                   + (o.Denial is { } d ? $" · {OutboundDenialRules.Text(d)}" : "")
                   + (o.Block is not null ? " · дальше — замер блока" : ""),
        Still => Loglig2053ProbeBlockRules.StillText(o),
        Series => Loglig2053ProbeSeriesRules.Text(o),
        Blocked => o.BlockedUntilUtc is { } until
            ? $"закрыто до {Il(until)} — запрос не отправлен"
            : "закрыто — запрос не отправлен",
        _ => $"сбой: {o.ErrorMessage ?? "?"} — ответа нет"
             + (Loglig2053ProbeBlockRules.IsMeasuring(o) ? $" · замер блока идёт (проверок {o.Block!.Checks})" : ""),
    };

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
    /// Раздел «Проба :2053» карточки дашборда: включатель и шаг, последняя проба, счёт подряд без 429, следующая, замер
    /// блока (идёт ли, с какого 429, проверок), последняя серия и до <see cref="RecentLimit"/> последних 429 из журнала со
    /// столбцом «длился» (журнал держит 50 прогонов задачи — старее не видно).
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
        var streak = latestParsed is null || Is429Event(latestParsed) || latestParsed.Status == Still
            ? 0 : latestParsed.ProbesSinceLast429;

        var recent = parsed
            .Where(Is429Event)
            .Take(RecentLimit)
            .Select(o =>
            {
                var (lasted, lastedSeconds) = Loglig2053ProbeBlockRules.Lasted(o, parsed, config.BlockCheckMinutes);
                return new Loglig2053Probe429(
                    o.AtUtc, Il(o.AtUtc), o.Process, o.ProbesSinceLast429, o.RequestsSinceLast429Process, o.RequestsSinceDay,
                    o.RetryAfterSeconds, o.RetryAfterSeconds is { } s ? Duration(s) : "нет",
                    o.BlockedUntilUtc, o.BlockedUntilUtc is { } u ? Il(u) : null, Loglig2053ProbeUserAgent.Parse(o.UserAgent),
                    o.Denial?.Source, o.Denial is { } d ? OutboundDenialRules.Text(d) : null, lasted, lastedSeconds);
            })
            .ToList();

        var measuring = Loglig2053ProbeBlockRules.Measuring(latestParsed, config.BlockCheckMinutes) ? latestParsed!.Block : null;
        var interval = Loglig2053ProbeBlockRules.Interval(latestParsed, TimeSpan.FromHours(intervalHours), config.BlockCheckMinutes);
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
            BlockCheckMinutes: config.BlockCheckMinutes,
            MeasuringSince: measuring?.StartedAtUtc, MeasuringSinceText: measuring is null ? null : Il(measuring.StartedAtUtc),
            MeasuringChecks: measuring?.Checks ?? 0,
            SeriesEnabled: config.SeriesEnabled, SeriesMax: config.SeriesMax, SeriesGapSeconds: config.SeriesGapSeconds,
            LastSeries: lastSeries is null ? null : Loglig2053ProbeSeriesRules.Line(lastSeries));
    }

    /// <summary>Карточка по старым параметрам (замер — умолчание, серия выключена).</summary>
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
