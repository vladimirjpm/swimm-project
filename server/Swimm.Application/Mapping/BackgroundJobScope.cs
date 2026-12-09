namespace Swimm.Application.Mapping;

/// <summary>
/// «Код сейчас работает внутри фоновой задачи расписания» — имя задачи в <see cref="AsyncLocal{T}"/>
/// на время прогона (<c>ScheduledJob</c> открывает скоуп). Читают двое:
/// <list type="bullet">
/// <item>телеметрия (<c>JobTelemetry</c>) — метит исходящие спаны <c>swimm.job</c>;</item>
/// <item><c>OutboundPaceHandler</c> — решает, какой выключатель loglig.com:2053 смотреть: фоновых
/// задач или ручной работы в админке (09.12.2026, <see cref="OutboundPaceRules.Loglig2053JobsKey"/>).</item>
/// </list>
/// Живёт в Application, потому что нужен и API (расписание), и Infrastructure (HTTP-обработчик).
/// Без ввода-вывода: только значение асинхронного потока.
/// </summary>
public static class BackgroundJobScope
{
    private static readonly AsyncLocal<string?> CurrentJob = new();

    /// <summary>Имя задачи, внутри прогона которой идёт код; null — не в фоне (админка, CLI).</summary>
    public static string? Current => CurrentJob.Value;

    /// <summary>Пометить всё, что сделает этот асинхронный поток до Dispose, как работу задачи.</summary>
    public static IDisposable Begin(string jobName)
    {
        var previous = CurrentJob.Value;
        CurrentJob.Value = jobName;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => CurrentJob.Value = previous;
    }
}
