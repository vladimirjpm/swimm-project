using System.Net;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Hosting;

/// <summary>
/// Свой суточный лимит на адрес (З3г, <see cref="ReadApiIpQuotaRules"/>): список «адрес = лимит» из /Admin/Settings,
/// счёт за израильские сутки. Решение — по памяти процесса (запрос в базу не ходит); в базу счёт уходит пачкой
/// раз в <see cref="ReadApiIpQuotaRules.FlushInterval"/> (<see cref="ReadApiIpQuotaFlusher"/>), а при старте
/// подтягивается оттуда — поэтому выкат лимит не обнуляет. Потерять можно только последние секунды перед падением.
/// <para>Считаются те же запросы, что у лимитера З1 (<see cref="ReadApiRateLimiter.PartitionKey"/> не <c>null</c>):
/// чтение API и страниц, без прогрева. Ни роботов, ни <c>AlwaysAllow</c> правило не пропускает — его ставил человек
/// про этот адрес. Отказ — тот же 429, что у лимитера, <c>Retry-After</c> — до израильской полуночи.</para>
/// </summary>
public sealed class ReadApiIpQuota
{
    private static readonly EventId LimitEvent = new(4104, "read-api-ip-limit");

    private readonly ISettingsService _settings;
    private readonly ReadApiWatch _watch;
    private readonly TimeProvider _time;
    private readonly ILogger _log;

    private readonly Lock _gate = new();
    private DateOnly _day;
    /// <summary>Счёт правил за <see cref="_day"/>: база при загрузке + всё, что прошло через процесс.</summary>
    private readonly Dictionary<string, int> _used = new(StringComparer.Ordinal);
    /// <summary>Ещё не записанный прирост — ключ с сутками: полночь не теряет хвост прошлых суток.</summary>
    private readonly Dictionary<(DateOnly Day, string Rule), (int Used, int Rejected)> _pending = [];
    /// <summary>Правила, о чьём исчерпании за <see cref="_day"/> уже написали в лог.</summary>
    private readonly HashSet<string> _logged = new(StringComparer.Ordinal);
    private bool _loaded;

    private volatile ParsedRules _parsed = new("", ReadApiIpQuotaRules.RuleSet.Empty);

    public ReadApiIpQuota(ISettingsService settings, ReadApiWatch watch, TimeProvider time, ILoggerFactory loggers)
    {
        _settings = settings;
        _watch = watch;
        _time = time;
        _log = loggers.CreateLogger(ReadApiWatch.LoggerCategory);
        _day = ReadApiIpQuotaRules.Day(time.GetUtcNow());
    }

    /// <summary>Подтянут ли счёт из базы (до этого записи в базу не идут — иначе загрузка посчитала бы их дважды).</summary>
    public bool Loaded { get { lock (_gate) return _loaded; } }

    /// <summary>Сутки, за которые сейчас идёт счёт (для загрузки).</summary>
    public DateOnly CurrentDay => ReadApiIpQuotaRules.Day(_time.GetUtcNow());

    /// <summary>
    /// Применяет лимит. <c>true</c> — пропускать дальше; <c>false</c> — 429 уже написан.
    /// </summary>
    public ValueTask<bool> ApplyAsync(HttpContext http, string? key)
    {
        if (key is null) return ValueTask.FromResult(true); // не чтение или прогрев — мимо, как у лимитера
        var rules = Rules();
        if (rules.Rules.Count == 0) return ValueTask.FromResult(true);

        var ip = http.Connection.RemoteIpAddress;
        var rule = rules.Match(ip);
        if (rule is null) return ValueTask.FromResult(true);

        var now = _time.GetUtcNow();
        if (Count(rule, ReadApiIpQuotaRules.Day(now), out var firstRejection, out var used))
            return ValueTask.FromResult(true);

        if (firstRejection)
            _log.LogWarning(LimitEvent, "read-api-ip-limit rule={Rule} limit={Limit} used={Used} ip={Ip}",
                rule.Key, rule.Limit, used, ip is { IsIPv4MappedToIPv6: true } ? ip.MapToIPv4() : ip);
        _watch.CountRejected(key);
        return Reject(http, now);
    }

