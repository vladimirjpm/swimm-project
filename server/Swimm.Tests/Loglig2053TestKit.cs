using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.LogligBudget;
using Swimm.Infrastructure.Services.OutboundPace;

namespace Swimm.Tests;

/// <summary>
/// Сборка потолка :2053 для тестов: часы, настройки в памяти, фейковые хранилища счётчика и «закрыто до», обработчик
/// очереди с фейковой сетью. На настоящий loglig никто не ходит.
/// </summary>
internal sealed class Loglig2053TestKit
{
    public KitClock Clock { get; }
    public AdminSettingsService Settings { get; } = new(new MemoryCache(Options.Create(new MemoryCacheOptions())));
    public FakeCountStore Counts { get; } = new();
    public FakeBlockStore Blocks { get; } = new();
    public Loglig2053CountWriter Writer { get; }
    public Loglig2053DayBudget Budget { get; }
    public OutboundPaceGate Gate { get; }
    public Loglig2053BlockKeeper Keeper { get; }
    public KitNetwork Network { get; } = new();
    public HttpClient Client { get; }

    public Loglig2053TestKit(DateTimeOffset? now = null, string process = Loglig2053Process.Prod,
        bool runsPulls = false, ILoglig2053Reserve? reserve = null)
    {
        Clock = new KitClock(now ?? new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero));
        var proc = new Loglig2053Process(process, runsPulls);
        Writer = new Loglig2053CountWriter(Counts, NullLogger<Loglig2053CountWriter>.Instance, Clock);
        Budget = new Loglig2053DayBudget(Settings, reserve ?? new FixedReserve(0), Counts, Writer, proc,
            NullLogger<Loglig2053DayBudget>.Instance, Clock);
        Gate = new OutboundPaceGate(Clock.Now, Clock.Delay);
        Keeper = new Loglig2053BlockKeeper(Gate, Blocks, proc, NullLogger<Loglig2053BlockKeeper>.Instance, Clock);
        Settings.Update(OutboundPaceRules.GapKey, "0");
        var handler = new OutboundPaceHandler(Gate, Settings, NullLogger<OutboundPaceHandler>.Instance, Budget, Keeper)
        {
            InnerHandler = Network,
        };
        Client = new HttpClient(handler);
    }

    /// <summary>Сбросить отметки писателя в фейковое хранилище и вернуть всё записанное.</summary>
    public async Task<IReadOnlyList<Loglig2053CountDelta>> FlushAsync()
    {
        await Writer.FlushAsync(CancellationToken.None);
        return Counts.Added;
    }
}

/// <summary>Часы теста: <see cref="TimeProvider"/> для потолка и функции для очереди; ожидание двигает время.</summary>
internal sealed class KitClock(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;
    public override DateTimeOffset GetUtcNow() => _now;
    public DateTime Now() => _now.UtcDateTime;
    public void Advance(TimeSpan by) => _now += by;
    public Task Delay(TimeSpan wait, CancellationToken ct)
    {
        _now += wait;
        return Task.CompletedTask;
    }
}

internal sealed class FakeCountStore : ILoglig2053CountStore
{
    public List<Loglig2053CountDelta> Added { get; } = [];
    public int StoredSum { get; set; }
    /// <summary>Сумма дня по видам из «базы»; null — один вид «stored» со <see cref="StoredSum"/>.</summary>
    public Dictionary<string, int>? ByKind { get; set; }
    public int SumReads { get; private set; }
    public bool Fail { get; set; }
    public List<DateOnly> PrunedBefore { get; } = [];

    public Task AddAsync(IReadOnlyCollection<Loglig2053CountDelta> deltas, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("база лежит");
        Added.AddRange(deltas);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyDictionary<string, int>> SumByKindAsync(DateOnly day, string process, CancellationToken ct = default)
    {
        SumReads++;
        if (Fail) throw new InvalidOperationException("база недоступна");
        // Вид, которого нет в таблице: на счёт видов не влияет, в общий счёт дня входит.
        IReadOnlyDictionary<string, int> sums = ByKind ?? new Dictionary<string, int> { ["stored"] = StoredSum };
        return Task.FromResult(sums);
    }

    public Task<int> SumRequestsAsync(DateOnly day, string process, CancellationToken ct = default)
    {
        SumReads++;
        if (Fail) throw new InvalidOperationException("база лежит");
        return Task.FromResult(StoredSum);
    }

    public Task PruneAsync(DateOnly before, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("база лежит");
        PrunedBefore.Add(before);
        return Task.CompletedTask;
    }
}

internal sealed class FakeBlockStore : ILoglig2053BlockStore
{
    public Loglig2053Block? Row { get; set; }
    public int Loads { get; private set; }
    public bool Fail { get; set; }

    public Task<Loglig2053Block?> LoadAsync(string process, CancellationToken ct = default)
    {
        Loads++;
        if (Fail) throw new InvalidOperationException("база лежит");
        return Task.FromResult(Row is { } r && r.Process == process ? r : null);
    }

    public Task SaveAsync(Loglig2053Block block, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("база лежит");
        Row = block;
        return Task.CompletedTask;
    }
}

/// <summary>Фейковая сеть: считает запросы, отвечает заданным кодом и (если задан) Retry-After.</summary>
internal sealed class KitNetwork : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    /// <summary>Заголовок User-Agent каждого запроса (null — заголовка не было), в порядке прихода.</summary>
    public List<string?> UserAgents { get; } = [];
    public int Calls => Requests.Count;
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    /// <summary>Коды ответов по порядку (серия); пусто — <see cref="Status"/>.</summary>
    public Queue<HttpStatusCode> Script { get; } = new();
    public TimeSpan? RetryAfter { get; set; }
    public DateTimeOffset? RetryAfterDate { get; set; }

    /// <summary>Заголовки ответа сверх Retry-After (cf-ray, cf-mitigated, server…).</summary>
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Тело ответа (страница отказа); null — пусто.</summary>
    public string? Body { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add(request.RequestUri!);
        UserAgents.Add(request.Headers.TryGetValues("User-Agent", out var ua) ? string.Join(" ", ua) : null);
        var response = new HttpResponseMessage(Script.Count > 0 ? Script.Dequeue() : Status);
        if (RetryAfter is { } d)
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(d);
        else if (RetryAfterDate is { } at)
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(at);
        foreach (var (name, value) in Headers)
            response.Headers.TryAddWithoutValidation(name, value);
        if (Body is not null)
            response.Content = new StringContent(Body, System.Text.Encoding.UTF8, "text/html");
        return Task.FromResult(response);
    }
}

/// <summary>Резерв заборам с заданным числом или сбоем.</summary>
internal sealed class FixedReserve(int value, bool fail = false) : ILoglig2053Reserve
{
    public Task<int> TodayAsync(CancellationToken ct) =>
        fail ? Task.FromException<int>(new InvalidOperationException("прогноз упал")) : Task.FromResult(value);
}
