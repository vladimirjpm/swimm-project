using System.Net;
using Swimm.API.Telemetry;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Hosting;

/// <summary>Настройки ступеней (раздел <c>ReadApi:Degrade</c>); умолчания — в <see cref="ReadApiRules"/>.</summary>
public sealed record ReadApiDegradeOptions(
    bool Enabled,
    int Stage1PerHour,
    int Stage2PerHour,
    int Stage3PerHour,
    int SignedInMultiplier,
    int DelayMinMs,
    int DelayMaxMs,
    int MaxSleepingPerKey,
    int MaxSleepingTotal,
    ReadApiAccessList AlwaysAllow,
    ReadApiAccessList ForceStage2,
    ReadApiAccessList ForceStage3,
    bool StripDerived)
{
    /// <summary>Умолчания кода, списки пустые.</summary>
    public static ReadApiDegradeOptions Default { get; } = new(true,
        ReadApiRules.Stage1PerHour, ReadApiRules.Stage2PerHour, ReadApiRules.Stage3PerHour, ReadApiRules.SignedInMultiplier,
        ReadApiRules.DelayMinMs, ReadApiRules.DelayMaxMs, ReadApiRules.MaxSleepingPerKey, ReadApiRules.MaxSleepingTotal,
        ReadApiAccessList.Empty, ReadApiAccessList.Empty, ReadApiAccessList.Empty, true);

    /// <summary>
    /// Читает раздел один раз при старте; число ≤ 0 — умолчание. Списки — массивы строк
    /// (<c>ReadApi__Degrade__ForceStage3__0=203.0.113.0/24</c>); в одной строке можно несколько через запятую.
    /// </summary>
    public static ReadApiDegradeOptions FromConfiguration(IConfiguration config)
    {
        var s = config.GetSection(ReadApiRules.DegradeConfigSection);
        var min = Positive(s.GetValue<int?>("DelayMinMs"), ReadApiRules.DelayMinMs);
        var max = Positive(s.GetValue<int?>("DelayMaxMs"), ReadApiRules.DelayMaxMs);
        return new ReadApiDegradeOptions(
            s.GetValue("Enabled", true),
            Positive(s.GetValue<int?>("Stage1PerHour"), ReadApiRules.Stage1PerHour),
            Positive(s.GetValue<int?>("Stage2PerHour"), ReadApiRules.Stage2PerHour),
            Positive(s.GetValue<int?>("Stage3PerHour"), ReadApiRules.Stage3PerHour),
            Positive(s.GetValue<int?>("SignedInMultiplier"), ReadApiRules.SignedInMultiplier),
            min, Math.Max(min, max),
            Positive(s.GetValue<int?>("MaxSleepingPerKey"), ReadApiRules.MaxSleepingPerKey),
            Positive(s.GetValue<int?>("MaxSleepingTotal"), ReadApiRules.MaxSleepingTotal),
            List(s, "AlwaysAllow"), List(s, "ForceStage2"), List(s, "ForceStage3"),
            // З3б: выключатель урезания без выката — ступень 2 тогда снова только задержка, как в З3а.
            s.GetValue("StripDerived", true));
    }

    private static int Positive(int? value, int fallback) => value is > 0 ? value.Value : fallback;

    /// <summary>Массив (<c>X__0</c>, <c>X__1</c>) или одна строка (<c>X=a,b</c>) — обе формы.</summary>
    private static ReadApiAccessList List(IConfigurationSection section, string name)
    {
        var list = section.GetSection(name);
        var values = list.GetChildren().Select(c => c.Value).Append(list.Value);
        return ReadApiAccessList.Parse(values);
    }
}

