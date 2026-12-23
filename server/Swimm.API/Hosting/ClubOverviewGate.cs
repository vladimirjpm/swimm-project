using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Hosting;

/// <summary>
/// Сколько обзоров клубов (<c>/api/clubs/{id}/overview</c>) СЧИТАЕТСЯ одновременно на весь процесс. Обзор — десяток
/// запросов к базе, а подключений у базы ~35 на всех; лишние расчёты ждут очереди, подключения не держа.
/// Готовых ответов из кэша лимит не касается: под ним только сборка.
/// <para>Число — параметр /Admin/Settings <see cref="ReadApiRules.ClubOverviewConcurrentKey"/>, читается на каждый
/// расчёт: правка действует без перезапуска. Уменьшили — уже идущие расчёты доработают, новые ждут.</para>
/// Рядом — <see cref="ReadApiBotGate"/>: тот ограничивает ботов по всем чтениям, этот — один тяжёлый расчёт для всех.
/// Состояние — в памяти процесса (один экземпляр сайта).
/// </summary>
public sealed class ClubOverviewGate(ISettingsService? settings)
{
    private readonly Lock _gate = new();
    private readonly LinkedList<TaskCompletionSource> _queue = new();
    private int _active;

    /// <summary>Идёт расчётов и ждут в очереди (для тестов).</summary>
    internal (int Active, int Waiting) Snapshot { get { lock (_gate) return (_active, _queue.Count); } }

    private int Limit() =>
        settings?.GetValue(ReadApiRules.ClubOverviewConcurrentKey, 0) is > 0 and var v ? v : ReadApiRules.ClubOverviewConcurrent;

    /// <summary>
    /// Выполняет <paramref name="build"/>, держа место; оно освобождается и при исключении. Ушедший посетитель
    /// (<paramref name="ct"/>) очередь не держит.
    /// </summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> build, CancellationToken ct)
    {
        await EnterAsync(ct);
        try
        {
            return await build();
        }
        finally
        {
            Release();
        }
    }

    private async Task EnterAsync(CancellationToken ct)
    {
        LinkedListNode<TaskCompletionSource> node;
        lock (_gate)
        {
            if (_active < Limit())
            {
                _active++;
                return;
            }
            node = _queue.AddLast(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
        }

        try
        {
            await node.Value.Task.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            bool granted;
            lock (_gate)
            {
                granted = node.List is null;
                if (!granted) _queue.Remove(node);
            }
            // Место выдали в тот же миг, как посетитель ушёл, — возвращаем его следующему.
            if (granted) Release();
            throw;
        }
    }

    private void Release()
    {
        var limit = Limit();
        lock (_gate)
        {
            _active--;
            while (_active < limit && _queue.First is { } node)
            {
                _queue.Remove(node);
                _active++;
                node.Value.SetResult();
            }
        }
    }
}
