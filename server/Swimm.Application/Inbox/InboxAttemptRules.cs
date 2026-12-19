using Swimm.Application.Constants;
using Swimm.Application.Dtos;

namespace Swimm.Application.Inbox;

/// <summary>
/// Учёт попыток друга (Влад, 19.12.2026). После каждой попытки скачать файл он пишет в <c>links.json</c>
/// время и счётчик за день; сайт по ним отдаёт блок <c>check</c> и решает, просить ли ещё раз:
/// пока не наступило <see cref="InboxCheckDto.NextCheckAt"/> — <c>waiting</c>, дальше <c>to_download</c>.
///
/// Сколько попыток в день — по правилам уровня 1 (слоты start-list: за 3 дня — 1, за 1–2 дня — 2, в день
/// старта — 1); карточка пловца — <see cref="CardChecksPerDay"/>. Следующая попытка — последняя +
/// <see cref="GapHours"/> часов; дневной лимит выбран — завтра утром. Чистые функции, без I/O.
/// </summary>
public static class InboxAttemptRules
{
    /// <summary>Пауза между попытками одного дня.</summary>
    public const int GapHours = 6;

    /// <summary>Карточку одного пловца просим не чаще раза в день.</summary>
    public const int CardChecksPerDay = 1;

    /// <summary>
    /// Блок <c>check</c>. Счётчику «сегодня» верим только с сегодняшней датой (вчерашний — уже ноль);
    /// даты нет — берём день последней попытки. <paramref name="morningHour"/> — час по Израилю, с которого
    /// начинается новый день попыток (конец тихих часов).
    /// </summary>
    public static InboxCheckDto Build(int checksPerDay, InboxAttempts? attempts, DateOnly today, int morningHour = 6)
    {
        DateTimeOffset? last = attempts?.CheckedAt is { } t ? Local(t) : null;
        var date = attempts?.AttemptDate ?? (last is { } l ? DateOnly.FromDateTime(l.DateTime) : null);
        // Попытка сегодня была, а счётчик не записан — считаем её одной.
        var lastToday = last is { } lt && DateOnly.FromDateTime(lt.DateTime) == today;
        var count = date == today ? Math.Max(attempts!.AttemptsToday, lastToday ? 1 : 0) : 0;

        DateTimeOffset? next = null;
        if (checksPerDay > 0)
        {
            if (count >= checksPerDay) next = Morning(today.AddDays(1), morningHour);
            else if (last is { } x) next = x.AddHours(GapHours);
        }
        return new InboxCheckDto(Math.Max(0, checksPerDay), count, last, next);
    }

    /// <summary>До окна службы: попыток не просим, следующая — утром дня, когда окно откроется.</summary>
    public static InboxCheckDto BeforeWindow(InboxAttempts? attempts, DateOnly today, DateOnly opens, int morningHour = 6) =>
        Build(0, attempts, today, morningHour) with { NextCheckAt = Morning(opens, morningHour) };

    /// <summary>Пора пробовать: попытки на сегодня есть и время следующей наступило (или её ещё не было).</summary>
    public static bool Due(InboxCheckDto check, DateTime nowUtc) =>
        check.ChecksPerDay > 0 && check.AttemptsToday < check.ChecksPerDay
        && (check.NextCheckAt is not { } next || nowUtc >= next.UtcDateTime);

    private static DateTimeOffset Local(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, IsraelTime.Zone);

    private static DateTimeOffset Morning(DateOnly day, int hour)
    {
        var local = day.ToDateTime(new TimeOnly(Math.Clamp(hour, 0, 23), 0));
        return new DateTimeOffset(local, IsraelTime.Zone.GetUtcOffset(local));
    }
}