    private static async ValueTask<bool> Reject(HttpContext http, DateTimeOffset now)
    {
        await ReadApiRateLimiter.WriteRejectionAsync(http, ReadApiIpQuotaRules.UntilNextDay(now), http.RequestAborted);
        return false;
    }

    /// <summary>Считает запрос; <c>true</c> — в пределах лимита.</summary>
    internal bool Count(ReadApiIpQuotaRules.Rule rule, DateOnly day, out bool firstRejection, out int used)
    {
        lock (_gate)
        {
            if (day != _day)
            {
                // Новые сутки: счёт с нуля. Хвост прошлых в _pending остаётся и уйдёт в базу своими сутками.
                _day = day;
                _used.Clear();
                _logged.Clear();
            }
            _used.TryGetValue(rule.Key, out used);
            _pending.TryGetValue((day, rule.Key), out var p);
            if (ReadApiIpQuotaRules.Allows(used, rule.Limit))
            {
                _used[rule.Key] = used + 1;
                _pending[(day, rule.Key)] = (p.Used + 1, p.Rejected);
                firstRejection = false;
                return true;
            }
            _pending[(day, rule.Key)] = (p.Used, p.Rejected + 1);
            firstRejection = _logged.Add(rule.Key);
            return false;
        }
    }

    /// <summary>Разобранный список; разбор — только когда текст параметра поменялся.</summary>
    private ReadApiIpQuotaRules.RuleSet Rules()
    {
        var text = _settings.GetValue(ReadApiIpQuotaRules.SettingKey, "") ?? "";
        var parsed = _parsed; // текст и разбор — одна ссылка: соседний поток не подсунет разбор чужого текста
        if (parsed.Text == text) return parsed.Rules;
        var rules = ReadApiIpQuotaRules.Parse(text);
        if (rules.Invalid.Count > 0)
            _log.LogWarning("{Key}: не разобраны элементы ({Count}): {Items}",
                ReadApiIpQuotaRules.SettingKey, rules.Invalid.Count, string.Join(", ", rules.Invalid));
        _parsed = new ParsedRules(text, rules);
        return rules;
    }

    private sealed record ParsedRules(string Text, ReadApiIpQuotaRules.RuleSet Rules);

    /// <summary>
    /// Счёт из базы за <paramref name="day"/> — прибавляется к тому, что процесс насчитал до загрузки
    /// (до неё в базу ничего не писалось, поэтому двойного счёта нет).
    /// </summary>
    public void Load(DateOnly day, IEnumerable<ReadApiIpQuotaCount> counts)
    {
        lock (_gate)
        {
            if (day == _day)
                foreach (var c in counts)
                    _used[c.Rule] = _used.GetValueOrDefault(c.Rule) + c.Used;
            _loaded = true;
        }
    }

    /// <summary>Забирает накопленный прирост для записи. Не записалось — вернуть <see cref="Restore"/>.</summary>
    public IReadOnlyList<ReadApiIpQuotaDelta> TakePending()
    {
        lock (_gate)
        {
            if (!_loaded || _pending.Count == 0) return [];
            var list = _pending.Select(kv => new ReadApiIpQuotaDelta(kv.Key.Day, kv.Key.Rule, kv.Value.Used, kv.Value.Rejected)).ToList();
            _pending.Clear();
            return list;
        }
    }

    /// <summary>Возвращает прирост, который не удалось записать: уйдёт следующей пачкой.</summary>
    public void Restore(IEnumerable<ReadApiIpQuotaDelta> deltas)
    {
        lock (_gate)
            foreach (var d in deltas)
            {
                _pending.TryGetValue((d.Day, d.Rule), out var p);
                _pending[(d.Day, d.Rule)] = (p.Used + d.Used, p.Rejected + d.Rejected);
            }
    }
}
