namespace Swimm.Application.Mapping;

/// <summary>
/// «Ночь остановлена отказом :2053» (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §7). Раннер открывает наблюдение
/// (<see cref="Watch"/>) на каждый шаг ночи; <c>OutboundPaceHandler</c> отмечает первый отказ к <c>loglig.com:2053</c> — потолок
/// дня, число вида, выключатель, «закрыт до», ответ 429 — и считает ушедшие в сеть запросы (<see cref="Sent"/>). Сервисы,
/// которые глотают сетевые ошибки внутри (карточки пловцов через <c>LogligClient</c> возвращают null), смотрят
/// <see cref="Requested"/>: отказ — не «карточка не открылась», а стоп; оставшиеся не трогаются и ждут следующей ночи.
/// Как <see cref="BackgroundJobScope"/>, держится на <see cref="AsyncLocal{T}"/>: ячейка общая для всего, что вызвано изнутри
/// наблюдения. Без наблюдения — ничего не отмечается.
/// </summary>
public static class Loglig2053Stop
{
    private sealed class Cell
    {
        public string? Reason;
        public int Sent;
    }

    private static readonly AsyncLocal<Cell?> Current = new();

    /// <summary>Причина первого отказа :2053 в наблюдении; null — отказов не было (или наблюдения нет).</summary>
    public static string? Reason => Current.Value?.Reason;

    /// <summary>Внутри наблюдения :2053 уже отказал — дальше в сеть не ходить.</summary>
    public static bool Requested => Current.Value?.Reason is not null;

    /// <summary>Запросов к :2053, ушедших в сеть внутри наблюдения (ответ 429 — тоже запрос; отказ до сети — нет).</summary>
    public static int Sent => Current.Value?.Sent ?? 0;

    /// <summary>Начать наблюдение (вложенное — своё, внешнее после Dispose восстанавливается).</summary>
    public static IDisposable Watch()
    {
        var previous = Current.Value;
        Current.Value = new Cell();
        return new Scope(previous);
    }

    /// <summary>Отметить отказ :2053 (первая причина остаётся).</summary>
    public static void Note(string reason)
    {
        if (Current.Value is { } cell) cell.Reason ??= reason;
    }

    /// <summary>Запрос к :2053 ушёл в сеть (зовёт обработчик очереди).</summary>
    public static void CountSent()
    {
        if (Current.Value is { } cell) Interlocked.Increment(ref cell.Sent);
    }

    private sealed class Scope(Cell? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
