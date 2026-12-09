using Swimm.Application.Abstractions;
using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>
/// Вечернее окно results-auto (Влад 09.12.2026: «PDF протокола пока раз в день вечером»). loglig закрыл
/// нашему клиенту :2053 после частых заборов; чтобы на открытый loglig.com ходить как можно реже, тики
/// results-auto идут только с <see cref="FromLocalHourKey"/> по Израилю и до полуночи. Внутри окна —
/// обычный шаг (<c>ResultsAutoIntervalHours</c>, одна строка за тик): при 20:00 и шаге 1 ч — до 4 стартов
/// за вечер. 0 — окна нет, круглосуточно (как было до 09.12).
/// </summary>
public static class ResultsAutoTickWindow
{
    public const string FromLocalHourKey = "ResultsAutoFromLocalHour";

    public const int DefaultFromLocalHour = 20;

    /// <summary>Час начала окна из настроек; кривое значение — умолчание.</summary>
    public static int FromHour(ISettingsService settings)
    {
        var hour = settings.GetValue(FromLocalHourKey, DefaultFromLocalHour);
        return hour is >= 0 and <= 23 ? hour : DefaultFromLocalHour;
    }

    /// <summary>Открыто ли окно: с часа начала по Израилю до полуночи; 0 — всегда.</summary>
    public static bool IsOpen(DateTime nowUtc, int fromHour) =>
        fromHour <= 0 || IsraelTime.ToLocal(nowUtc).Hour >= fromHour;

    /// <summary>
    /// Первый момент не раньше <paramref name="afterUtc"/>, когда окно открыто: сам момент, если окно
    /// уже открыто, иначе сегодняшний час начала по Израилю. Нужен мониторингу: днём задача не
    /// «просрочена», а ждёт вечера.
    /// </summary>
    public static DateTime NextOpenUtc(DateTime afterUtc, int fromHour)
    {
        if (IsOpen(afterUtc, fromHour)) return afterUtc;
        var local = IsraelTime.ToLocal(afterUtc);
        return IsraelTime.ToUtc(local.Date.AddHours(fromHour)) ?? afterUtc;
    }
}
