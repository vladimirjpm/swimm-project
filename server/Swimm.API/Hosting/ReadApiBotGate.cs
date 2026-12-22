using Swimm.API.Telemetry;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Hosting;

/// <summary>
/// Лимит ОДНОВРЕМЕННЫХ запросов ботов (решение Влада 22.12.2026, <c>docs/plans/api-scrape-protection-plan.md</c>).
/// Остальные ступени считают запросы за минуту и за час, поэтому залп за секунду проходил целиком и занимал
/// подключения к базе (22.12.2026: 20 обзоров клубов за полминуты — база отказывала новым подключениям).
/// <para>Назвавшийся роботом (по User-Agent САМОГО запроса: человек за тем же адресом под лимит не попадает)
/// держит не больше <see cref="ReadApiRules.BotConcurrentPerClient"/> запросов, все боты вместе — не больше
/// <see cref="ReadApiRules.BotConcurrentTotal"/>. Лишние ждут своей очереди: бот открывает страницу как браузер, и
/// мгновенный отказ оставил бы её без части данных. Не дождались — тот же 429, что у лимитера.</para>
/// <para>Мимо: не чтения и прогрев, проверенные Googlebot/Bingbot (и пока DNS проверяется — как у ступеней),
/// <c>ReadApi:Degrade:AlwaysAllow</c>, выключатель <see cref="ReadApiRules.BotLimitsKey"/> и
/// <c>ReadApi:Degrade:Enabled</c>.</para>
/// Состояние — в памяти процесса (один экземпляр сайта).
/// </summary>
public sealed class ReadApiBotGate(
    ReadApiDegradeOptions options, ReadApiWatch watch, SearchBotVerifier bots, TimeProvider time, ISettingsService? settings)
{
    private sealed record Waiter(string Key, TaskCompletionSource Granted);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, int> _active = new(StringComparer.Ordinal);
    private readonly LinkedList<Waiter> _queue = new();
    private int _activeTotal;

    /// <summary>Занято мест и ждут в очереди (для тестов).</summary>
    internal (int Active, int Waiting) Snapshot { get { lock (_gate) return (_activeTotal, _queue.Count); } }

    /// <summary>Выполняет <paramref name="next"/>, держа место бота; место освобождается и при исключении.</summary>
    public async Task InvokeAsync(HttpContext http, Func<Task> next)
    {
        if (LimitedKey(http) is not { } key)
        {
            await next();
            return;
        }

        var wait = TimeSpan.FromSeconds(Number(ReadApiRules.BotConcurrentWaitKey, ReadApiRules.BotConcurrentWaitSeconds));
        bool entered;
        try
        {
            entered = await EnterAsync(key, wait, http.RequestAborted);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return; // клиент ушёл — отвечать некому
        }
        if (!entered)
        {
            watch.CountRejected(key);
            await ReadApiRateLimiter.WriteRejectionAsync(http, wait, http.RequestAborted);
            return;
        }

        try
        {
            await next();
        }
        finally
        {
            Release(key);
        }
    }

    /// <summary>Ключ клиента, если запрос под лимитом; иначе <c>null</c>.</summary>
    private string? LimitedKey(HttpContext http)
    {
        if (!options.Enabled) return null;
        var ua = http.Request.Headers.UserAgent.ToString();
        if (RequestSource.Classify(ua, false, null) != RequestSource.Bot) return null;
        if (ReadApiRateLimiter.PartitionKey(http) is not { } key) return null;
        if (!(settings?.GetValue(ReadApiRules.BotLimitsKey, true) ?? true)) return null;

        var ip = http.Connection.RemoteIpAddress;
        if (ip is { IsIPv4MappedToIPv6: true }) ip = ip.MapToIPv4();
        if (options.AlwaysAllow.HasUser(key) || options.AlwaysAllow.HasAddress(ip)) return null;
        return bots.Check(ip, ua) is SearchBotStatus.Verified or SearchBotStatus.Pending ? null : key;
    }

    private int Number(string key, int fallback) => settings?.GetValue(key, 0) is > 0 and var v ? v : fallback;

    private (int PerClient, int Total) Limits() => (
        Number(ReadApiRules.BotConcurrentPerClientKey, ReadApiRules.BotConcurrentPerClient),
        Number(ReadApiRules.BotConcurrentTotalKey, ReadApiRules.BotConcurrentTotal));

    private async Task<bool> EnterAsync(string key, TimeSpan wait, CancellationToken ct)
    {
        var limits = Limits();
        LinkedListNode<Waiter> node;
        lock (_gate)
        {
            if (TryTake(key, limits)) return true;
            // Ждущий держит соединение: очередь ограничена, сверх — сразу отказ (как «спящие» у ступеней).
            if (_queue.Count >= ReadApiRules.BotMaxWaitingTotal
                || _queue.Count(w => w.Key == key) >= ReadApiRules.BotMaxWaitingPerClient) return false;
            node = _queue.AddLast(new Waiter(key, new(TaskCreationOptions.RunContinuationsAsynchronously)));
        }

        try
        {
            await node.Value.Granted.Task.WaitAsync(wait, time, ct);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            lock (_gate)
            {
                if (node.List is not null)
                {
                    _queue.Remove(node);
                    if (ex is TimeoutException) return false;
                    throw;
                }
            }
            // Место выдали в тот же миг: таймаут — пользуемся им, клиент ушёл — возвращаем.
            if (ex is TimeoutException) return true;
            Release(key);
            throw;
        }
    }

    /// <summary>Занимает место, если оно есть. Вызывать под <see cref="_gate"/>.</summary>
    private bool TryTake(string key, (int PerClient, int Total) limits)
    {
        _active.TryGetValue(key, out var n);
        if (_activeTotal >= limits.Total || n >= limits.PerClient) return false;
        _active[key] = n + 1;
        _activeTotal++;
        return true;
    }

    private void Release(string key)
    {
        var limits = Limits();
        lock (_gate)
        {
            _activeTotal--;
            if (_active.TryGetValue(key, out var n) && n > 1) _active[key] = n - 1;
            else _active.Remove(key);

            // Очередь — по порядку прихода; чей клиент сам упёрся в свой лимит, того пропускаем, других не держит.
            for (var node = _queue.First; node is not null && _activeTotal < limits.Total;)
            {
                var following = node.Next;
                if (TryTake(node.Value.Key, limits))
                {
                    _queue.Remove(node);
                    node.Value.Granted.SetResult();
                }
                node = following;
            }
        }
    }
}
