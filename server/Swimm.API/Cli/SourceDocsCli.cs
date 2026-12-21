using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Cli;

/// <summary>
/// Документы внешних источников руками (задача <c>source-docs</c>, docs/plans/data-sources-plan.md §5);
/// вызов — <see cref="CliCommands"/>. Работает и при <c>SourceDocsEnabled=false</c> (ручной запуск — явная воля).
/// </summary>
internal static class SourceDocsCli
{
    // Один прогон: список источника в журнал + скачивание ждущих протоколов (не больше SourceDocsPerRun).
    //   dotnet run -- --source-docs-run [--dry-run] [--retry-import]
    // --retry-import: снять отметку «не внесён» с протоколов и попробовать внос снова (после правки читалки).
    //   Внос идёт только при настройке SourceDocsImportEnabled.
    // --dry-run: один запрос списка, в базу и в папку не пишем, файлы не качаем — печатаем «что скачала бы».
    // Без Azure: SourceDocs__LocalFolder=<папка> — файлы лягут на диск.
    internal static async Task RunAsync(WebApplication app, string[] args)
    {
        var dryRun = args.Contains("--dry-run");
        using var scope = app.Services.CreateScope();
        var startedAt = DateTime.UtcNow;
        var report = await scope.ServiceProvider.GetRequiredService<ISourceDocsService>().RunAsync(dryRun, CancellationToken.None, retryFailedImports: args.Contains("--retry-import"));
        foreach (var line in report.Lines) Console.WriteLine(line);
        var summary = JobRunSummaries.SourceDocs(report);
        Console.WriteLine(summary + (dryRun ? " (пробный прогон — ничего не записано)" : ""));

        // В историю /Admin/Jobs — как прогон «cli»; расписание он не сдвигает (журнал Sys_JobRuns не трогаем).
        if (!dryRun)
            await scope.ServiceProvider.GetRequiredService<IJobRunStore>().AppendLogAsync(
                new JobRunRecord(JobNames.SourceDocs, JobTriggers.Cli, startedAt, DateTime.UtcNow, Success: true, summary, null, null),
                CancellationToken.None);
    }
}
