using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Swimm.API.Telemetry;
using Swimm.Application.Constants;
using Swimm.Application.Mapping;

namespace Swimm.API.Hosting;

/// <summary>Настройки учёта читающих клиентов (раздел <c>ReadApi:Watch</c>); умолчания — в <see cref="ReadApiRules"/>.</summary>
public sealed record ReadApiWatchOptions(
    bool Enabled, int SuspectPerHour, int SuspectSwimmersPerHour, int SuspectCompetitionsPerHour, int SummaryEveryMinutes)
{
    /// <summary>Читает раздел один раз при старте; значение ≤ 0 — берём умолчание.</summary>
    public static ReadApiWatchOptions FromConfiguration(IConfiguration config)
    {
        var section = config.GetSection(ReadApiRules.WatchConfigSection);
        return new ReadApiWatchOptions(
            section.GetValue("Enabled", true),
            Positive(section.GetValue<int?>("SuspectPerHour"), ReadApiRules.SuspectPerHour),
            Positive(section.GetValue<int?>("SuspectSwimmersPerHour"), ReadApiRules.SuspectSwimmersPerHour),
            Positive(section.GetValue<int?>("SuspectCompetitionsPerHour"), ReadApiRules.SuspectCompetitionsPerHour),
            Positive(section.GetValue<int?>("SummaryEveryMinutes"), ReadApiRules.SummaryEveryMinutes));
    }

    private static int Positive(int? value, int fallback) => value is > 0 ? value.Value : fallback;
}

/// <summary>
/// Что учёт знает о клиенте после учёта запроса — вход лестницы ступеней З3а (<see cref="ReadApiDegrade"/>).
/// </summary>
/// <param name="Key">Ключ лимитера: <c>u:{userId}</c> / <c>ip:{адрес}</c>.</param>
/// <param name="Hash">Суточный хэш ключа — тот же, что в записях учёта.</param>
/// <param name="HourRequests">Запросов ключа за текущий час, ВКЛЮЧАЯ этот.</param>
/// <param name="UserAgentClass">Класс User-Agent первого запроса часа.</param>
/// <param name="SignedIn">Ключ вошедшего.</param>
/// <param name="HourSwimmers">Разных пловцов за текущий час, включая этот запрос (ступень по разнообразию, З3в).</param>
/// <param name="HourCompetitions">Разных соревнований за текущий час, включая этот запрос.</param>
/// <param name="PeakMinutePages">Пик страниц (HTML) за скользящую минуту в текущем часу — ступень по темпу (З3д).</param>
public readonly record struct ReadApiTally(string Key, string Hash, int HourRequests, string UserAgentClass, bool SignedIn,
    int HourSwimmers = 0, int HourCompetitions = 0, int PeakMinutePages = 0);

/// <summary>
/// Учёт читающих клиентов за час и две записи в лог — этап З2а защиты от выкачки
/// (<c>docs/plans/api-scrape-protection-plan.md</c>): «подозрительный клиент» (раз в час на ключ) и
/// сводка раз в несколько минут. Считаются ровно те запросы, у которых
/// <see cref="ReadApiRateLimiter.PartitionKey"/> не <c>null</c>.
/// <para>Наружу уходит только хэш ключа: HMAC с солью из памяти процесса, меняется каждые сутки по
/// Израилю (образец — <c>DailyVisitors</c>). Сырой IP в сводку не попадает.
/// Исключения: запись «подозрительный клиент» — в ней адрес и id вошедшего пишутся как есть (решение
/// Влада 07.12.2026 — иначе не узнать, кто качает, и нечем блокировать на этапе З3); и id вошедшего в десятке
/// сводки (<c>u</c>, решение Влада 11.12.2026 — чтобы страница называла вошедшего по имени, а не хэшем;
/// у не вошедшего поля нет).</para>
/// <para>Фоновой службы нет: сводка пишется на первом учтённом запросе после истечения интервала.
/// Состояние — в памяти процесса (перезапуск его обнуляет), на два экземпляра сайта не рассчитано.</para>
/// </summary>
public sealed class ReadApiWatch
{
    /// <summary>Категория логгера; под неё в телеметрии открыт уровень Information (SwimmTelemetryExtensions).</summary>
    public const string LoggerCategory = "Swimm.ReadApiWatch";

