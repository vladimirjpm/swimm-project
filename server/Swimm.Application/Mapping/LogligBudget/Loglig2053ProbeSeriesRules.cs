namespace Swimm.Application.Mapping;

/// <summary>
/// Серия пробы темпа :2053 (решение Влада 16.12.2026, по умолчанию выключена): вместо одного запроса — подряд, с паузой
/// <see cref="Loglig2053ProbeSettings.SeriesGapKey"/> (но не меньше общей паузы очереди), до первого 429 или до потолка
/// <see cref="Loglig2053ProbeSettings.SeriesMaxKey"/>. Разовая: после серии ключ <see cref="Loglig2053ProbeSettings.SeriesEnabledKey"/>
/// выключается сам. Серия с 429 — событие 429: дальше до срока «закрыт до» запросов нет (правило Влада 17.12.2026).
/// </summary>
public static class Loglig2053ProbeSeriesRules
{
    /// <summary>Исход — серия, кончившаяся 429.</summary>
    public static bool Ended429(Loglig2053ProbeOutcome o) => o.Status == Loglig2053ProbeRules.Series && o.Series?.First429At is not null;

    /// <summary>
    /// Итог серии: «серия: 429 на 23-м запросе за 2 мин 12 с (шаг 6 с) · Retry-After … · серия выключена»,
    /// «серия: 60 запросов без 429 за 6 мин (шаг 6 с, потолок 60) · серия выключена», «серия: сбой на 5-м запросе (…)».
    /// </summary>
    public static string Text(Loglig2053ProbeOutcome o)
    {
        if (o.Series is not { } s) return "серия";
        var took = $"за {Short(s.Seconds)} (шаг {s.GapSeconds} с";
        var body = s.First429At is { } k
            ? $"серия: 429 на {k}-м запросе {took})"
              + (o.RetryAfterSeconds is { } r ? $" · Retry-After {r} с" : " · без Retry-After")
              + (o.BlockedUntilUtc is { } until ? $" (до {Loglig2053ProbeRules.Il(until)})" : "")
              + (o.Denial is { } d ? $" · {OutboundDenialRules.Text(d)}" : "")
            : o.ErrorMessage is { } msg
                ? $"серия: сбой на {s.Sent}-м запросе ({msg}) {took})"
                : $"серия: {s.Sent} {Requests(s.Sent)} без 429 {took}, потолок {s.Max})";
        return body + (s.Disabled ? " · серия выключена" : " · серия НЕ выключена — выключите вручную");
    }

    /// <summary>Строка «последняя серия» для дашборда.</summary>
    public static Loglig2053ProbeSeriesLine Line(Loglig2053ProbeOutcome o) => new(
        o.AtUtc, Loglig2053ProbeRules.Il(o.AtUtc), o.Series?.Sent ?? 0, o.Series?.First429At, Short(o.Series?.Seconds ?? 0),
        o.Series?.GapSeconds ?? 0, Loglig2053ProbeUserAgent.Parse(o.UserAgent), Text(o));

    /// <summary>Срок серии: «45 с», «2 мин 12 с», дальше — как <see cref="Loglig2053ProbeRules.Duration"/>.</summary>
    public static string Short(long seconds)
    {
        if (seconds < 3600 && seconds >= 60)
        {
            var sec = seconds % 60;
            return sec == 0 ? $"{seconds / 60} мин" : $"{seconds / 60} мин {sec} с";
        }
        return Loglig2053ProbeRules.Duration(seconds);
    }

    private static string Requests(int n)
    {
        var tail = n % 100;
        if (tail is >= 11 and <= 14) return "запросов";
        return (n % 10) switch { 1 => "запрос", 2 or 3 or 4 => "запроса", _ => "запросов" };
    }
}
