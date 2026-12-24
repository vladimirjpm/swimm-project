using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Swimm.Parsing.Helpers;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Swimm.Parsing.Parsers.IsrOrg;

/// <summary>Пловец из PDF промежуточных личной дисциплины: итог, год и отрезки.</summary>
/// <param name="Time">Итог как в протоколе («01:06.36»).</param>
/// <param name="Laps">Время каждого отрезка от старта к финишу («31.52», «34.84»).</param>
/// <param name="Heat">Заплыв из строки пловца (колонка «מקצה»); не прочитался — null.</param>
/// <param name="Lane">Дорожка из строки пловца (колонка «מסלול»); не прочиталась — null.</param>
/// <param name="Event">Заголовок события в порядке чтения («100 חופשי - בנות 14») — той же формы, что
/// поле <c>event</c> у <see cref="IsrOrgCompetitionParser"/>; заголовок не найден — null.</param>
public sealed record SplitSwim(string Time, int BirthYear, IReadOnlyList<string> Laps,
    int? Heat = null, int? Lane = null, string? Event = null);

/// <summary>
/// Разбор PDF «זמני ביניים» ЛИЧНОЙ дисциплины loglig (тот же экспорт, что у эстафет —
/// <see cref="LogligRelaySplitParser"/>; docs/relays.md, «Промежуточные эстафет»).
///
/// Вёрстка (живой файл 13805 / 73036 и 73034): строка пловца (очки, реакция, итог в колонке
/// «תוצאה», клуб, год, имя, дорожка/заплыв/место), под ней две строки времён по колонкам
/// дистанций — шапка «'מ 200 · 'מ 150 · 'מ 100 · 'מ 50»:
/// первая — НАРАСТАЮЩЕЕ время на отметке, вторая — время ОТРЕЗКА (у первых 50 м отрезок и
/// есть нарастающее, поэтому во второй строке этой колонки нет). Колонка времени
/// определяется по ближайшему числу шапки, а не по порядку слов.
///
/// Отрезки считаем РАЗНОСТЬЮ нарастающих, а не берём из строки отрезков: так было до
/// 07.10.2026, и на 6595 (loglig 11586) это теряло пловцов дважды:
/// - у 800 м отметок 16, и шапка печатается В ДВЕ СТРОКИ («50…550» и «600…800») — полосы.
///   Времена второй полосы стоят под теми же X, что первой, а отрезок первой колонки
///   полосы (600 м) не печатается вовсе, как у 50 м. Полоса строки определяется так: строка
///   нарастающих — та, где есть время в ПЕРВОЙ колонке следующей полосы; строка отрезков её не
///   имеет никогда;
/// - время бывает с одной цифрой после точки («00:40.0», «05:24.0») — оно не читалось, сумма
///   не сходилась, и пловец пропадал целиком (по 1–9 в дисциплине).
/// Нарастающие обязаны расти, последнее — совпасть с итогом (±0.02 на округление протокола);
/// иначе пловец пропускается: лучше без промежуточных, чем с чужими.
///
/// Событие, заплыв и дорожка (24.12.2026): по «время + год» на общем PDF чемпионата 16923 под один
/// ключ попадали разные пловцы-ровесники. Заголовок события — строка под словом «תוצאות» (16923), а
/// у мастерсов — в одной строке с ним («100 פרפר - ז - תוצאות», отдаётся без этого слова; возрастная
/// группа печатается отдельной строкой и в заголовок не входит). На страницах-продолжениях заголовка
/// нет, поэтому он действует до следующего, в том числе через страницу.
/// Дорожка и заплыв — числа под шапками «מסלול» и «מקצה». Базовая линия у них местами чуть выше
/// или ниже итога и попадает в соседнюю «строку», поэтому ищутся по расстоянию, а не по строке.
/// </summary>
public static class LogligIndividualSplitParser
{
    private static readonly Regex TimeRx = new(@"^\d{1,2}:\d{2}\.\d{1,2}$", RegexOptions.Compiled);
    private static readonly Regex YearRx = new(@"^(19|20)\d{2}$", RegexOptions.Compiled);
    private static readonly Regex DistRx = new(@"^\d{2,4}$", RegexOptions.Compiled);