    private static readonly EventId SuspectEvent = new(4101, "scrape-suspect");
    private static readonly EventId SummaryEvent = new(4102, "read-api-summary");

    private const string SuspectTemplate =
        "scrape-suspect {Key} reason={Reason} requests={Requests} rejected={Rejected} swimmers={Swimmers} competitions={Competitions} ua={UserAgentClass} signedIn={SignedIn} paths={TopPaths} user={UserId} ip={Ip}";

    private const string SummaryTemplate =
        "read-api-summary minutes={Minutes} requests={Requests} api={ApiRequests} pages={PageRequests} rejected={Rejected} keys={Keys} suspects={Suspects} perMinute={PerMinute} perDay={PerDay} top={Top} stripped={Stripped}";

    private static readonly TimeSpan IdleKeyLifetime = TimeSpan.FromHours(2);

    private readonly ReadApiWatchOptions _options;
    private readonly ReadApiLimits _limits;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly int _maxKeys;
    private readonly TimeSpan _summaryEvery;

    private readonly ConcurrentDictionary<string, KeyState> _keys = new();

    // Соль суток: неизменяемая запись, подменяется целиком.
    private sealed record SaltInfo(DateOnly Day, byte[] Salt, int Version);
    private SaltInfo _salt = new(default, [], 0);
    private readonly Lock _saltGate = new();

    // Итоги интервала сводки.
    private readonly Lock _gate = new();
    private int _intervalId;
    private DateTimeOffset? _intervalStart;
    private Totals _totals;

    private struct Totals
    {
        public int Requests, Api, Pages, Rejected, Suspects;
        // Ответов, отданных урезанными (ступень 2, З3б).
        public int Stripped;
    }

    private sealed class KeyState(string hashKey)
    {
        public readonly string RawKey = hashKey;
        public string Hash = "";
        public int HashVersion = -1;
        public bool SignedIn = hashKey.StartsWith("u:", StringComparison.Ordinal);

        // За час.
        public long Hour = -1;
        public int Requests, Api, Pages, Rejected;
        public readonly HashSet<int> Swimmers = [];
        public readonly HashSet<int> Competitions = [];
        public readonly Dictionary<string, int> Paths = [];
        public string UserAgentClass = "";
        public bool Flagged;
        // Наивысшая ступень, о которой в этом часу уже есть запись read-api-degrade (З3а).
        public int LoggedStage;

        // Темп страниц (З3д): две минутные корзины и пик скользящей минуты за час.
        public long PageMinute = -1;
        public int PagesThisMinute, PagesPrevMinute, PeakMinutePages;

        // За интервал сводки.
        public int IntervalId = -1;
        public int IntervalRequests, IntervalRejected, IntervalStripped;
        // Первый и последний запрос ключа в интервале: сводка пишется на следующем запросе к сайту (бывает через
        // десятки минут), поэтому время самой записи — не время запросов клиента.
        public DateTimeOffset IntervalFirst, IntervalLast;

        public DateTimeOffset LastSeen;
    }

    public ReadApiWatch(ReadApiWatchOptions options, ReadApiLimits limits, TimeProvider time, ILoggerFactory loggers)
        : this(options, limits, time, loggers, ReadApiRules.MaxWatchedKeys) { }

    /// <summary>Потолок ключей параметром — для теста потолка.</summary>
    internal ReadApiWatch(ReadApiWatchOptions options, ReadApiLimits limits, TimeProvider time, ILoggerFactory loggers, int maxKeys)
    {
        _options = options;
        _limits = limits;
        _time = time;
        _log = loggers.CreateLogger(LoggerCategory);
        _maxKeys = maxKeys;
        _summaryEvery = TimeSpan.FromMinutes(options.SummaryEveryMinutes);
    }

    /// <summary>Сколько ключей сейчас в памяти (для тестов).</summary>
    internal int KeyCount => _keys.Count;

