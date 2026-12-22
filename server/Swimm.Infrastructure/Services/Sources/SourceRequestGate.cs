namespace Swimm.Infrastructure.Services.Sources;

/// <summary>
/// Очередь запросов процесса к внешнему источнику (swim4you и его хранилище) — ОДНА на задачи
/// <c>source-calendar</c> и <c>source-docs</c> (решение Влада 22.12.2026). Синглтон: запросы идут строго по
/// одному, следующий — не раньше чем через свою паузу после КОНЦА предыдущего, чей бы он ни был.
/// Память процесса: рестарт её сбрасывает. Обе задачи идут в одном процессе (<c>HostingMode.SourceDocsScheduleEnabled</c>).
/// </summary>
public sealed class SourceRequestGate(TimeProvider time)
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>Конец последнего запроса, монотонные часы; null — запросов ещё не было.</summary>
    private long? _lastFinished;

    /// <summary>Дождаться очереди и паузы <paramref name="gap"/>, выполнить запрос. Неудачный запрос паузу тоже держит.</summary>
    public async Task<T> RunAsync<T>(TimeSpan gap, Func<Task<T>> request, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            if (_lastFinished is { } last && gap - time.GetElapsedTime(last) is var wait && wait > TimeSpan.Zero)
                await Task.Delay(wait, time, ct);
            try
            {
                return await request();
            }
            finally
            {
                _lastFinished = time.GetTimestamp();
            }
        }
        finally
        {
            _turn.Release();
        }
    }
}