    /// <summary>
    /// Колонка итога («תוצאה», x≈156) — левее всех отметок дистанций. Граница нужна только в
    /// строке пловца: отметки стоят в СВОИХ строках (без года), и у 400 м колонки 400/350
    /// уходят левее 250 — там берутся все времена строки.
    /// </summary>
    private const double ResultColumnMaxX = 175;

    /// <summary>Слова шапок — в том виде, в каком их отдаёт PDF (буквы в визуальном порядке).</summary>
    /// <param name="Results">«תוצאות» — у заголовка события.</param>
    /// <param name="Lane">«מסלול».</param>
    /// <param name="Heat">«מקצה».</param>
    internal sealed record HeaderWords(string Results = "תואצות", string Lane = "לולסמ", string Heat = "הצקמ");

    public static List<SplitSwim> Parse(Stream pdf) => Parse(pdf, new HeaderWords());

    /// <summary>Шапки параметром — чтобы тест прогнал живой файл так, будто их нет.</summary>
    internal static List<SplitSwim> Parse(Stream pdf, HeaderWords header)
    {
        using var doc = PdfDocument.Open(pdf);
        var swims = new List<SplitSwim>();
        // Полосы шапки: у 800/1500 м отметки не влезают в строку и переносятся на следующую.
        var bands = new List<List<(int Dist, double X)>>();
        // Живут между страницами: продолжение события печатается без заголовка и шапки колонок.
        string? eventTitle = null;
        double? laneX = null, heatX = null;

        foreach (var page in doc.GetPages())
        {
            var words = page.GetWords().ToList();
            laneX = ColumnCenter(words, header.Lane) ?? laneX;
            heatX = ColumnCenter(words, header.Heat) ?? heatX;

            var rows = words
                .GroupBy(w => Math.Round(w.BoundingBox.Bottom / 2.0))
                .OrderByDescending(g => g.Key)
                .Select(g => g.OrderBy(w => w.BoundingBox.Left).ToList())
                .ToList();

            // Шапка колонок: строки пар «'מ» + число. На странице своя (или повтор прежней).
            var headers = rows
                .Where(r => r.Any(w => w.Text == "'מ") && r.Any(w => DistRx.IsMatch(w.Text))
                            && !r.Any(w => TimeRx.IsMatch(w.Text)))
                .Select(r => r.Where(w => DistRx.IsMatch(w.Text))
                    .Select(w => (Dist: int.Parse(w.Text, CultureInfo.InvariantCulture), X: (double)w.BoundingBox.Left))
                    .OrderBy(c => c.Dist).ToList())
                .ToList();
            if (headers.Count > 0)
                bands = headers.DistinctBy(b => b[0].Dist).OrderBy(b => b[0].Dist).ToList();

            var titles = EventTitles(rows, header.Results);

            if (bands.Sum(b => b.Count) < 2) // одна колонка (50 м) — отрезков нет
            {
                if (titles.Count > 0) eventTitle = titles[titles.Keys.Max()];
                continue;
            }

            (string Time, int Year, int? Heat, int? Lane, string? Event)? current = null;
            var cumulative = new Dictionary<int, string>();
            var band = -1;

            void Flush()
            {
                if (current is { } c && TryLaps(c.Time, cumulative, bands, out var laps))
                    swims.Add(new SplitSwim(c.Time, c.Year, laps, c.Heat, c.Lane, c.Event));
                cumulative = new Dictionary<int, string>();
                band = -1;
            }

            for (var i = 0; i < rows.Count; i++)
            {
                if (titles.TryGetValue(i, out var title))
                {
                    eventTitle = title;
                    continue;
                }

                var row = rows[i];
                var result = row.FirstOrDefault(w => TimeRx.IsMatch(w.Text) && w.BoundingBox.Left < ResultColumnMaxX);
                var year = row.FirstOrDefault(w => YearRx.IsMatch(w.Text));
                if (result != null && year != null)
                {
                    Flush();
                    current = (result.Text, int.Parse(year.Text, CultureInfo.InvariantCulture),
                        NumberUnder(words, heatX, result), NumberUnder(words, laneX, result), eventTitle);
                    continue;
                }

                var times = row.Where(w => TimeRx.IsMatch(w.Text)).ToList();
                if (current == null || times.Count == 0 || band + 1 >= bands.Count) continue;

                // Строка нарастающих следующей полосы — есть время в её ПЕРВОЙ колонке (отрезок
                // первой колонки не печатается никогда). Иначе это строка отрезков — пропускаем.
                var next = bands[band + 1];
                if (!times.Any(w => Nearest(next, w).Dist == next[0].Dist)) continue;

                band++;
                foreach (var w in times)
                    cumulative[Nearest(next, w).Dist] = w.Text;
            }
            Flush();
        }

        return swims;
    }

