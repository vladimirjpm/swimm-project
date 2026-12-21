using System.Text;
using Swimm.Parsing.Parsers.SplashMeetManager;

namespace Swimm.API.Cli;

/// <summary>
/// Отчёт сверки итоговых протоколов Splash Meet Manager (docs/plans/swim4you-parser-plan.md, шаг 2);
/// вызов — <see cref="CliCommands"/>. Только чтение PDF с диска: в базу не ходит, ничего не импортирует.
/// </summary>
internal static class SplashReportCli
{
    // Отчёт по файлу или по папке (все *.pdf, с подпапками):
    //   dotnet run -- --splash-report <файл.pdf | папка> [--out <отчёт.md>] [--examples N]
    // Без --out — Markdown в консоль. --examples — сколько примеров печатать на вид замечания (по умолчанию 10).
    // ⚠ В отчёте по настоящим протоколам — фамилии и даты рождения детей: --out только во временную
    //   папку, в репозиторий отчёт не класть.
    internal static Task RunAsync(WebApplication app, string[] args)
    {
        var path = Value(args, "--splash-report");
        if (path is null || (!File.Exists(path) && !Directory.Exists(path)))
        {
            Console.Error.WriteLine("Использование: --splash-report <файл.pdf | папка> [--out <отчёт.md>] [--examples N]");
            if (path is not null) Console.Error.WriteLine($"Не найдено: {path}");
            Environment.ExitCode = 1;
            return Task.CompletedTask;
        }

        var isFolder = Directory.Exists(path);
        var pdfs = isFolder
            ? Directory.GetFiles(path, "*.pdf", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToArray()
            : [path];
        var examples = int.TryParse(Value(args, "--examples"), out var n) && n >= 0 ? n : 10;

        var files = new List<SplashFileReport>();
        foreach (var pdf in pdfs)
        {
            var name = isFolder ? Path.GetRelativePath(path, pdf).Replace('\\', '/') : Path.GetFileName(pdf);
            try
            {
                var meet = new SplashResultsParser().Parse(File.ReadAllBytes(pdf));
                files.Add(new SplashFileReport(name, SplashMeetCheck.Run(meet), null));
            }
            catch (Exception ex)
            {
                // Один битый или чужой файл не должен ронять отчёт по папке.
                files.Add(new SplashFileReport(name, null, $"{ex.GetType().Name}: {ex.Message}"));
            }
        }

        var text = SplashReportWriter.Write(files, examples);
        if (Value(args, "--out") is { } outFile)
        {
            File.WriteAllText(outFile, text, new UTF8Encoding(false));
            Console.WriteLine($"Отчёт: {Path.GetFullPath(outFile)}");
        }
        else
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine(text);
        }

        var reports = files.Where(f => f.Report is not null).Select(f => f.Report!).ToList();
        Console.WriteLine($"Файлов {files.Count}, не прочитано {files.Count - reports.Count}, непонятых строк {reports.Sum(r => r.Unparsed.Count)}, " +
            $"замечаний {reports.Sum(r => r.Warnings.Count)}, расхождений самопроверок {reports.Sum(r => r.Findings.Count)}.");
        return Task.CompletedTask;
    }

    private static string? Value(string[] args, string flag)
    {
        var i = Array.IndexOf(args, flag) + 1;
        return i > 0 && i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal) ? args[i] : null;
    }
}