    /// <summary>
    /// Учитывает запрос. <paramref name="rejected"/> — запрос отбит лимитером (429): он и запрос, и отказ.
    /// Не читающий запрос (статика, POST, прогрев) — выход без аллокаций.
    /// Возвращает счётчик клиента для ступеней З3а; <c>null</c> — запрос не учтён (не чтение, учёт выключен,
    /// потолок ключей).
    /// </summary>
    public ReadApiTally? Record(HttpContext http, bool rejected)
    {
        if (!_options.Enabled) return null;
        var key = ReadApiRateLimiter.PartitionKey(http);
        if (key is null) return null;

        var request = http.Request;
        var path = request.Path.Value ?? "";
        var isApi = ReadApiRules.Classify(request.Method, path) == ReadApiRules.ReadKind.Api;
        var now = _time.GetUtcNow();

        if (!_keys.TryGetValue(key, out var state))
        {
            if (_keys.Count >= _maxKeys) return null; // потолок: новый ключ сверх него не учитываем
            state = _keys.GetOrAdd(key, k => new KeyState(k) { LastSeen = now }); // LastSeen сразу: вычистка сводки не тронет свежий ключ
        }

        // Итоги интервала: если пора — снимок старого, свои счётчики пишем уже в новый.
        Totals? due = null;
        DateTimeOffset dueStart = default;
        int interval, dueInterval = 0;
        lock (_gate)
        {
            if (_intervalStart is { } start && now - start >= _summaryEvery)
            {
                due = _totals;
                dueStart = start;
                dueInterval = _intervalId;
                _totals = default;
                _intervalId++;
                _intervalStart = null;
            }
            _intervalStart ??= now;
            _totals.Requests++;
            if (isApi) _totals.Api++; else _totals.Pages++;
            if (rejected) _totals.Rejected++;
            interval = _intervalId;
        }

        // Сводка — ДО учёта этого запроса: она читает счётчики старого интервала, а запрос идёт в новый.
        if (due is { } snapshot) WriteSummary(snapshot, dueStart, dueInterval, now);
        var suspect = Account(state, request, path, isApi, rejected, now, interval, out var tally);

        if (suspect is not null)
        {
            lock (_gate) _totals.Suspects++;
            _log.LogWarning(SuspectEvent, SuspectTemplate,
                suspect.Key, suspect.Reason, suspect.Requests, suspect.Rejected, suspect.Swimmers,
                suspect.Competitions, suspect.UserAgentClass, suspect.SignedIn, suspect.TopPaths, suspect.UserId, suspect.Ip);
        }
        return tally;
    }

    /// <summary>
    /// Ступень З3а поднялась до <paramref name="stage"/>: <c>true</c> — о ней в этом часу ещё не писали, пора
    /// записать <c>read-api-degrade</c>. Не чаще одной записи на ключ на ступень в час; переход сразу 0 → 2 —
    /// одна запись, о ступени 2. Ключа в учёте нет — <c>false</c>.
    /// </summary>
    public bool TryRaiseStage(string key, int stage)
    {
        if (!_keys.TryGetValue(key, out var state)) return false;
        lock (state)
        {
            if (stage <= state.LoggedStage) return false;
            state.LoggedStage = stage;
            return true;
        }
    }

    /// <summary>
    /// Запрос, уже учтённый как обычный, отбит ступенью З3а (429): прибавляем отказ клиенту и сводке. В сводке
    /// он неотличим от отказа лимита — как и снаружи.
    /// </summary>
    public void CountRejected(string key)
    {
        if (!_options.Enabled || !_keys.TryGetValue(key, out var state)) return;
        int interval;
        lock (_gate)
        {
            _totals.Rejected++;
            interval = _intervalId;
        }
        lock (state)
        {
            state.Rejected++;
            if (state.IntervalId == interval) state.IntervalRejected++;
        }
    }

    /// <summary>
    /// Ответ клиенту отдан урезанным — ступень 2 «без наших выводов» (З3б): прибавляем сводке (<c>stripped</c>) и
    /// клиенту (<c>st</c> в десятке сводки). По ним /Admin/ApiProtection видит, что урезание сработало.
    /// </summary>
    public void CountStripped(string key)
    {
        if (!_options.Enabled || !_keys.TryGetValue(key, out var state)) return;
        int interval;
        lock (_gate)
        {
            _totals.Stripped++;
            interval = _intervalId;
        }
        lock (state)
        {
            if (state.IntervalId == interval) state.IntervalStripped++;
        }
    }

