using System.Globalization;
using System.Text.RegularExpressions;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Swimm.Parsing.Parsers.Loglig;

/// <summary>
/// PDF общего стартового листа дня loglig («SL», <c>GenerateSwimmingAllStartList</c>) → заявки.
/// Файл скачивает админ в браузере и грузит руками (09.12.2026: страницы <c>loglig.com:2053</c>
/// отвечают нашему клиенту 429, а браузеру — 200).
///
/// Как устроен файл (проверено на «גביע חנוכה רמת השרון», 09.12.2026, 17 страниц):
/// <code>
/// Start list: 09/12/2026                   ← дата скачивания файла, НЕ день старта
/// איגוד השחייה בישראל
/// גביע חנוכה רמת השרון - 09/12/2026        ← перед каждым событием: название и ДЕНЬ этого события
/// משחה 1 - 50 חופשי - בנות 8-13          ← событие
/// מקצה: 1 16:30 גמר ישיר                  ← заплыв, время, раунд
/// מסלול | שם פרטי | שם משפחה | קוד אגודה | מועדון | שנת לידה | זמן כניסה   ← шапка таблицы
/// 1 | אדווה | שחר | 592 | מכבי א.ס. רמת השרון | 2018 | NT
/// </code>
///
/// Две вещи, без которых разбор врёт:
/// <list type="number">
/// <item><b>Иврит в PDF лежит визуально:</b> PdfPig отдаёт слово «משחה» как «החשמ». Слово с ивритом
///   разворачиваем, а слова в строке читаем справа налево (по убыванию X) — так же, как
///   <c>IsrOrgCompetitionParser</c> читает протоколы.</item>
/// <item><b>Колонки — по координатам шапки, а не по порядку слов.</b> Имя и фамилия бывают из
///   нескольких слов («רוני | בן נון»), и по одному порядку не понять, где кончается имя. Значения
///   стоят по центру под своими заголовками: слово относим к колонке с ближайшим центром.</item>
/// </list>
/// </summary>
public sealed partial class LogligStartListPdfParser : IStartListPdfParser
{
    /// <summary>Расстояние по вертикали, в пределах которого слова — одна строка (pt).</summary>
    private const double LineTolerance = 2.5;

    /// <summary>Зазор между словами ОДНОГО заголовка («שם פרטי» — 2 pt); между колонками — десятки.</summary>
    private const double HeaderWordGap = 8;

    private enum Column { Lane, FirstName, LastName, ClubCode, Club, BirthYear, Seed }

    /// <summary>Слово-признак заголовка колонки (логический порядок).</summary>
    private static readonly (string Marker, Column Column)[] HeaderMarkers =
    [
        ("מסלול", Column.Lane),
        ("פרטי", Column.FirstName),
        ("משפחה", Column.LastName),
        ("קוד", Column.ClubCode),
        ("מועדון", Column.Club),
        ("לידה", Column.BirthYear),
        ("כניסה", Column.Seed),
    ];

