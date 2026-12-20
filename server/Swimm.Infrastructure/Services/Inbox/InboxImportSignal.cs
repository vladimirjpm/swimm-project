using Swimm.Application.Abstractions;

namespace Swimm.Infrastructure.Services.Inbox;

/// <summary>
/// «В папке появился стартовый лист» (И2): будит фоновое занесение. Синглтон; семафор с потолком 1 —
/// пачка сигналов подряд сливается в один.
/// </summary>
public sealed class InboxImportSignal : IInboxImportSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Notify()
    {
        try { _signal.Release(); }
        catch (SemaphoreFullException) { /* сигнал уже ждёт — достаточно одного */ }
    }

    public Task WaitAsync(CancellationToken ct) => _signal.WaitAsync(ct);
}