    private sealed record SuspectRecord(
        string Key, string Reason, int Requests, int Rejected, int Swimmers, int Competitions,
        string UserAgentClass, bool SignedIn, string TopPaths, string UserId, string Ip);

    /// <summary>Обновляет состояние ключа под его замком; возвращает запись «подозрительный», если порог пересечён сейчас.</summary>
    private SuspectRecord? Account(
        KeyState state, HttpRequest request, string path, bool isApi, bool rejected, DateTimeOffset now, int interval,
        out ReadApiTally tally)
    {
        var hour = now.UtcTicks / TimeSpan.TicksPerHour;
        var hashed = Salt(now);
        var template = ReadApiRules.PathTemplate(path);
        var swimmers = new List<int>(2);
        var competitions = new List<int>(2);
        ReadApiRules.CollectIds(path, request.QueryString.Value, swimmers, competitions);

        lock (state)
        {
            if (state.Hour != hour)
            {
                state.Hour = hour;
                state.Requests = state.Api = state.Pages = state.Rejected = 0;
                state.Swimmers.Clear();
                state.Competitions.Clear();
                state.Paths.Clear();
                state.Flagged = false;
                state.LoggedStage = 0;
                state.PeakMinutePages = 0; // корзины минут не трогаем: серия поперёк границы часа — всё ещё серия
                var ua = request.Headers.UserAgent.ToString();
                state.UserAgentClass = string.IsNullOrEmpty(ua) ? "empty" : RequestSource.Classify(ua, false, null);
            }
            if (state.HashVersion != hashed.Version)
            {
                state.Hash = Hash(hashed.Salt, state.RawKey);
                state.HashVersion = hashed.Version;
            }
            if (state.IntervalId != interval)
            {
                state.IntervalId = interval;
                state.IntervalRequests = state.IntervalRejected = state.IntervalStripped = 0;
                state.IntervalFirst = now;
            }

            state.LastSeen = now;
            state.IntervalLast = now;
            state.Requests++;
            state.IntervalRequests++;
            if (isApi) state.Api++; else state.Pages++;
            if (rejected) { state.Rejected++; state.IntervalRejected++; }

            if (!isApi)
            {
                var minute = now.UtcTicks / TimeSpan.TicksPerMinute;
                if (state.PageMinute != minute)
                {
                    state.PagesPrevMinute = state.PageMinute == minute - 1 ? state.PagesThisMinute : 0;
                    state.PagesThisMinute = 0;
                    state.PageMinute = minute;
                }
                state.PagesThisMinute++;
                var pace = ReadApiRules.SlidingMinute(state.PagesThisMinute, state.PagesPrevMinute,
                    now.UtcTicks % TimeSpan.TicksPerMinute / (double)TimeSpan.TicksPerMinute);
                if (pace > state.PeakMinutePages) state.PeakMinutePages = pace;
            }

            foreach (var id in swimmers)
                if (state.Swimmers.Count < ReadApiRules.MaxIdsPerKey) state.Swimmers.Add(id);
            foreach (var id in competitions)
                if (state.Competitions.Count < ReadApiRules.MaxIdsPerKey) state.Competitions.Add(id);

            if (state.Paths.TryGetValue(template, out var count)) state.Paths[template] = count + 1;
            else if (state.Paths.Count < ReadApiRules.MaxPathTemplatesPerKey) state.Paths[template] = 1;

            tally = new ReadApiTally(state.RawKey, state.Hash, state.Requests, state.UserAgentClass, state.SignedIn,
                state.Swimmers.Count, state.Competitions.Count, state.PeakMinutePages);

            if (state.Flagged) return null;
            var reason =
                state.Requests >= _options.SuspectPerHour ? "requests"
                : state.Swimmers.Count >= _options.SuspectSwimmersPerHour ? "swimmers"
                : state.Competitions.Count >= _options.SuspectCompetitionsPerHour ? "competitions"
                : null;
            if (reason is null) return null;

            state.Flagged = true;
            return new SuspectRecord(state.Hash, reason, state.Requests, state.Rejected, state.Swimmers.Count,
                state.Competitions.Count, state.UserAgentClass, state.SignedIn, TopPaths(state.Paths),
                // Только здесь наружу уходит сам клиент: id вошедшего (ключ «u:<id>») и адрес запроса, пробившего порог.
                state.SignedIn ? state.RawKey[2..] : "",
                VisitorTelemetry.Normalize(request.HttpContext.Connection.RemoteIpAddress) ?? "unknown");
        }
    }

