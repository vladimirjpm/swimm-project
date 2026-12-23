namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Колонки, напечатанные сплошным абзацем, а не ячейками.
///
/// Splash печатает таблицу построчно: место, фамилия, дата, команда, время — и так каждую строку. Но PDF
/// могли поправить руками в редакторе, и тогда колонка команд на странице — один текстовый блок: все её
/// строки идут в файле подряд, сверху вниз, с одного X. При такой правке слова перетекают между строками, и
/// пловец получает чужой кусок названия («СШ "А" г.Тестоград МАП»), а импорт заводит лишний клуб и
/// карточку-двойника. Пойман на Mad Wave Москва 2026 (5 страниц из 26 файлов, слова перетекли на двух).
///
/// Здесь — где такая колонка (по порядку печати и координатам) и какие названия в файле известны: всё, что
/// напечатано обычными ячейками. Сами слова расставляет <see cref="SplashWordFlow"/>.
/// </summary>
internal static class SplashFlowedColumns
{
    /// <summary>Столько строк подряд с одного X — уже абзац. В таблице, напечатанной построчно, подряд идут разные колонки.</summary>
    private const int MinLines = 3;

    /// <summary>Строки абзаца начинаются с одного X: разница не больше (pt).</summary>
    private const double SameX = 0.05;

    /// <summary>Шаг строк абзаца, pt: меньше — та же строка, больше — уже другой блок страницы.</summary>
    private const double MinStep = 5, MaxStep = 30;

    /// <summary>Чинит ячейки на месте. На входе страницы файла, ячейки — в порядке печати. Возвращает строки, которые проверить нечем.</summary>
    public static IReadOnlyList<SplashNote> Repair(IReadOnlyList<List<(double Y, SplashCell Cell)>> pages)
    {
        var columns = pages.SelectMany((cells, page) => Find(cells).Select(range => (Page: page, Range: range))).ToList();
        if (columns.Count == 0) return [];

        var known = KnownNames(pages, columns);
        var notes = new List<SplashNote>();
        foreach (var (page, (start, count)) in columns)
        {
            var cells = pages[page];
            var printed = cells.GetRange(start, count).Select(c => SplashPageReader.Squeeze(c.Cell.Text)).ToList();
            var restored = SplashWordFlow.Restore(printed, known);
            for (var i = 0; i < count; i++)
            {
                if (restored[i] != printed[i])
                    cells[start + i] = (cells[start + i].Y, cells[start + i].Cell with { Text = restored[i] });
                if (!known.Contains(restored[i]))
                    notes.Add(new SplashNote(page + 1, restored[i],
                        "колонка напечатана сплошным текстом, а такой строки больше нигде в файле нет — сверить с PDF"));
            }
        }
        return notes;
    }

    /// <summary>Абзацы страницы: первая ячейка и число строк.</summary>
    private static IEnumerable<(int Start, int Count)> Find(List<(double Y, SplashCell Cell)> cells)
    {
        for (var start = 0; start < cells.Count;)
        {
            var end = start + 1;
            while (end < cells.Count && IsNextLine(cells[end - 1], cells[end])) end++;
            if (end - start >= MinLines) yield return (start, end - start);
            start = end;
        }
    }

    private static bool IsNextLine((double Y, SplashCell Cell) line, (double Y, SplashCell Cell) next) =>
        Math.Abs(next.Cell.X - line.Cell.X) <= SameX && line.Y - next.Y is >= MinStep and <= MaxStep;

    /// <summary>Тексты всех ячеек вне абзацев: их Splash напечатал сам, целиком.</summary>
    private static HashSet<string> KnownNames(
        IReadOnlyList<List<(double Y, SplashCell Cell)>> pages, List<(int Page, (int Start, int Count) Range)> columns)
    {
        var flowed = columns
            .SelectMany(c => Enumerable.Range(c.Range.Start, c.Range.Count).Select(i => (c.Page, Index: i)))
            .ToHashSet();
        return pages
            .SelectMany((cells, page) => cells.Where((_, i) => !flowed.Contains((page, i))))
            .Select(c => SplashPageReader.Squeeze(c.Cell.Text))
            .ToHashSet(StringComparer.Ordinal);
    }
}
