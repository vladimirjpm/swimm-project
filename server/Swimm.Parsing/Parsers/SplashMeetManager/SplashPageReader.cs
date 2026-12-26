using System.Text;
using UglyToad.PdfPig;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>Буква PDF: где стоит и чем напечатана. Отвязана от PdfPig, чтобы тесты собирали страницы сами.</summary>
internal readonly record struct SplashGlyph(double X, double EndX, double Y, string Text, bool Bold, double Size);

/// <summary>Ячейка таблицы: кусок текста, который Splash напечатал одним разом.</summary>
public sealed record SplashCell(double X, string Text, bool Bold = false);

/// <summary>Строка страницы: ячейки слева направо.</summary>
public sealed record SplashLine(double Y, IReadOnlyList<SplashCell> Cells)
{
    /// <summary>Текст строки целиком — ячейки через пробел.</summary>
    public string Text => SplashPageReader.Squeeze(string.Join(' ', Cells.Select(c => c.Text)));
}

/// <summary>Страница: строки сверху вниз. Notes — что при чтении страницы не удалось проверить.</summary>
public sealed record SplashPage(int Number, IReadOnlyList<SplashLine> Lines)
{
    public IReadOnlyList<SplashNote> Notes { get; init; } = [];
}

/// <summary>
/// PDF Splash Meet Manager → страницы из строк и ячеек.
///
/// Почему не готовые «слова» PdfPig. Splash печатает каждую ячейку таблицы отдельным куском
/// («ФАМИЛИЯ Имя», команда, код региона, время), и длинная команда наезжает на соседнюю колонку.
/// Сборщик слов склеивает наехавшие буквы по координате («Санкт-ПетербурСгПБ» — команда и код
/// «СПБ» вперемешку). Буквы же в PDF идут в том порядке, в каком их печатали, поэтому ячейку
/// собираем по порядку: следующая буква продолжает ячейку, пока начинается там, где кончилась
/// предыдущая.
///
/// Вторая беда — кернинг: ширины букв PdfPig считает неточно, и внутри одной ячейки бывают
/// «зазоры» до ±1,5 pt («СШОР "Дельта» + «" Казань», «I» + «I» + «I»). Такие куски склеиваем
/// обратно. Но настоящие соседние ячейки стоят так же близко («IIIюн.» и «ТАТР» — 0,7 pt), и
/// по одному зазору их не отличить. Отличаем по началу: ячейка начинается в колонке — на X,
/// с которого в этом файле куски начинаются и после большого зазора; обрывок кернинга на такой
/// X не попадает.
/// </summary>
internal static class SplashPageReader
{
    /// <summary>Буквы одной строки: разница базовых линий не больше (pt).</summary>
    private const double SameBaseline = 0.5;

    /// <summary>Следующая буква продолжает кусок, если начинается там, где кончилась предыдущая (pt).</summary>
    private const double LetterGap = 0.6;

    /// <summary>Наибольший «зазор» от кернинга внутри одной ячейки (pt). Измерено на 26 файлах: до ±1,4.</summary>
    private const double KerningGap = 1.6;

    /// <summary>Сколько раз X должен начать кусок после большого зазора, чтобы считаться колонкой.</summary>
    private const int ColumnStartMinCount = 3;

    /// <summary>
    /// Ячейки одной строки таблицы: разница базовых линий не больше (pt). Было 1,5; Москва 11.2024
    /// печатает очки и длинную фамилию на 1,6 выше остальной строки — строка рвалась надвое.
    /// </summary>
    private const double LineTolerance = 2.0;

    public static IReadOnlyList<SplashPage> Read(byte[] pdf)
    {
        if (pdf.Length < 4 || pdf[0] != '%' || pdf[1] != 'P' || pdf[2] != 'D' || pdf[3] != 'F')
            throw new InvalidOperationException("Файл не PDF.");

        using var doc = PdfDocument.Open(pdf);
        var pages = new List<IReadOnlyList<SplashGlyph>>();
        foreach (var page in doc.GetPages())
        {
            var glyphs = new List<SplashGlyph>(page.Letters.Count);
            foreach (var l in page.Letters)
            {
                glyphs.Add(new SplashGlyph(
                    l.StartBaseLine.X, l.EndBaseLine.X, l.StartBaseLine.Y, l.Value,
                    (l.FontName ?? string.Empty).Contains("Bold", StringComparison.OrdinalIgnoreCase),
                    l.PointSize));
            }
            pages.Add(glyphs);
        }
        return Build(pages);
    }

