using System.Text;
using Microsoft.EntityFrameworkCore;
using Swimm.API.Security;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Parsing.Parsers.SplashMeetManager;

namespace Swimm.API.Cli;

/// <summary>
/// ПРОБНЫЙ импорт итогового протокола Splash Meet Manager в ЛОКАЛЬНУЮ базу
/// (docs/plans/swim4you-parser-plan.md, шаг 3); вызов — <see cref="CliCommands"/>.
/// Протокол переводится в JSON-контракт импорта (<see cref="SplashImportMapper"/>) и идёт через
/// обычный <see cref="IImportService"/>. В прод-базу команда не пишет: работает только там, где
/// разрешены dev-механизмы (<see cref="DevLocalGate"/> — Development и все строки на localhost).
/// </summary>
internal static class SplashImportCli
{
    //   dotnet run -- --splash-import <файл.pdf> --name "<название соревнования>" [--country RUS]
    //                 [--source-key swim4you --source-external <ключ>] [--dry-run] [--replace] [--json-out <файл.json>]
    // --source-key / --source-external: ключ источника и ключ соревнования в нём (журнал
    //   Sys_SourceCompetitions) — ложатся на соревнование, по ним видно, что протокол уже внесён.
    // --replace: перед импортом удалить соревнования с этим названием (все дни и их событие) —
    //   повтор пробы после правки переводчика. Импорт сам дубль не перезаписывает.
    // --dry-run: разбор и перевод без базы — печать дней, дистанций и замечаний переводчика.
    // --json-out: сохранить JSON, который ушёл бы в импорт (⚠ в нём фамилии детей — только во
    //   временную папку, не в репозиторий).
    // Название обязательно: шапка протокола — картинка, текста в ней нет.
    internal static async Task RunAsync(WebApplication app, string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var path = Value(args, "--splash-import");
        var name = Value(args, "--name");
        if (path is null || !File.Exists(path) || string.IsNullOrWhiteSpace(name))
        {
            Console.Error.WriteLine("Использование: --splash-import <файл.pdf> --name \"<название>\" [--country RUS] [--dry-run] [--replace] [--json-out <файл.json>]");
            if (path is not null && !File.Exists(path)) Console.Error.WriteLine($"Не найдено: {path}");
            Environment.ExitCode = 1;
            return;
        }

        var dryRun = args.Contains("--dry-run");
        if (!dryRun && DevLocalGate.WhyDisabled(app.Environment, app.Configuration) is { } why)
        {
            Console.Error.WriteLine($"Пробный импорт идёт только в локальную базу: {why}.");
            Environment.ExitCode = 1;
            return;
        }

        var meet = new SplashResultsParser().Parse(File.ReadAllBytes(path));
        var check = SplashMeetCheck.Run(meet);
        Console.WriteLine($"Разбор: дистанций {meet.Events.Count}, непонятых строк {meet.Unparsed.Count}, " +
            $"замечаний {meet.Warnings.Count}, расхождений самопроверок {check.Findings.Count}.");
        if (meet.Unparsed.Count > 0 || check.Findings.Count > 0)
        {
            Console.Error.WriteLine("Протокол разобран не чисто — сначала --splash-report, импорт не начат.");
            Environment.ExitCode = 1;
            return;
        }

        var file = SplashImportMapper.Map(meet, new SplashImportOptions(name.Trim(), Value(args, "--country") ?? "RUS",
            SourceKey: Value(args, "--source-key"), SourceExternalKey: Value(args, "--source-external")));
        var days = file.Rows.GroupBy(r => r.Date).OrderBy(g => DateOnly.ParseExact(g.Key, Swimm.Parsing.ParserConstants.DateFormat)).ToList();

        Console.WriteLine($"Перевод: строк {file.Rows.Count} (личных {file.Rows.Count(r => r.IsRelay != true)}, эстафет {file.Rows.Count(r => r.IsRelay == true)}), дней {days.Count}.");
        foreach (var day in days)
        {
            Console.WriteLine($"  {day.Key}: строк {day.Count()}, с местом {day.Count(r => r.Position is not null)}, " +
                $"DQ {day.Count(r => r.TimeFailNote == "DQ")}, DNS {day.Count(r => r.TimeFailNote == "DNS")}, с отсечками {day.Count(r => r.TimeSplit is not null)}");
            if (!dryRun) continue;
            foreach (var ev in day.GroupBy(r => (r.EventStyleName, r.EventStyleLen, r.EventStyleGender, r.AgeGroup, r.Round)))
                Console.WriteLine($"    {ev.Key.EventStyleLen,-5} {ev.Key.EventStyleName,-18} {ev.Key.EventStyleGender,-6} {ev.Key.AgeGroup,-8} {ev.Key.Round ?? "-",-6} строк {ev.Count()}");
        }
        foreach (var note in file.Notes) Console.WriteLine($"  ⚠ {note}");

        var json = file.ToJson();
        if (Value(args, "--json-out") is { } jsonOut)
        {
            await File.WriteAllTextAsync(jsonOut, json, new UTF8Encoding(false));
            Console.WriteLine($"JSON: {Path.GetFullPath(jsonOut)}");
        }
        if (dryRun)
        {
            Console.WriteLine("Пробный прогон — в базу ничего не записано.");
            return;
        }

        using var scope = app.Services.CreateScope();
        var importer = scope.ServiceProvider.GetRequiredService<IImportService>();
        if (args.Contains("--replace"))
        {
            var db = scope.ServiceProvider.GetRequiredService<Swimm.Infrastructure.Data.SwimmDbContext>();
            var old = await db.Competitions.AsNoTracking().Where(c => c.Name == name.Trim())
                .Select(c => new { c.Id, c.EventId }).ToListAsync();
            foreach (var eventId in old.Where(c => c.EventId is not null).Select(c => c.EventId!.Value).Distinct())
                await importer.DeleteCompetitionEventAsync(eventId);
            foreach (var c in old.Where(c => c.EventId is null))
                await importer.DeleteCompetitionAsync(c.Id);
            Console.WriteLine($"Удалено прежних дней с этим названием: {old.Count}.");
        }
        // Несколько дней — одно многодневное событие с названием соревнования.
        var options = days.Count > 1 ? new ImportEventOptions(EventId: null, NewEventName: name.Trim()) : null;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var result = await importer.ImportAsync(stream, Path.GetFileName(path), eventOptions: options);

        Console.WriteLine(result.Message);
        Console.WriteLine($"Строк {result.TotalRows}: создано {result.Created}, вставлено {result.Inserted}, обновлено {result.Updated}, " +
            $"пропущено {result.Skipped}, ошибок {result.Errors}.");
        foreach (var e in result.ErrorMessages.Take(30)) Console.WriteLine($"  ошибка: {e}");
        if (!string.IsNullOrWhiteSpace(result.Reconciliation))
            Console.WriteLine($"Сверка (расхождений {result.ReconciliationMismatches}): {result.Reconciliation}");
        if (!string.IsNullOrWhiteSpace(result.DataChecks))
            Console.WriteLine($"Проверки данных (ошибок {result.DataCheckErrors}, предупреждений {result.DataCheckWarnings}): {result.DataChecks}");
        foreach (var line in result.DiagnosticLog.Where(l => l.Contains('⚠')).Distinct().Take(40)) Console.WriteLine($"  {line}");
        if (result.Errors > 0) Environment.ExitCode = 1;
    }

    private static string? Value(string[] args, string flag)
    {
        var i = Array.IndexOf(args, flag) + 1;
        return i > 0 && i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal) ? args[i] : null;
    }
}
