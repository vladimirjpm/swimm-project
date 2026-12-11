using System.Globalization;

namespace Swimm.Application.Validation;

/// <summary>Находка <see cref="ProtocolDateRule"/>: дата файла и дата, на которой сошлись свидетели.</summary>
/// <param name="FileDate">Единственная дата файла (dd/MM/yyyy), как её напечатал протокол.</param>
/// <param name="WitnessDate">Дата календаря федерации и старт-листа (dd/MM/yyyy) — её и берём.</param>
public sealed record ProtocolDateFinding(string FileDate, string WitnessDate)
{
    /// <summary>Строка журнала импорта и предупреждение превью.</summary>
    public string Message =>
        $"{ProtocolDateRule.Marker}: в протоколе {FileDate}, а календарь федерации и старт-лист " +
        $"говорят {WitnessDate} — день записан датой {WitnessDate} (docs/data-integrity.md, Р141).";
}

/// <summary>
/// Р141: «у заплывов протокола напечатан не тот день». Дату дня парсер берёт из строки заплыва
/// («09:45 09/12/2026») — для многодневки это единственный способ разложить события по дням. Но
/// loglig иногда ставит всем заплывам ОДНОДНЕВНОГО старта соседнюю дату (compID 16929, «גביע קרן
/// טנדלר»: в шапке и в календаре 10/12, у каждого заплыва 09/12) — и соревнование уезжает на
/// чужой день календаря.
///
/// Одной шапке верить нельзя: у перенесённого старта в названии остаётся СТАРАЯ дата, а верная —
/// как раз у заплывов. Поэтому дату файла отменяют только ДВА независимых свидетеля разом:
/// <list type="bullet">
/// <item>в файле ровно одна дата D;</item>
/// <item>календарь федерации держит старт однодневным, датой C;</item>
/// <item>все заплывы старт-листа этого compID приходятся на один местный день S;</item>
/// <item>C = S и C ≠ D.</item>
/// </list>
/// Нет старт-листа, календарь многодневный или свидетели спорят — дата файла остаётся как есть.
/// Чистая функция, без базы.
/// </summary>
public static class ProtocolDateRule
{
    /// <summary>Начало сообщения — по нему его узнают в журнале и тестах.</summary>
    public const string Marker = "⚠ Дата протокола исправлена";

    private const string DateFormat = "dd/MM/yyyy";

    /// <param name="fileDates">Даты строк файла (dd/MM/yyyy).</param>
    /// <param name="calendarStart">Первый день по календарю федерации; null — старта в календаре нет.</param>
    /// <param name="calendarEnd">Последний день по календарю.</param>
    /// <param name="heatDays">Местные (Израиль) дни заплывов старт-листа.</param>
    public static ProtocolDateFinding? Detect(
        IEnumerable<string?> fileDates, DateTime? calendarStart, DateTime? calendarEnd, IEnumerable<DateTime> heatDays)
    {
        var dates = fileDates.Select(d => d?.Trim() ?? "").Where(d => d.Length > 0).Distinct().ToList();
        if (dates is not [var fileDate]) return null;
        if (!DateTime.TryParseExact(fileDate, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var file))
            return null;

        if (calendarStart is not { } start || calendarEnd is not { } end || start.Date != end.Date) return null;

        var days = heatDays.Select(d => d.Date).Distinct().ToList();
        if (days is not [var heatDay] || heatDay != start.Date) return null;
        if (heatDay == file.Date) return null;

        return new ProtocolDateFinding(fileDate, heatDay.ToString(DateFormat, CultureInfo.InvariantCulture));
    }
}