/// <summary>
/// Лестница ступеней — этап З3а защиты читающего API от выкачки (<c>docs/plans/api-scrape-protection-plan.md</c>).
/// Ступень — по часовому счётчику учёта З2а (<see cref="ReadApiWatch"/>, второго учёта нет):
/// <list type="bullet">
/// <item>0 — норма;</item>
/// <item>1 «медленно» (&gt; 1 000/час) — случайная задержка 1–3 с;</item>
/// <item>2 «без наших выводов» (&gt; 2 000/час) — задержка, как ступень 1, и урезание ответа (З3б): из JSON уходят
///   поля реестра <see cref="DerivedFieldRules"/>, у страниц — SEO-тело. Урезает <see cref="ReadApiStripFilter"/> ПОСЛЕ
///   кэша, по флагу <see cref="StripsDerived"/>; выключатель — <see cref="ReadApiDegradeOptions.StripDerived"/>;</item>
/// <item>3 (&gt; 5 000/час) — 429, тот же ответ, что у лимитера (<see cref="ReadApiRateLimiter.WriteRejectionAsync"/>).</item>
/// </list>
/// <para><b>Разнообразие (З3в).</b> Клиент, обошедший за час 200 разных пловцов или 100 разных соревнований
/// (<see cref="ReadApiRules.DiversityStage2"/>), получает ступень 2 сразу, при любом числе запросов; причина записи —
/// <see cref="ReasonDiversity"/>. Выключатель и пороги — параметры /Admin/Settings (<see cref="ReadApiRules.DiversityStage2Key"/>,
/// <see cref="ReadApiRules.DiversitySwimmersKey"/>, <see cref="ReadApiRules.DiversityCompetitionsKey"/>): читаются на каждый
/// запрос из памяти процесса, правка из ProdAdmin доходит мостом кэша без перезапуска сайта.</para>
/// <para><b>Боты и темп (З3д, 18.12.2026).</b> Клиент, сам назвавшийся роботом (класс User-Agent <c>bot</c>), считается по
/// своему потолку — <see cref="ReadApiRules.BotStage1PerHour"/> / <see cref="ReadApiRules.BotStage2PerHour"/> /
/// <see cref="ReadApiRules.BotStage3PerHour"/> запросов в час и <see cref="ReadApiRules.BotDiversityPerHour"/> разных пловцов
/// или соревнований (причины <see cref="ReasonBotThreshold"/>, <see cref="ReasonBotDiversity"/>). Любой клиент, открывший за
/// минуту <see cref="ReadApiRules.PagePacePerMinute"/> страниц (HTML), — ступень 2 до конца часа (<see cref="ReasonPace"/>):
/// человеку такой темп не под силу, как бы клиент ни назвался. Выключатели и пороги — /Admin/Settings.</para>
/// Вошедшему пороги × <see cref="ReadApiDegradeOptions.SignedInMultiplier"/>. Ручные списки: <c>AlwaysAllow</c>
/// снимает ступени (лимит З1 — нет), <c>ForceStage2</c>/<c>ForceStage3</c> поднимают ступень не ниже своей.
/// Проверенные поисковые роботы (<see cref="SearchBotVerifier"/>) порогами не деградируются.
/// <para><b>Тихо:</b> ни заголовка, ни поля, ни текста о ступени. Задержка — <see cref="Task.Delay(TimeSpan, TimeProvider, CancellationToken)"/>
/// на <c>RequestAborted</c>: поток не держится, ушедший клиент снимает ожидание.</para>
/// <para><b>Потолок «спящих».</b> Задержка дешёва для потока, но не для соединения: вор, пустивший сотни запросов
/// параллельно, держал бы сотни сокетов и контекстов, а наша задержка лишь умножала бы их число. Поэтому на ключ
/// спит не больше <see cref="ReadApiDegradeOptions.MaxSleepingPerKey"/> запросов (браузеру хватает с запасом), всего —
/// не больше <see cref="ReadApiDegradeOptions.MaxSleepingTotal"/>; сверх — сразу 429, как у лимитера.</para>
/// <para>Состояние — в памяти процесса (один экземпляр сайта, план §6).</para>
/// </summary>
public sealed class ReadApiDegrade
{
    private static readonly EventId DegradeEvent = new(4103, "read-api-degrade");

    private const string DegradeTemplate =
        "read-api-degrade {Key} stage={Stage} reason={Reason} requests={Requests} ua={UserAgentClass} signedIn={SignedIn} user={UserId} ip={Ip}";

    /// <summary>Ключ <c>HttpContext.Items</c> со ступенью запроса (только ступени ≥ 1).</summary>
    private static readonly object StageItem = new();

    /// <summary>Ключ <c>HttpContext.Items</c>: ответ этого запроса урезать (ступень 2 и урезание включено).</summary>
    private static readonly object StripItem = new();

    /// <summary>Причины записи <c>read-api-degrade</c>.</summary>
    public const string ReasonThreshold = "threshold";
    public const string ReasonDiversity = "diversity";
    public const string ReasonBotThreshold = "bot-threshold";
    public const string ReasonBotDiversity = "bot-diversity";
    public const string ReasonPace = "pace";
    public const string ReasonForceStage2 = "force-stage2";
    public const string ReasonForceStage3 = "force-stage3";

