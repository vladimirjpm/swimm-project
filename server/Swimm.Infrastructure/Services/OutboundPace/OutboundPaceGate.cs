using System.Collections.Concurrent;

namespace Swimm.Infrastructure.Services.OutboundPace;

/// <summary>
/// Очередь запросов процесса к loglig / isr.org.il (правила — <c>OutboundPaceRules</c>).
/// Синглтон: один на все HttpClient'ы, иначе параллельные службы снова считали бы каждая себя.
///
/// Два состояния: «когда ушёл последний запрос» (пауза между запросами, общая на все адреса) и
/// «молчим до» — СВОЁ у каждого адреса (<c>OutboundPaceRules.BlockKey</c>, «loglig.com:2053»): 429 с
/// одного адреса не останавливает остальные. Оба живут в памяти процесса: рестарт их сбрасывает, это приемлемо — первый же
/// 429 поставит молчание заново. Исключение — <c>loglig.com:2053</c> (П1, 10.12.2026): его срок из <c>Retry-After</c>
/// лежит в базе, и после рестарта <c>Loglig2053BlockKeeper</c> возвращает его сюда (<see cref="Restore"/>).
/// </summary>
public sealed class OutboundPaceGate : Swimm.Application.Abstractions.IOutboundPaceStatus
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Func<DateTime> _utcNow;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private DateTime _lastRequestUtc = DateTime.MinValue;
    private readonly ConcurrentDictionary<string, DateTime> _blockedUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _retryAfter = new(StringComparer.OrdinalIgnoreCase);

    public OutboundPaceGate() : this(null, null) { }

    /// <param name="utcNow">Часы; null — системные (тесты подставляют свои).</param>
    /// <param name="delay">Чем ждать; null — <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    public OutboundPaceGate(Func<DateTime>? utcNow, Func<TimeSpan, CancellationToken, Task>? delay)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    /// <summary>До какого времени молчим на этот адрес после 429; null — не молчим.</summary>
    public DateTime? BlockedUntil(string host) =>
        _blockedUntil.TryGetValue(host, out var until) && until > _utcNow() ? until : null;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, DateTime> BlockedHosts
    {
        get
        {
            var now = _utcNow();
            return _blockedUntil.Where(kv => kv.Value > now)
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Дождаться своей очереди: не раньше чем через <paramref name="gap"/> после предыдущего
    /// запроса. Запросы идут строго по одному — отметка времени ставится под замком.
    /// </summary>
    public async Task WaitTurnAsync(TimeSpan gap, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            var wait = _lastRequestUtc + gap - _utcNow();
            if (gap > TimeSpan.Zero && wait > TimeSpan.Zero)
                await _delay(wait, ct);
            _lastRequestUtc = _utcNow();
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> LastRetryAfter =>
        _retryAfter.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>Запомнить <c>Retry-After</c> последнего 429 адреса (для /Admin/Jobs).</summary>
    public void NoteRetryAfter(string host, string retryAfter) => _retryAfter[host] = retryAfter;

    /// <summary>Адрес ответил 429 — замолчать на него. Уже идущее молчание не укорачиваем.</summary>
    public DateTime Block(string host, TimeSpan pause) => BlockUntil(host, _utcNow() + pause);

    /// <summary>
    /// Вернуть остановку, записанную в базе до рестарта (П1, <c>Loglig2053BlockKeeper</c>): срок — абсолютный, рядом —
    /// что прислал <c>Retry-After</c>. Идущее молчание не укорачиваем.
    /// </summary>
    public void Restore(string host, DateTime untilUtc, string retryAfter)
    {
        BlockUntil(host, untilUtc);
        _retryAfter.TryAdd(host, retryAfter);
    }

    /// <summary>Часы очереди (тестам — свои): ими же обработчик считает срок <c>Retry-After</c> датой.</summary>
    public DateTime UtcNow() => _utcNow();

    private DateTime BlockUntil(string host, DateTime until) =>
        _blockedUntil.AddOrUpdate(host, until, (_, current) => current >= until ? current : until);
}
