using System.Text.RegularExpressions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Время заплыва, как его набирает тренер в сетке (потоки занятия, этап 4) — без БД. На телефоне
/// открыта цифровая клавиатура, двоеточия на ней нет, поэтому оно не обязательно: последние две цифры
/// до точки — секунды, что левее — минуты.
/// <code>
/// 129 → 1:29      39 → 0:39      111.08 → 1:11.08      32.3 → 0:32.3      1:29 → 1:29
/// </code>
/// Запятая — то же, что точка (клавиатура с запятой). Доли — одна или две цифры (ручной секундомер:
/// десятые или сотые). Секунды — до 59: «75» не принимается (то ли 1:15, то ли опечатка), пиши «115».
/// Клиентское зеркало — <c>heats/race-time-input.ts</c>, те же примеры в тестах обеих сторон.
/// </summary>
public static partial class RaceTimeText
{
    /// <summary>Потолок — меньше часа: заплыв на тренировке длиннее не бывает, а опечатку ловит.</summary>
    public const int MaxMinutes = 59;

    [GeneratedRegex(@"^(?:(\d{1,2}):(\d{1,2})|(\d{1,4}))(?:\.(\d{1,2}))?$")]
    private static partial Regex Rx();

    /// <summary>
    /// Разобрать набранное. <paramref name="text"/> — запись для хранения и показа («M:SS» или
    /// «M:SS.f[f]», доли как набраны). false — пусто или не время.
    /// </summary>
    public static bool TryParse(string? raw, out int ms, out string text)
    {
        ms = 0;
        text = "";
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var match = Rx().Match(raw.Trim().Replace(',', '.'));
        if (!match.Success) return false;

        int minutes, seconds;
        if (match.Groups[1].Success)
        {
            minutes = int.Parse(match.Groups[1].Value);
            seconds = int.Parse(match.Groups[2].Value);
        }
        else
        {
            var digits = match.Groups[3].Value;
            var split = Math.Max(0, digits.Length - 2);
            minutes = split == 0 ? 0 : int.Parse(digits[..split]);
            seconds = int.Parse(digits[split..]);
        }
        if (seconds > 59 || minutes > MaxMinutes) return false;

        var fraction = match.Groups[4].Success ? match.Groups[4].Value : "";
        ms = (minutes * 60 + seconds) * 1000 + (fraction.Length == 0 ? 0 : int.Parse(fraction.PadRight(3, '0')));
        if (ms <= 0) return false;

        text = $"{minutes}:{seconds:D2}" + (fraction.Length == 0 ? "" : "." + fraction);
        return true;
    }
}