    private readonly ReadApiDegradeOptions _options;
    private readonly ReadApiWatch _watch;
    private readonly SearchBotVerifier _bots;
    private readonly TimeProvider _time;
    private readonly ILogger _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly ISettingsService? _settings;

    private readonly Lock _sleepGate = new();
    private readonly Dictionary<string, int> _sleeping = new(StringComparer.Ordinal);
    private int _sleepingTotal;

    public ReadApiDegrade(ReadApiDegradeOptions options, ReadApiWatch watch, SearchBotVerifier bots, TimeProvider time,
        ILoggerFactory loggers, ISettingsService settings)
        : this(options, watch, bots, time, loggers, null, settings) { }

    /// <summary>
    /// <paramref name="delay"/> — подмена задержки для тестов (иначе <c>Task.Delay</c> на часах <paramref name="time"/>);
    /// <paramref name="settings"/> null — параметры разнообразия по умолчанию кода.
    /// </summary>
    internal ReadApiDegrade(ReadApiDegradeOptions options, ReadApiWatch watch, SearchBotVerifier bots, TimeProvider time,
        ILoggerFactory loggers, Func<TimeSpan, CancellationToken, Task>? delay, ISettingsService? settings = null)
    {
        _settings = settings;
        _options = options;
        _watch = watch;
        _bots = bots;
        _time = time;
        _log = loggers.CreateLogger(ReadApiWatch.LoggerCategory);
        _delay = delay ?? ((d, ct) => Task.Delay(d, time, ct));

        var invalid = options.AlwaysAllow.Invalid.Concat(options.ForceStage2.Invalid).Concat(options.ForceStage3.Invalid).ToList();
        if (invalid.Count > 0)
            _log.LogWarning("ReadApi:Degrade: не разобраны элементы списков ({Count}): {Items}", invalid.Count, string.Join(", ", invalid));
    }

    /// <summary>Сколько запросов сейчас «спит» (для тестов).</summary>
    internal int SleepingTotal { get { lock (_sleepGate) return _sleepingTotal; } }

    /// <summary>
    /// Ступень запроса — шов для З3б: урезание ответа читает её здесь. Только для читающих запросов после
    /// middleware ступеней; у остальных — <see cref="ReadApiRules.Stage.Normal"/>.
    /// </summary>
    public static ReadApiRules.Stage StageOf(HttpContext http) =>
        http.Items.TryGetValue(StageItem, out var v) && v is ReadApiRules.Stage s ? s : ReadApiRules.Stage.Normal;

    /// <summary>
    /// Урезать ли ответ этого запроса (З3б): ступень 2 «без наших выводов» и <see cref="ReadApiDegradeOptions.StripDerived"/>.
    /// Читают <see cref="ReadApiStripFilter"/> (JSON), <c>CachedJson</c> (не отвечать 304 на полный ETag) и SEO-страницы.
    /// </summary>
    public static bool StripsDerived(HttpContext http) => http.Items.ContainsKey(StripItem);

