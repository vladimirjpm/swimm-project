namespace Swimm.Infrastructure.Services.OutboundPace;

/// <summary>
/// Очередь запросов процесса к loglig / isr.org.il (правила — <c>OutboundPaceRules</c>).
/// Синглтон: один на все HttpClient'ы, иначе параллельные службы снова считали бы каждая себя.
///
/// Два состояния: «когда ушёл последний запрос» (пауза между запросами) и «молчим до»
/// (после 429). Оба живут в памяти процесса: рестарт их сбрасывает, это приемлемо — первый же
/// 429 поставит молчание заново.
/// </summary>
public sealed class OutboundPaceGate : Swimm.Application.Abstractions.IOutboundPaceStatus
{
    private readonly SemaphoreSlim _turn = new(1, 1);
    private readonly Func<DateTime> _utcNow;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private DateTime _lastRequestUtc = DateTime.MinValue;
    private long _blockedUntilTicks;

    public OutboundPaceGate() : this(null, null) { }

    /// <param name="utcNow">Часы; null — системные (тесты подставляют свои).</param>
    /// <param name="delay">Чем ждать; null — <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    public OutboundPaceGate(Func<DateTime>? utcNow, Func<TimeSpan, CancellationToken, Task>? delay)
    {
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    /// <summary>До какого времени молчим после 429; null — не молчим.</summary>
    public DateTime? BlockedUntilUtc
    {
        get
        {
            var ticks = Interlocked.Read(ref _blockedUntilTicks);
            if (ticks == 0) return null;
            var until = new DateTime(ticks, DateTimeKind.Utc);
            return until > _utcNow() ? until : null;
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

    /// <summary>Пришёл 429 — замолчать. Уже идущее молчание не укорачиваем.</summary>
    public DateTime Block(TimeSpan pause)
    {
        var until = _utcNow() + pause;
        long current;
        do
        {
            current = Interlocked.Read(ref _blockedUntilTicks);
            if (current >= until.Ticks) return new DateTime(current, DateTimeKind.Utc);
        }
        while (Interlocked.CompareExchange(ref _blockedUntilTicks, until.Ticks, current) != current);
        return until;
    }
}
