using System.Collections.Concurrent;
using System.Net;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Hosting;

/// <summary>Итог проверки поискового робота.</summary>
public enum SearchBotStatus
{
    /// <summary>User-Agent не поисковика — проверять нечего.</summary>
    NotClaimed,
    /// <summary>Проверка идёт (ждём DNS, не дольше <see cref="ReadApiRules.SearchBotDnsTimeout"/>).</summary>
    Pending,
    /// <summary>Обратный DNS — имя поисковика, прямой DNS этого имени вернул тот же адрес.</summary>
    Verified,
    /// <summary>Назвался роботом, но DNS этого не подтвердил (или сбой, таймаут, переполненный кэш).</summary>
    Rejected,
}

/// <summary>
/// Проверка «это правда Googlebot / Bingbot» для ступеней З3а. По User-Agent доверять нельзя, поэтому — как
/// велят Google и Bing: обратный DNS адреса → имя в их домене (<see cref="ReadApiRules.IsSearchEngineHost"/>) →
/// прямой DNS имени → среди адресов тот же. Итог кэшируется в памяти: положительный на сутки, отрицательный на
/// час, не больше <see cref="ReadApiRules.MaxSearchBotEntries"/> записей.
/// <para><b>Не тормозит запрос.</b> Проверка запускается только у клиента, который назвался роботом И уже дошёл
/// до ступени ≥ 1 (это решает <see cref="ReadApiDegrade"/>), и идёт в фоне: <see cref="Check"/> не ждёт DNS,
/// а отвечает <see cref="SearchBotStatus.Pending"/>. Пока ответа нет, робота НЕ деградируем — настоящий
/// Googlebot не должен получить задержку из-за медленного DNS (замедление по сайту бьёт по позициям в поиске).
/// Поддельный «робот» выигрывает на этом не больше <see cref="ReadApiRules.SearchBotDnsTimeout"/> (2 с) на
/// адрес в час: дальше в кэше лежит «нет».</para>
/// </summary>
public sealed class SearchBotVerifier
{
    private readonly ISearchBotDns _dns;
    private readonly TimeProvider _time;
    private readonly int _maxEntries;
    private readonly TimeSpan _timeout;

    private sealed record Entry(SearchBotStatus Status, DateTimeOffset ExpiresAt);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public SearchBotVerifier(ISearchBotDns dns, TimeProvider time)
        : this(dns, time, ReadApiRules.MaxSearchBotEntries, ReadApiRules.SearchBotDnsTimeout) { }

    /// <summary>Потолок и таймаут параметрами — для тестов.</summary>
    internal SearchBotVerifier(ISearchBotDns dns, TimeProvider time, int maxEntries, TimeSpan timeout)
    {
        _dns = dns;
        _time = time;
        _maxEntries = maxEntries;
        _timeout = timeout;
    }

    /// <summary>Сколько записей в кэше (для тестов).</summary>
    internal int Count => _entries.Count;

    /// <summary>Статус адреса для заявленного User-Agent; при необходимости запускает проверку в фоне.</summary>
    public SearchBotStatus Check(IPAddress? ip, string? userAgent)
    {
        var engine = ReadApiRules.ClaimedSearchEngine(userAgent);
        if (engine == ReadApiRules.SearchEngine.None) return SearchBotStatus.NotClaimed;
        if (ip is null) return SearchBotStatus.Rejected;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        var key = engine + "|" + ip;
        var now = _time.GetUtcNow();
        if (_entries.TryGetValue(key, out var hit) && hit.ExpiresAt > now) return hit.Status;

        if (_entries.Count >= _maxEntries)
        {
            Sweep(now);
            // Кэш забит (наплыв «роботов» с разных адресов) — DNS не дёргаем, считаем непроверенным.
            if (_entries.Count >= _maxEntries) return SearchBotStatus.Rejected;
        }

        // Pending живёт чуть дольше таймаута: если продолжение потеряется, запись сама истечёт.
        var pending = new Entry(SearchBotStatus.Pending, now + _timeout + _timeout);
        if (hit is null ? !_entries.TryAdd(key, pending) : !_entries.TryUpdate(key, pending, hit))
            return _entries.TryGetValue(key, out var other) ? other.Status : SearchBotStatus.Pending; // проверку запустил соседний запрос

        var task = VerifyAsync(ip, engine);
        if (task.IsCompleted) return Store(key, task.Result);
        _ = task.ContinueWith(t => Store(key, t.Result), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return SearchBotStatus.Pending;
    }

    private SearchBotStatus Store(string key, bool verified)
    {
        var status = verified ? SearchBotStatus.Verified : SearchBotStatus.Rejected;
        var ttl = verified ? ReadApiRules.SearchBotVerifiedTtl : ReadApiRules.SearchBotRejectedTtl;
        _entries[key] = new Entry(status, _time.GetUtcNow() + ttl);
        return status;
    }

    /// <summary>Обратный DNS → имя поисковика → прямой DNS → тот же адрес. Никогда не бросает.</summary>
    private async Task<bool> VerifyAsync(IPAddress ip, ReadApiRules.SearchEngine engine)
    {
        try
        {
            using var cts = new CancellationTokenSource(_timeout, _time);
            var host = await _dns.ReverseAsync(ip, cts.Token).ConfigureAwait(false);
            if (!ReadApiRules.IsSearchEngineHost(engine, host)) return false;
            var addresses = await _dns.ForwardAsync(host!.Trim().TrimEnd('.'), cts.Token).ConfigureAwait(false);
            foreach (var a in addresses)
                if ((a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).Equals(ip)) return true;
            return false;
        }
        catch (Exception)
        {
            // Таймаут, NXDOMAIN, сбой резолвера — «не подтверждён»: через час проверим снова.
            return false;
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var pair in _entries)
            if (pair.Value.ExpiresAt <= now) _entries.TryRemove(pair);
    }
}
