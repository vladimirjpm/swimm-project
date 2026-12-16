namespace Swimm.Application.Mapping;

/// <summary>
/// Замер блока пробой темпа :2053 (решение Влада 16.12.2026). Факт: 16.12 в 11:27 IL loglig ответил 429 с Retry-After
/// 45182 с (до 00:00 IL), а к 12:46 IL тот же адрес уже открывался в браузере — обещанный срок сильно завышен. Поэтому после
/// 429 проба ходит раз в <see cref="Loglig2053ProbeSettings.BlockCheckMinutesKey"/> минут мимо своего «закрыт до»:
/// повторный 429 — «всё ещё 429» (<see cref="Loglig2053ProbeRules.Still"/>, не новое событие), первый ответ не 429 закрывает
/// замер — длина блока не больше «сейчас − 429» (верхняя граница, точность — шаг проверки). Потом снова обычный шаг.
/// </summary>
public static class Loglig2053ProbeBlockRules
{
    /// <summary>Замер открыт этим исходом и ещё не закрыт.</summary>
    public static bool IsMeasuring(Loglig2053ProbeOutcome? o) => o?.Block is { MeasuredSeconds: null };

    /// <summary>Следующая проба — проверка замера: замер включён и прошлый исход оставил его открытым.</summary>
    public static bool Measuring(Loglig2053ProbeOutcome? previous, int blockCheckMinutes) =>
        blockCheckMinutes > 0 && IsMeasuring(previous);

    /// <summary>Шаг расписания: пока идёт замер — минуты замера, иначе обычный шаг пробы.</summary>
    public static TimeSpan Interval(Loglig2053ProbeOutcome? previous, TimeSpan normal, int blockCheckMinutes) =>
        Measuring(previous, blockCheckMinutes) ? TimeSpan.FromMinutes(blockCheckMinutes) : normal;

    /// <summary>
    /// Замер после этой пробы. <paramref name="open"/> — открытый замер, если эта проба — его проверка; иначе null.
    /// Замер выключен — null всегда (старое поведение).
    /// </summary>
    public static Loglig2053ProbeBlock? After(
        Loglig2053ProbeBlock? open, string status, bool is429Event, long? retryAfterSeconds, DateTime nowUtc, bool measure)
    {
        if (!measure) return null;
        if (open is not null)
            return status switch
            {
                Loglig2053ProbeRules.Still => open with { Checks = open.Checks + 1 },
                Loglig2053ProbeRules.Ok => open with
                {
                    Checks = open.Checks + 1,
                    MeasuredSeconds = (long)Math.Max(0, (nowUtc - open.StartedAtUtc).TotalSeconds),
                },
                _ => open,   // сбой сети: замер продолжается, проверка не засчитана
            };
        return is429Event ? new Loglig2053ProbeBlock(nowUtc, 0, retryAfterSeconds) : null;
    }

    /// <summary>
    /// Сколько длился блок, открытый этим 429: «≤ 1 ч 15 мин» — замер закрыт; «идёт…» — замер открыт сейчас (и включён); «—» —
    /// не мерили (замер выключен или журнал его не сохранил).
    /// </summary>
    /// <param name="parsedNewestFirst">Исходы журнала, свежие первыми.</param>
    public static (string Text, long? Seconds) Lasted(
        Loglig2053ProbeOutcome opening, IReadOnlyList<Loglig2053ProbeOutcome> parsedNewestFirst, int blockCheckMinutes)
    {
        var closed = parsedNewestFirst.FirstOrDefault(p =>
            p.Block is { MeasuredSeconds: not null } b && b.StartedAtUtc == opening.AtUtc);
        if (closed?.Block?.MeasuredSeconds is { } s) return ($"≤ {Loglig2053ProbeRules.Duration(s)}", s);
        var latest = parsedNewestFirst.Count > 0 ? parsedNewestFirst[0] : null;
        return Measuring(latest, blockCheckMinutes) && latest!.Block!.StartedAtUtc == opening.AtUtc ? ("идёт…", null) : ("—", null);
    }

    /// <summary>Итог проверки замера: «всё ещё 429 · блок длится ≥ 45 мин (проверка 3)».</summary>
    public static string StillText(Loglig2053ProbeOutcome o) => o.Block is { } b
        ? $"всё ещё 429 · блок длится ≥ {Loglig2053ProbeRules.Duration((long)(o.AtUtc - b.StartedAtUtc).TotalSeconds)} (проверка {b.Checks})"
        : "всё ещё 429";

    /// <summary>
    /// Итог закрывшего замер ответа: «200 · блок длился ≤ 1 ч 15 мин (Retry-After обещал 12 ч 33 мин, проверок 5)».
    /// </summary>
    public static string ClosedText(int? httpStatus, Loglig2053ProbeBlock b) =>
        $"{httpStatus?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "ответ"} · блок длился ≤ "
        + Loglig2053ProbeRules.Duration(b.MeasuredSeconds ?? 0)
        + (b.PromisedSeconds is { } p ? $" (Retry-After обещал {Loglig2053ProbeRules.Duration(p)}, проверок {b.Checks})"
            : $" (Retry-After не было, проверок {b.Checks})");
}
