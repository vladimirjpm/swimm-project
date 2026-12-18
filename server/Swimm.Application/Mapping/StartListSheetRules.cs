using System.Security.Cryptography;
using System.Text;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;

namespace Swimm.Application.Mapping;

/// <summary>Общий стартовый лист соревнования по всем дням: пуст ли целиком и его отпечаток.</summary>
/// <param name="AllEmpty">У всех дней посева нет — loglig ответил пустым телом.</param>
/// <param name="Hash">SHA-256 (hex) по дням: «дата=отпечаток дня» строками, дни по порядку.</param>
public sealed record StartListSheetSummary(bool AllEmpty, string Hash);

/// <summary>
/// «Сначала SL» (решение Влада 08.12.2026, docs/plans/start-list-plan.md): фоновый обход сперва
/// спрашивает общий стартовый лист (кнопка «SL» loglig; с 18.12.2026 — все дни одним запросом «הכל», до того — запрос на день) и только
/// если он изменился, идёт по заплывам (запрос на каждый). 08.12 до 429 ушло ~325 запросов, из них
/// ~212 — полные обходы ближайших стартов, у которых посева не было. Чистые функции — тесты без сети.
/// </summary>
public static class StartListSheetRules
{
    /// <summary>
    /// Дни, за которые спрашивать SL: даты заплывов программы, а заплыв без времени (или с датой-опечаткой,
    /// <paramref name="trustedDay"/> вернул null) — первый день старта. Берём программу, а не даты
    /// «Входящих»: у loglig заплывы бывают и на день позже (compID 16854, Р86), и SL этого дня иначе не спросили бы.
    /// </summary>
    public static IReadOnlyList<DateOnly> Days(
        IEnumerable<LogligDisciplineGridRowDto> grid, Func<DateTime?, DateTime?> trustedDay, DateTime dateStart) =>
        grid.Select(e => DateOnly.FromDateTime((trustedDay(e.StartAtLocal) ?? dateStart).Date))
            .Distinct()
            .Order()
            .ToList();

    /// <summary>
    /// Уровень 1 (docs/plans/loglig-request-levels-plan.md §2.7): дни SL — даты федерации из «Входящих» подряд, без
    /// программы loglig. Конец раньше начала (опечатка) — только первый день. Цена: если loglig держит старт на другую
    /// дату (16929), SL на дату федерации пуст — это известное ограничение уровня 1, затягивают руками.
    /// </summary>
    public static IReadOnlyList<DateOnly> FederationDays(DateTime dateStart, DateTime dateEnd)
    {
        var first = DateOnly.FromDateTime(dateStart.Date);
        var last = DateOnly.FromDateTime(dateEnd.Date);
        if (last < first) last = first;
        var days = new List<DateOnly>();
        for (var d = first; d <= last && days.Count < 31; d = d.AddDays(1)) days.Add(d);
        return days;
    }

    /// <summary>Свести листы дней в один итог. Пустой день входит в отпечаток как «-»: посеяли его — отпечаток сменится.</summary>
    public static StartListSheetSummary Combine(IEnumerable<LogligStartListSheetDto> sheets)
    {
        var ordered = sheets.OrderBy(s => s.Day).ToList();
        var text = new StringBuilder();
        foreach (var s in ordered)
            text.Append(s.Day.ToString("yyyy-MM-dd")).Append('=').Append(s.Empty ? "-" : s.Fingerprint).Append('\n');
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
        return new StartListSheetSummary(ordered.All(s => s.Empty), hash);
    }

    /// <summary>
    /// Можно ли не ходить по заплывам: последний забор, кроме сорвавшихся целиком (<c>error</c> базу не
    /// трогает), — удачный (<c>ok</c>) и видел тот же отпечаток. <c>partial</c> не годится: часть заплывов
    /// тогда не прочиталась, и заявки по ним не сверены. Забор кнопкой отпечатка не пишет — после него
    /// один раз пойдёт полный обход.
    /// </summary>
    public static bool IsUnchanged(string? lastStatus, string? lastHash, string hash) =>
        lastStatus == StartListPullStatus.Ok && lastHash is not null
        && string.Equals(lastHash, hash, StringComparison.OrdinalIgnoreCase);
}