    /// <summary>Заголовки событий страницы: номер строки → текст в порядке чтения.</summary>
    private static Dictionary<int, string> EventTitles(List<List<Word>> rows, string resultsWord)
    {
        var titles = new Dictionary<int, string>();
        for (var i = 0; i < rows.Count; i++)
        {
            if (!rows[i].Any(w => w.Text == resultsWord)) continue;

            // «תוצאות» одно в строке — заголовок под ним; иначе заголовок — остаток той же строки.
            var at = rows[i].Count == 1 ? i + 1 : i;
            if (at >= rows.Count) continue;
            var text = HebrewTextHelper
                .NormalizeHebrewLine(string.Join(' ', rows[at].Where(w => w.Text != resultsWord).Select(w => w.Text)))
                .Trim(' ', '-');
            if (text.Length > 0) titles[at] = text;
        }
        return titles;
    }

    private static double Center(Word w) => (w.BoundingBox.Left + w.BoundingBox.Right) / 2;

    private static double? ColumnCenter(List<Word> words, string header) =>
        words.FirstOrDefault(w => w.Text == header) is { } w ? Center(w) : null;

    /// <summary>Число колонки <paramref name="columnX"/> на высоте строки пловца; нет или два — null.</summary>
    private static int? NumberUnder(List<Word> words, double? columnX, Word result)
    {
        if (columnX is not { } x) return null;
        var found = words.Where(w => Math.Abs(w.BoundingBox.Bottom - result.BoundingBox.Bottom) < 3
                                     && Math.Abs(Center(w) - x) < 12)
            .ToList();
        return found.Count == 1 && int.TryParse(found[0].Text, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
    }

    /// <summary>Время печатается левее своего числа в шапке (383 против 396): ближайшая колонка.</summary>
    private static (int Dist, double X) Nearest(List<(int Dist, double X)> columns, Word w) =>
        columns.OrderBy(c => Math.Abs(c.X - w.BoundingBox.Left)).First();

    private static bool TryLaps(string total, Dictionary<int, string> cumulative,
        List<List<(int Dist, double X)>> bands, out List<string> laps)
    {
        laps = new List<string>();
        long previous = 0;
        foreach (var (dist, _) in bands.SelectMany(b => b).OrderBy(c => c.Dist))
        {
            if (!cumulative.TryGetValue(dist, out var mark)) return false;
            var ms = ToMs(mark);
            if (ms <= previous) return false; // нарастающее обязано расти — иначе колонки разъехались
            laps.Add(FormatLap(ms - previous));
            previous = ms;
        }

        // Страховка: последняя отметка — это итог (±0.02 на округление протокола).
        return Math.Abs(previous - ToMs(total)) <= 20;
    }

    /// <summary>34 840 мс → «34.84», 68 680 → «1:08.68» — как у существующих time_split.</summary>
    private static string FormatLap(long ms)
    {
        var minutes = ms / 60000;
        var seconds = (ms % 60000) / 1000.0;
        return minutes > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00.00}", minutes, seconds)
            : seconds.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static long ToMs(string time)
    {
        double seconds = 0;
        foreach (var p in time.Split(':'))
            seconds = seconds * 60 + double.Parse(p, CultureInfo.InvariantCulture);
        return (long)Math.Round(seconds * 1000);
    }
}