    public LogligStartListPdfDto Parse(byte[] pdf)
    {
        if (pdf.Length < 4 || pdf[0] != '%' || pdf[1] != 'P' || pdf[2] != 'D' || pdf[3] != 'F')
            throw new InvalidOperationException("Файл не PDF.");

        using var doc = PdfDocument.Open(pdf);

        DateOnly? day = null;
        DateOnly? headerDay = null;
        DateOnly? eventDay = null;
        var competitionName = string.Empty;
        var events = new List<EventBuilder>();
        EventBuilder? current = null;
        var heat = 0;
        string? heatTime = null;
        var round = string.Empty;
        List<(Column Column, double Center)>? columns = null;

        foreach (var page in doc.GetPages())
        {
            foreach (var line in Lines(page.GetWords()))
            {
                var text = LogicalText(line);

                // «Start list: 09/12/2026» — латиница: при чтении справа налево порядок слов
                // переворачивается, поэтому ищем дату и слово, а не всю фразу.
                // ⚠ Это дата СКАЧИВАНИЯ файла, а не день соревнования (18.12.2026: лист февральского старта,
                // скачанный 18.12, несёт «Start list: 18/12/2026»). День берём из строки «название - дата»
                // ниже; эта дата — только запасной вариант, если такой строки в файле нет.
                if (text.Contains("Start", StringComparison.Ordinal)
                    && DateRx().Match(text) is { Success: true } dm)
                {
                    headerDay ??= ParseDay(dm.Value);
                    continue;
                }

                // «название - dd/MM/yyyy» стоит перед КАЖДЫМ событием и несёт его день: в общем листе
                // многодневки («הכל») дни идут подряд в одном файле, и другого признака дня в нём нет.
                if (CompetitionLineRx().Match(text) is { Success: true } cm
                    && !EventRx().IsMatch(text) && ParseDay(cm.Groups[2].Value) is DateOnly lineDay)
                {
                    eventDay = lineDay;
                    day ??= lineDay;
                    if (competitionName.Length == 0) competitionName = cm.Groups[1].Value.Trim();
                    continue;
                }

                if (EventRx().Match(text) is { Success: true } em)
                {
                    current = StartEvent(int.Parse(em.Groups[1].Value, CultureInfo.InvariantCulture), text, eventDay);
                    events.Add(current);
                    heat = 0;
                    heatTime = null;
                    round = string.Empty;
                    continue;
                }

                if (HeatRx().Match(text) is { Success: true } hm)
                {
                    heat = int.Parse(hm.Groups[1].Value, CultureInfo.InvariantCulture);
                    var t = LogligStartListParser.ParseHeatTime(text);
                    heatTime = t?.ToString("HH:mm", CultureInfo.InvariantCulture);
                    if (LogligStartListParser.LooksLikeRound(text)) round = LogligStartListParser.RoundOf(text);
                    continue;
                }

                if (IsHeader(text))
                {
                    columns = HeaderColumns(line);
                    continue;
                }

                if (current is null || heat == 0 || columns is null) continue;
                var row = ReadRow(line, columns, heat, round, heatTime);
                if (row is not null) current.Rows.Add(row);
            }
        }

        if (events.Count == 0)
            throw new InvalidOperationException(
                "В файле нет ни одного события «משחה N - …» — это не стартовый лист loglig («SL»)?");

        return new LogligStartListPdfDto(day ?? headerDay, competitionName, events.Select(e => e.Build()).ToList());
    }

    // ── Строки и слова ───────────────────────────────────────────────────────

    /// <summary>Слова страницы → строки сверху вниз; внутри строки слова слева направо.</summary>
    private static IEnumerable<List<Word>> Lines(IEnumerable<Word> words)
    {
        var lines = new List<(double Y, List<Word> Words)>();
        foreach (var w in words.OrderByDescending(w => w.BoundingBox.Bottom))
        {
            var y = w.BoundingBox.Bottom;
            if (lines.Count > 0 && Math.Abs(lines[^1].Y - y) <= LineTolerance)
                lines[^1].Words.Add(w);
            else
                lines.Add((y, [w]));
        }
        return lines.Select(l => l.Words.OrderBy(w => w.BoundingBox.Left).ToList());
    }

    /// <summary>Слова в логическом порядке (справа налево), иврит развёрнут.</summary>
    internal static string LogicalText(IEnumerable<Word> words) =>
        string.Join(' ', words.OrderByDescending(w => w.BoundingBox.Left).Select(w => Logical(w.Text)));

    /// <summary>«החשמ» → «משחה». Слово без иврита (числа, время, латиница) — как есть.</summary>
    internal static string Logical(string word) =>
        word.Any(IsHebrew) ? new string(word.Reverse().ToArray()) : word;

    private static bool IsHebrew(char c) => c is >= '֐' and <= '׿';

    // ── Шапка таблицы ────────────────────────────────────────────────────────

    private static bool IsHeader(string text) =>
        text.Contains("מסלול", StringComparison.Ordinal) && text.Contains("פרטי", StringComparison.Ordinal);

    /// <summary>
    /// Шапка → центры колонок. Слова заголовка склеиваем по малому зазору («שם»+«פרטי»), группу
    /// опознаём по слову-признаку. Центр группы — середина её рамки: значения стоят по центру.
    /// </summary>
    private static List<(Column, double)> HeaderColumns(List<Word> line)
    {
        var groups = new List<List<Word>>();
        foreach (var w in line)
        {
            if (groups.Count > 0 && w.BoundingBox.Left - groups[^1][^1].BoundingBox.Right <= HeaderWordGap)
                groups[^1].Add(w);
            else
                groups.Add([w]);
        }

        var columns = new List<(Column, double)>();
        foreach (var g in groups)
        {
            var label = LogicalText(g);
            foreach (var (marker, column) in HeaderMarkers)
            {
                if (!label.Contains(marker, StringComparison.Ordinal)) continue;
                columns.Add((column, (g[0].BoundingBox.Left + g[^1].BoundingBox.Right) / 2));
                break;
            }
        }

        if (columns.All(c => c.Item1 != Column.Lane) || columns.All(c => c.Item1 != Column.FirstName))
            throw new InvalidOperationException("Шапка таблицы стартового листа не разобралась: нет «מסלול» / «שם פרטי».");
        return columns;
    }