    /// <summary>
    /// Применяет ступень к уже учтённому запросу. <c>true</c> — пропускать дальше (возможно, после задержки);
    /// <c>false</c> — ответ уже написан (429) или клиент ушёл, дальше не идти.
    /// <paramref name="tally"/> — итог <see cref="ReadApiWatch.Record"/>; <c>null</c> (учёт выключен или забит)
    /// — пороги не работают, ручные списки — да.
    /// </summary>
    public ValueTask<bool> ApplyAsync(HttpContext http, ReadApiTally? tally)
    {
        if (!_options.Enabled) return ValueTask.FromResult(true);
        var key = tally?.Key ?? ReadApiRateLimiter.PartitionKey(http);
        if (key is null) return ValueTask.FromResult(true); // не чтение или прогрев — мимо, как у лимитера

        var signedIn = key.StartsWith("u:", StringComparison.Ordinal);
        var requests = tally?.HourRequests ?? 0;
        var ip = http.Connection.RemoteIpAddress;
        if (ip is { IsIPv4MappedToIPv6: true }) ip = ip.MapToIPv4();

        var (allowed, forced, forcedReason) = Manual(key, ip);
        if (allowed) return ValueTask.FromResult(true);

        // З3д: назвавшийся роботом считается по своему потолку (не мягче общего).
        var bot = tally is { UserAgentClass: RequestSource.Bot } && Flag(ReadApiRules.BotLimitsKey);
        var (s1, s2, s3) = (_options.Stage1PerHour, _options.Stage2PerHour, _options.Stage3PerHour);
        if (bot)
        {
            s1 = ReadApiRules.BotThreshold(Number(ReadApiRules.BotStage1Key, ReadApiRules.BotStage1PerHour), s1);
            s2 = ReadApiRules.BotThreshold(Number(ReadApiRules.BotStage2Key, ReadApiRules.BotStage2PerHour), s2);
            s3 = ReadApiRules.BotThreshold(Number(ReadApiRules.BotStage3Key, ReadApiRules.BotStage3PerHour), s3);
        }
        var stage = ReadApiRules.DegradeStage(requests, signedIn, s1, s2, s3, _options.SignedInMultiplier);
        var reason = bot ? ReasonBotThreshold : ReasonThreshold;
        if (stage < ReadApiRules.Stage.NoDerived && tally is { } t)
        {
            var special = DiversityReached(t, signedIn) ? ReasonDiversity
                : bot && BotDiversityReached(t, signedIn) ? ReasonBotDiversity
                : PaceReached(t, signedIn) ? ReasonPace
                : null;
            if (special is not null)
            {
                stage = ReadApiRules.Stage.NoDerived;
                reason = special;
            }
        }
        if (forced >= stage && forced > ReadApiRules.Stage.Normal)
        {
            stage = forced;
            reason = forcedReason!;
        }
        else if (stage > ReadApiRules.Stage.Normal)
        {
            // Порог — у проверенного робота его нет. Ручной список робота не спасает: его ставил человек.
            // DNS дёргаем только здесь: клиент назвался роботом И дошёл до ступени ≥ 1.
            var verified = _bots.Check(ip, http.Request.Headers.UserAgent.ToString());
            if (verified is SearchBotStatus.Verified or SearchBotStatus.Pending)
                stage = forced; // forced здесь Normal или ниже порога; ниже порога — ручная ступень остаётся
            if (stage == ReadApiRules.Stage.Normal) return ValueTask.FromResult(true);
            if (stage == forced) reason = forcedReason!;
        }
        if (stage == ReadApiRules.Stage.Normal) return ValueTask.FromResult(true);

        http.Items[StageItem] = stage;
        if (stage == ReadApiRules.Stage.NoDerived && _options.StripDerived) http.Items[StripItem] = true;
        if (_watch.TryRaiseStage(key, (int)stage))
            WriteRecord(key, stage, reason, requests, tally, ip);

        if (stage == ReadApiRules.Stage.Blocked) return RejectAsync(http, key);
        return SleepAsync(http, key);
    }

    /// <summary>
    /// Ступень 2 по разнообразию (З3в): параметры /Admin/Settings на этот запрос. Значение ≤ 0 — умолчание кода.
    /// </summary>
    private bool DiversityReached(ReadApiTally t, bool signedIn)
    {
        if (t.HourSwimmers == 0 && t.HourCompetitions == 0) return false; // нечего сравнивать — настройки не трогаем
        if (!(_settings?.GetValue(ReadApiRules.DiversityStage2Key, true) ?? true)) return false;
        var swimmers = Positive(_settings?.GetValue(ReadApiRules.DiversitySwimmersKey, 0) ?? 0, ReadApiRules.SuspectSwimmersPerHour);
        var competitions = Positive(_settings?.GetValue(ReadApiRules.DiversityCompetitionsKey, 0) ?? 0, ReadApiRules.SuspectCompetitionsPerHour);
        return ReadApiRules.DiversityStage2(t.HourSwimmers, t.HourCompetitions, signedIn, swimmers, competitions, _options.SignedInMultiplier);
    }

    private static int Positive(int value, int fallback) => value > 0 ? value : fallback;

    /// <summary>Выключатель /Admin/Settings; без службы настроек (тесты) — включено.</summary>
    private bool Flag(string key) => _settings?.GetValue(key, true) ?? true;

    /// <summary>Число /Admin/Settings; ≤ 0 или без службы настроек — умолчание кода.</summary>
    private int Number(string key, int fallback) => Positive(_settings?.GetValue(key, 0) ?? 0, fallback);

    /// <summary>Ступень 2 бота по разнообразию (З3д): один порог на пловцов и соревнования.</summary>
    private bool BotDiversityReached(ReadApiTally t, bool signedIn) =>
        (t.HourSwimmers > 0 || t.HourCompetitions > 0)
        && ReadApiRules.BotDiversityStage2(t.HourSwimmers, t.HourCompetitions, signedIn,
            Number(ReadApiRules.BotDiversityKey, ReadApiRules.BotDiversityPerHour), _options.SignedInMultiplier);

