namespace Swimm.Application.Mapping;

/// <summary>
/// П1 (docs/plans/loglig-week-budget-plan.md §5, принят Владом 10.12.2026): после 429 от <c>loglig.com:2053</c> молчать
/// столько, сколько просит сам loglig в <c>Retry-After</c>, а не только <c>LogligBlockPauseMinutes</c>. До П1 заголовок
/// только писался в лог: через 3 часа (или после перезапуска) процесс снова шёл на :2053, даже если loglig назвал 5,7
/// суток, — повторный заход во время запрета, похоже, и растянул его с часов до суток.
/// Остальные адреса после 429 ведут себя как раньше (только <c>LogligBlockPauseMinutes</c>).
/// </summary>
public static class LogligRetryAfterRules
{
    /// <summary>Дольше двух недель не молчим, что бы ни прислали: опечатка в заголовке не должна закрыть :2053 навсегда.</summary>
    public static readonly TimeSpan MaxPause = TimeSpan.FromDays(14);

    /// <summary>
    /// На сколько замолчать после 429. Заголовок есть (секундами или датой) — его срок, но не меньше
    /// <paramref name="blockPauseMinutes"/> и не больше <see cref="MaxPause"/>. Заголовка нет — <paramref name="blockPauseMinutes"/>,
    /// как раньше. null — не останавливаться (заголовка нет или он в прошлом, а <c>LogligBlockPauseMinutes</c> = 0).
    /// </summary>
    public static TimeSpan? PauseFor(TimeSpan? delta, DateTimeOffset? date, int blockPauseMinutes, DateTime nowUtc)
    {
        var floor = TimeSpan.FromMinutes(Math.Max(0, blockPauseMinutes));
        TimeSpan? asked = delta ?? (date is { } at ? at.UtcDateTime - nowUtc : null);

        var pause = asked is { } a && a > floor ? a : floor;
        if (pause > MaxPause) pause = MaxPause;
        return pause > TimeSpan.Zero ? pause : null;
    }
}