    /// <summary>Буквы страниц (в порядке печати) → страницы из ячеек.</summary>
    internal static IReadOnlyList<SplashPage> Build(IReadOnlyList<IReadOnlyList<SplashGlyph>> pages)
    {
        var runsByPage = pages.Select(Runs).ToList();

        // Колонки файла: X, с которых куски начинаются «с чистого листа» — первыми в строке или
        // после зазора больше кернинга.
        var counts = new Dictionary<int, int>();
        foreach (var run in runsByPage.SelectMany(r => r))
        {
            if (!run.Fresh) continue;
            var key = ColumnKey(run.X);
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }
        var columnStarts = counts.Where(kv => kv.Value >= ColumnStartMinCount).Select(kv => kv.Key).ToHashSet();

        // Ячейки ещё в порядке печати — после раскладки по строкам колонку-абзац уже не узнать.
        var cellsByPage = runsByPage.Select(runs => Cells(runs, columnStarts)).ToList();
        var notes = SplashFlowedColumns.Repair(cellsByPage).ToLookup(n => n.Page);

        return cellsByPage
            .Select((cells, p) => new SplashPage(p + 1, Lines(cells)) { Notes = notes[p + 1].ToList() })
            .ToList();
    }

    private static int ColumnKey(double x) => (int)Math.Round(x * 10);

    private sealed class Run
    {
        public double X;
        public double EndX;
        public double Y;
        public bool Bold;
        public double Size;
        public readonly StringBuilder Text = new();

        /// <summary>Расстояние от конца предыдущего куска той же строки; NaN — кусок первый в строке.</summary>
        public double Gap = double.NaN;

        public bool Fresh => double.IsNaN(Gap) || Math.Abs(Gap) > KerningGap;
    }

    private static List<Run> Runs(IReadOnlyList<SplashGlyph> glyphs)
    {
        var runs = new List<Run>();
        Run? cur = null;
        foreach (var g in glyphs)
        {
            var sameLine = cur is not null && Math.Abs(g.Y - cur.Y) < SameBaseline;
            if (cur is not null && sameLine && g.Bold == cur.Bold && Math.Abs(g.Size - cur.Size) < 0.05
                && Math.Abs(g.X - cur.EndX) < LetterGap)
            {
                cur.Text.Append(g.Text);
                cur.EndX = g.EndX;
                continue;
            }

            var next = new Run { X = g.X, EndX = g.EndX, Y = g.Y, Bold = g.Bold, Size = g.Size };
            if (sameLine) next.Gap = g.X - cur!.EndX;
            next.Text.Append(g.Text);
            runs.Add(next);
            cur = next;
        }
        return runs;
    }

    private static List<(double Y, SplashCell Cell)> Cells(List<Run> runs, HashSet<int> columnStarts)
    {
        var cells = new List<(double Y, double X, bool Bold, StringBuilder Text)>();
        Run? prev = null;
        foreach (var run in runs)
        {
            var glue = prev is not null && !run.Fresh && run.Bold == prev.Bold
                       && Math.Abs(run.Size - prev.Size) < 0.05 && !columnStarts.Contains(ColumnKey(run.X));
            if (glue)
                cells[^1].Text.Append(run.Text);
            else
                cells.Add((run.Y, run.X, run.Bold, new StringBuilder().Append(run.Text)));
            prev = run;
        }

        return cells
            .Select(c => (c.Y, Cell: new SplashCell(c.X, c.Text.ToString().Trim(), c.Bold)))
            .Where(c => c.Cell.Text.Length > 0)
            .ToList();
    }

    private static List<SplashLine> Lines(List<(double Y, SplashCell Cell)> cells)
    {
        var lines = new List<(double Y, List<SplashCell> Cells)>();
        foreach (var (y, cell) in cells.OrderByDescending(c => c.Y))
        {
            if (lines.Count > 0 && Math.Abs(lines[^1].Y - y) <= LineTolerance)
                lines[^1].Cells.Add(cell);
            else
                lines.Add((y, [cell]));
        }
        return lines
            .Select(l => new SplashLine(l.Y, l.Cells.OrderBy(c => c.X).ToList()))
            .ToList();
    }

    /// <summary>Несколько пробелов подряд → один; края обрезаны.</summary>
    internal static string Squeeze(string s)
    {
        var sb = new StringBuilder(s.Length);
        var space = false;
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch) || ch == '\u00A0') { space = sb.Length > 0; continue; }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(ch);
        }
        return sb.ToString();
    }
}
