using System.Globalization;
using System.Text;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>Один файл в отчёте сверки: либо разобран (<see cref="Report"/>), либо упал (<see cref="Error"/>).</summary>
public sealed record SplashFileReport(string Name, SplashMeetReport? Report, string? Error);

/// <summary>
/// Отчёт сверки текстом (Markdown): сводная таблица по файлам и по разделу на файл — счётчики,
/// непонятые строки, замечания парсера по причинам, расхождения самопроверок с примерами.
/// ⚠ В отчёте по настоящим протоколам — фамилии детей: в репозиторий его не класть.
/// </summary>
public static class SplashReportWriter
{
    public static string Write(IReadOnlyList<SplashFileReport> files, int examples = 10)
    {
        var sb = new StringBuilder();
        var ok = files.Where(f => f.Report is not null).Select(f => f.Report!).ToList();

        sb.AppendLine("# Сверка итоговых протоколов Splash Meet Manager");
        sb.AppendLine();
        sb.AppendLine(Inv($"Файлов: {files.Count}, не прочитано: {files.Count - ok.Count}, непонятых строк: {ok.Sum(r => r.Unparsed.Count)}, замечаний парсера: {ok.Sum(r => r.Warnings.Count)}, расхождений самопроверок: {ok.Sum(r => r.Findings.Count)}."));
        sb.AppendLine();
        sb.AppendLine("| Файл | Стр. | Дистанций | Личных | Эстафет | Отсечек | В делёжах | РС | DSQ | DNS | EXH | Непонятых | Замечаний | Расхождений |");
        sb.AppendLine("|---|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|--:|");
        foreach (var f in files)
        {
            if (f.Report is { } r) sb.AppendLine(Row(f.Name, r.PageCount, r.Events, r.Results, r.Relays, r.Splits, r.SharedPlaceRows, r.SeriesRecords,
                r.StatusCount("DSQ"), r.StatusCount("DNS"), r.StatusCount("EXH"), r.Unparsed.Count, r.Warnings.Count, r.Findings.Count));
            else sb.AppendLine($"| {Cell(f.Name)} | **не прочитан** | | | | | | | | | | | | |");
        }
        if (files.Count > 1)
            sb.AppendLine(Row("**Итого**", ok.Sum(r => r.PageCount), ok.Sum(r => r.Events), ok.Sum(r => r.Results), ok.Sum(r => r.Relays), ok.Sum(r => r.Splits),
                ok.Sum(r => r.SharedPlaceRows), ok.Sum(r => r.SeriesRecords), ok.Sum(r => r.StatusCount("DSQ")), ok.Sum(r => r.StatusCount("DNS")),
                ok.Sum(r => r.StatusCount("EXH")), ok.Sum(r => r.Unparsed.Count), ok.Sum(r => r.Warnings.Count), ok.Sum(r => r.Findings.Count)));

        foreach (var f in files)
        {
            sb.AppendLine();
            sb.AppendLine($"## {f.Name}");
            sb.AppendLine();
            if (f.Report is not { } r)
            {
                sb.AppendLine($"**Не прочитан:** {f.Error}");
                continue;
            }

            sb.AppendLine(Inv($"Splash {r.SplashVersion ?? "?"}, бассейн {(r.PoolLengthMeters is int m ? m + " м" : "?")}, страниц {r.PageCount}. {r.PlaceAndDates}"));
            sb.AppendLine();
            var other = r.Statuses.Where(s => s.Key is not ("DSQ" or "DNS" or "EXH")).Select(s => Inv($", {s.Key} {s.Value}"));
            sb.AppendLine(Inv($"Дистанций {r.Events}, личных результатов {r.Results}, эстафет {r.Relays}, отсечек {r.Splits}, строк в делёжах {r.SharedPlaceRows}, отметок рекорда {r.SeriesRecords}, DSQ {r.StatusCount("DSQ")}, DNS {r.StatusCount("DNS")}, EXH {r.StatusCount("EXH")}{string.Concat(other)}."));
            sb.AppendLine();

            sb.AppendLine(Inv($"**Непонятых строк: {r.Unparsed.Count}**"));
            foreach (var u in r.Unparsed)   // все, без обрезки: цель — ноль или каждая объяснена
                sb.AppendLine(Inv($"- стр. {u.Page}: `{u.Text}` — {u.Reason}"));
            sb.AppendLine();

            sb.AppendLine(Inv($"**Замечаний парсера: {r.Warnings.Count}**"));
            foreach (var g in r.Warnings.GroupBy(w => ReasonKind(w.Reason)))
            {
                sb.AppendLine(Inv($"- {g.Count()} × {g.Key}"));
                foreach (var w in g.Take(examples))
                    sb.AppendLine(Inv($"  - стр. {w.Page}: `{w.Text}` — {w.Reason}"));
                if (g.Count() > examples) sb.AppendLine(Inv($"  - … ещё {g.Count() - examples}"));
            }
            sb.AppendLine();

            sb.AppendLine(Inv($"**Расхождений самопроверок: {r.Findings.Count}**"));
            foreach (var g in r.Findings.GroupBy(x => x.Check))
            {
                sb.AppendLine(Inv($"- {g.Count()} × {SplashMeetCheck.Title(g.Key)}"));
                foreach (var x in g.Take(examples))
                    sb.AppendLine(Inv($"  - стр. {x.Page}{(x.EventNumber is int n ? $", дистанция {n}" : "")}: `{x.Row}` — {x.Message}"));
                if (g.Count() > examples) sb.AppendLine(Inv($"  - … ещё {g.Count() - examples}"));
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Вид замечания без подробностей строки: «место без номера при другом времени, чем строкой выше
    /// (35.08 / 35.09)» и «в хвосте строки — «X»» сводятся к общей части, чтобы считать одинаковые.
    /// </summary>
    public static string ReasonKind(string reason)
    {
        var cut = reason.IndexOfAny(['(', '«']);
        return (cut > 0 ? reason[..cut] : reason).TrimEnd(' ', '—', ',');
    }

    private static string Row(string name, params int[] numbers) =>
        $"| {Cell(name)} | {string.Join(" | ", numbers.Select(n => n.ToString(CultureInfo.InvariantCulture)))} |";

    private static string Cell(string s) => s.Replace("|", "\\|");

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