    private static string TopPaths(Dictionary<string, int> paths) =>
        string.Join(';', paths.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(5)
            .Select(p => p.Key + "=" + p.Value.ToString(CultureInfo.InvariantCulture)));

    private sealed record TopItem(
        [property: JsonPropertyName("k")] string Key,
        [property: JsonPropertyName("n")] int Requests,
        [property: JsonPropertyName("r")] int Rejected,
        [property: JsonPropertyName("h")] int HourRequests,
        [property: JsonPropertyName("ua")] string UserAgentClass,
        [property: JsonPropertyName("s")] bool SignedIn,
        [property: JsonPropertyName("f")] bool Flagged,
        [property: JsonPropertyName("sw")] int Swimmers,
        [property: JsonPropertyName("c")] int Competitions,
        [property: JsonPropertyName("st")] int Stripped,
        [property: JsonPropertyName("t0")] DateTimeOffset First,
        [property: JsonPropertyName("t1")] DateTimeOffset Last,
        // Пик страниц за минуту в текущем часу (З3д, с 18.12.2026).
        [property: JsonPropertyName("pm")] int PeakMinutePages,
        // Id вошедшего (ключ «u:<id>»); у не вошедшего поля в JSON нет.
        [property: JsonPropertyName("u"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? UserId);

    private void WriteSummary(Totals totals, DateTimeOffset start, int intervalId, DateTimeOffset now)
    {
        var items = new List<TopItem>();
        foreach (var state in _keys.Values)
        {
            lock (state)
            {
                if (state.IntervalId != intervalId || state.IntervalRequests == 0) continue;
                items.Add(new TopItem(state.Hash, state.IntervalRequests, state.IntervalRejected, state.Requests,
                    state.UserAgentClass, state.SignedIn, state.Flagged, state.Swimmers.Count, state.Competitions.Count,
                    state.IntervalStripped, ToSecond(state.IntervalFirst), ToSecond(state.IntervalLast),
                    state.PeakMinutePages, state.SignedIn ? state.RawKey[2..] : null));
            }
        }

        var top = items.OrderByDescending(i => i.Requests).ThenBy(i => i.Key, StringComparer.Ordinal).Take(10).ToList();
        var minutes = Math.Round((now - start).TotalMinutes, 1);
        _log.LogInformation(SummaryEvent, SummaryTemplate,
            minutes, totals.Requests, totals.Api, totals.Pages, totals.Rejected, items.Count, totals.Suspects,
            _limits.PerMinute, _limits.PerDay, JsonSerializer.Serialize(top), totals.Stripped);

        // Ключи, не появлявшиеся 2 часа, выбрасываем — иначе память растёт весь срок жизни процесса.
        var cutoff = now - IdleKeyLifetime;
        foreach (var pair in _keys)
        {
            bool idle;
            lock (pair.Value) idle = pair.Value.LastSeen < cutoff;
            if (idle) _keys.TryRemove(pair.Key, out _);
        }
    }

    /// <summary>Время в десятке сводки — UTC с точностью до секунды: строка короче, точнее странице не нужно.</summary>
    private static DateTimeOffset ToSecond(DateTimeOffset t) =>
        new(t.UtcTicks - t.UtcTicks % TimeSpan.TicksPerSecond, TimeSpan.Zero);

    /// <summary>Соль текущих суток по Израилю; новая — 32 случайных байта в памяти.</summary>
    private SaltInfo Salt(DateTimeOffset now)
    {
        var day = DateOnly.FromDateTime(IsraelTime.ToLocal(now.UtcDateTime));
        var current = Volatile.Read(ref _salt);
        if (current.Day == day) return current;
        lock (_saltGate)
        {
            current = _salt;
            if (current.Day != day)
            {
                current = new SaltInfo(day, RandomNumberGenerator.GetBytes(32), current.Version + 1);
                Volatile.Write(ref _salt, current);
            }
            return current;
        }
    }

    private static string Hash(byte[] salt, string rawKey) =>
        Convert.ToBase64String(HMACSHA256.HashData(salt, Encoding.UTF8.GetBytes(rawKey)))[..12];
}