    // ── Строка заявки ────────────────────────────────────────────────────────

    private static LogligStartListRowDto? ReadRow(
        List<Word> line, List<(Column Column, double Center)> columns, int heat, string round, string? heatTime)
    {
        var cells = new Dictionary<Column, List<Word>>();
        foreach (var w in line)
        {
            var center = (w.BoundingBox.Left + w.BoundingBox.Right) / 2;
            var column = columns.MinBy(c => Math.Abs(c.Center - center)).Column;
            if (!cells.TryGetValue(column, out var list)) cells[column] = list = [];
            list.Add(w);
        }

        string Cell(Column c) => cells.TryGetValue(c, out var ws) ? LogicalText(ws).Trim() : string.Empty;

        if (!int.TryParse(Cell(Column.Lane), NumberStyles.None, CultureInfo.InvariantCulture, out var lane))
            return null;

        var first = Cell(Column.FirstName);
        var last = Cell(Column.LastName);
        // Пустая дорожка: номер есть, пловца нет.
        if (first.Length == 0 && last.Length == 0) return null;

        int? birthYear = int.TryParse(Cell(Column.BirthYear), NumberStyles.None, CultureInfo.InvariantCulture, out var y)
                         && y is > 1900 and < 2100 ? y : null;

        // Имя одной ячейкой «имя фамилия» — так же, как его печатает HTML-протокол: дальше его
        // режет и сопоставляет с базой LogligSwimmerNameResolver.
        var fullName = string.Join(' ', new[] { first, last }.Where(s => s.Length > 0));

        return new LogligStartListRowDto(
            heat, lane, LogligId: null, fullName, birthYear, Cell(Column.Club),
            LogligStartListParser.NormalizeSeedTime(Cell(Column.Seed)), round, heatTime);
    }

    // ── Событие ──────────────────────────────────────────────────────────────

    private sealed class EventBuilder(int number, string disciplineRaw, string category, DateOnly? day)
    {
        public List<LogligStartListRowDto> Rows { get; } = [];

        public LogligStartListPdfEventDto Build()
        {
            var (style, distance, isRelay) = LogligStartListParser.ParseDiscipline(disciplineRaw);
            var (gender, ageBand) = LogligStartListParser.ParseCategory(category);
            return new LogligStartListPdfEventDto(
                number, disciplineRaw, category, style, distance, gender, ageBand, isRelay, Rows, day);
        }
    }

    /// <summary>
    /// «משחה 1 - 50 חופשי - בנות 8-13» → №1, «50 חופשי», «בנות 8-13». Режем по тире С ПРОБЕЛАМИ:
    /// внутри возрастной полосы тире без пробелов («8-13»).
    /// </summary>
    private static EventBuilder StartEvent(int number, string text, DateOnly? day)
    {
        var parts = DashRx().Split(text).Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var discipline = parts.Count > 1 ? parts[1] : string.Empty;
        var category = parts.Count > 2 ? string.Join(" - ", parts.Skip(2)) : string.Empty;
        return new EventBuilder(number, discipline, category, day);
    }

    private static DateOnly? ParseDay(string ddMMyyyy) =>
        DateOnly.TryParseExact(ddMMyyyy, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : null;

    [GeneratedRegex("""\d{2}/\d{2}/\d{4}""")]
    private static partial Regex DateRx();

    [GeneratedRegex("""^משחה\s+(\d+)\s+-\s+""")]
    private static partial Regex EventRx();

    [GeneratedRegex("""^מקצה:\s*(\d+)""")]
    private static partial Regex HeatRx();

    [GeneratedRegex("""^(.+?)\s+-\s+(\d{2}/\d{2}/\d{4})$""")]
    private static partial Regex CompetitionLineRx();

    [GeneratedRegex("""\s+-\s+""")]
    private static partial Regex DashRx();
}
