using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>
/// Слоты уровня 1 (docs/plans/loglig-request-levels-plan.md §2.3): моменты суток <c>HH:00</c> по Израилю, заданные
/// настройкой строкой «6,20». Правило слота — «пора, если сегодня уже наступил слот, а забора после него не было».
/// Слот берётся только СЕГОДНЯШНИЙ (по Израилю): старт, вошедший в окно в полночь, не тянется до первого слота дня,
/// а вчерашний пропущенный слот не догоняется ночью. Летнее/зимнее время — через <see cref="IsraelTime"/>; час из
/// «дыры» перехода (02:00–03:00 весной) пропускается.
/// </summary>
public static class LocalHourSlots
{
    /// <summary>Разобрать «6, 20»: часы 0–23 без повторов, по возрастанию. Плохо задано (пусто, мусор, повтор, 24) — null.</summary>
    public static IReadOnlyList<int>? TryParse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var hours = new List<int>();
        foreach (var part in value.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, out var h) || h is < 0 or > 23 || hours.Contains(h)) return null;
            hours.Add(h);
        }
        hours.Sort();
        return hours;
    }

    public static bool IsValid(string? value) => TryParse(value) is not null;

    /// <summary>Как хранить и показывать: «6,20».</summary>
    public static string Format(IEnumerable<int> hours) => string.Join(",", hours);

    /// <summary>Подпись для людей: «06:00 и 20:00».</summary>
    public static string Human(IReadOnlyList<int> hours) =>
        hours.Count switch
        {
            0 => "—",
            1 => $"{hours[0]:00}:00",
            _ => string.Join(", ", hours.Take(hours.Count - 1).Select(h => $"{h:00}:00")) + $" и {hours[^1]:00}:00",
        };

    /// <summary>Момент <paramref name="hour"/>:00 по Израилю в день <paramref name="localDate"/> (UTC); null — час из «дыры» перехода.</summary>
    public static DateTime? At(DateTime localDate, int hour) =>
        IsraelTime.ToUtc(DateTime.SpecifyKind(localDate.Date.AddHours(hour), DateTimeKind.Unspecified)) is { } utc
            ? DateTime.SpecifyKind(utc, DateTimeKind.Utc)
            : null;

    /// <summary>Последний СЕГОДНЯШНИЙ (по Израилю) слот, который уже наступил (≤ now); null — сегодня слотов ещё не было.</summary>
    public static DateTime? LastTodayAt(DateTime nowUtc, IReadOnlyList<int> hours)
    {
        var today = IsraelTime.ToLocal(nowUtc).Date;
        DateTime? last = null;
        foreach (var h in hours)
            if (At(today, h) is { } t && t <= nowUtc) last = t;
        return last;
    }

    /// <summary>Слоты дня <paramref name="localDate"/> в UTC по порядку.</summary>
    public static IEnumerable<DateTime> OfDay(DateTime localDate, IReadOnlyList<int> hours)
    {
        foreach (var h in hours)
            if (At(localDate, h) is { } t) yield return t;
    }
}