    /// <summary>Ступень 2 по темпу страниц (З3д): пик страниц за минуту в этом часу — для любого клиента.</summary>
    private bool PaceReached(ReadApiTally t, bool signedIn) =>
        t.PeakMinutePages > 0 && Flag(ReadApiRules.PagePaceStage2Key)
        && ReadApiRules.PagePaceReached(t.PeakMinutePages, signedIn,
            Number(ReadApiRules.PagePacePerMinuteKey, ReadApiRules.PagePacePerMinute), _options.SignedInMultiplier);

    /// <summary>
    /// Ручные списки. Запись о пользователе точнее записи об адресе, поэтому проверяется первой: вошедший
    /// из <c>AlwaysAllow</c> проходит и из заблокированной подсети, а вошедший из <c>ForceStage3</c> не спасётся
    /// общим Wi-Fi из <c>AlwaysAllow</c>. Внутри одного вида <c>AlwaysAllow</c> сильнее.
    /// </summary>
    private (bool Allowed, ReadApiRules.Stage Forced, string? Reason) Manual(string key, IPAddress? ip)
    {
        var o = _options;
        if (o.AlwaysAllow.HasUser(key)) return (true, default, null);
        if (o.ForceStage3.HasUser(key)) return (false, ReadApiRules.Stage.Blocked, ReasonForceStage3);
        if (o.ForceStage2.HasUser(key)) return (false, ReadApiRules.Stage.NoDerived, ReasonForceStage2);
        if (o.AlwaysAllow.HasAddress(ip)) return (true, default, null);
        if (o.ForceStage3.HasAddress(ip)) return (false, ReadApiRules.Stage.Blocked, ReasonForceStage3);
        if (o.ForceStage2.HasAddress(ip)) return (false, ReadApiRules.Stage.NoDerived, ReasonForceStage2);
        return (false, ReadApiRules.Stage.Normal, null);
    }

    private void WriteRecord(string key, ReadApiRules.Stage stage, string reason, int requests, ReadApiTally? tally, IPAddress? ip)
    {
        var signedIn = key.StartsWith("u:", StringComparison.Ordinal);
        // Как в scrape-suspect (решение Влада 07.12.2026): у деградированного адрес и id вошедшего — как есть.
        _log.LogWarning(DegradeEvent, DegradeTemplate,
            tally?.Hash ?? "", (int)stage, reason, requests, tally?.UserAgentClass ?? "", signedIn,
            signedIn ? key[2..] : "", ip?.ToString() ?? "unknown");
    }

    private async ValueTask<bool> RejectAsync(HttpContext http, string key)
    {
        _watch.CountRejected(key);
        // Retry-After — до конца часа: окно ступени — час, как у фиксированного окна лимитера.
        var now = _time.GetUtcNow();
        var nextHour = new DateTimeOffset(now.UtcTicks - now.UtcTicks % TimeSpan.TicksPerHour, TimeSpan.Zero).AddHours(1);
        await ReadApiRateLimiter.WriteRejectionAsync(http, nextHour - now, http.RequestAborted);
        return false;
    }

    private async ValueTask<bool> SleepAsync(HttpContext http, string key)
    {
        if (!TryEnterSleep(key)) return await RejectAsync(http, key);
        try
        {
            var ms = Random.Shared.Next(_options.DelayMinMs, _options.DelayMaxMs + 1);
            await _delay(TimeSpan.FromMilliseconds(ms), http.RequestAborted);
            return true;
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return false; // клиент ушёл — отвечать некому
        }
        finally
        {
            LeaveSleep(key);
        }
    }

    private bool TryEnterSleep(string key)
    {
        lock (_sleepGate)
        {
            if (_sleepingTotal >= _options.MaxSleepingTotal) return false;
            _sleeping.TryGetValue(key, out var n);
            if (n >= _options.MaxSleepingPerKey) return false;
            _sleeping[key] = n + 1;
            _sleepingTotal++;
            return true;
        }
    }

    private void LeaveSleep(string key)
    {
        lock (_sleepGate)
        {
            _sleepingTotal--;
            if (_sleeping.TryGetValue(key, out var n) && n > 1) _sleeping[key] = n - 1;
            else _sleeping.Remove(key);
        }
    }
}
