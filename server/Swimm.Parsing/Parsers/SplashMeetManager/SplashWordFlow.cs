namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Возвращает на место слова, перетёкшие в конец соседней строки (только текст, без координат).
///
/// Дано: строки абзаца, где каждая должна быть одним названием, а на деле хвост строки бывает началом
/// следующего названия: «ООО "А" г.Тестоград МКСШОР» / «"Б" г.Тестоград». Перенос слова принимаем, только
/// если ОБЕ затронутые строки стали известными названиями; иначе строка остаётся как напечатана.
/// Из подходящих раскладок берём ту, где известных названий больше, а перенесённых слов меньше.
/// </summary>
internal static class SplashWordFlow
{
    /// <summary>Лучшая раскладка строк 0..i: сколько названий известно, сколько слов перенесено и сами строки.</summary>
    private sealed record Layout(int Known, int Moved, string Text, Layout? Previous);

    public static IReadOnlyList<string> Restore(IReadOnlyList<string> lines, IReadOnlySet<string> knownNames)
    {
        // Ключ — сколько последних слов строки отдано следующей.
        var layouts = new Dictionary<int, Layout?> { [0] = null };
        string[] previousWords = [];

        for (var i = 0; i < lines.Count; i++)
        {
            var words = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var maxGiven = i == lines.Count - 1 ? 0 : Math.Max(0, words.Length - 1);
            var next = new Dictionary<int, Layout?>();

            foreach (var (taken, previous) in layouts)
            {
                for (var given = 0; given <= maxGiven; given++)
                {
                    var text = string.Join(' ', previousWords.TakeLast(taken).Concat(words.SkipLast(given)));
                    var known = knownNames.Contains(text);
                    if (!known && taken + given > 0) continue;

                    var layout = new Layout((previous?.Known ?? 0) + (known ? 1 : 0), (previous?.Moved ?? 0) + given, text, previous);
                    if (IsBetter(layout, next.GetValueOrDefault(given))) next[given] = layout;
                }
            }
            layouts = next;
            previousWords = words;
        }

        // Раскладка «ничего не переносить» допустима всегда, поэтому ключ 0 есть после каждой строки.
        var result = new List<string>(lines.Count);
        for (var layout = layouts[0]; layout is not null; layout = layout.Previous) result.Add(layout.Text);
        result.Reverse();
        return result;
    }

    private static bool IsBetter(Layout candidate, Layout? current) =>
        current is null || candidate.Known > current.Known
        || (candidate.Known == current.Known && candidate.Moved < current.Moved);
}
