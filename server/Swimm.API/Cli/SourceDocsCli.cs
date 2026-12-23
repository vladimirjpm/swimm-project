using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Cli;

/// <summary>
/// Документы внешних источников руками (задача <c>source-docs</c>, docs/plans/data-sources-plan.md §5);
/// вызов — <see cref="CliCommands"/>. Работает и при <c>SourceDocsEnabled=false</c> (ручной запуск — явная воля).
/// </summary>
internal static class SourceDocsCli
{
    // Полные даты рождения из уже внесённых протоколов → Swimmers.FullBirthDate (Р147):
    //   dotnet run -- --fill-birth-dates [--apply]     без --apply — пробный прогон, в базу не пишем
    // Самих дат не печатаем — только числа и номера карточек.
    internal static async Task FillBirthDatesAsync(WebApplication app, string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var apply = args.Contains("--apply");
        using var scope = app.Services.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<IBirthDateBackfillService>().RunAsync(apply);
        foreach (var line in report.Protocols) Console.WriteLine(line);
        Console.WriteLine($"{(apply ? "Записано" : "Записалось бы")}: {report.Filled}; уже стояла: {report.AlreadySet}");
        Console.WriteLine($"Разные даты на одной карточке: {report.Mixed.Count}");
        foreach (var line in report.Mixed) Console.WriteLine($"  {line}");
        Console.WriteLine($"В карточке уже другая дата: {report.Conflicting.Count} {string.Join(", ", report.Conflicting.Select(id => "#" + id))}");
        Console.WriteLine($"Одно имя и одна дата на нескольких карточках: {report.SamePerson.Count}");
        foreach (var line in report.SamePerson) Console.WriteLine($"  {line}");
    }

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
        await using var claim = await JobClaim.TakeAsync(scope.ServiceProvider, JobNames.SourceDocs, dryRun);
        if (claim is null) return;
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

    // Календарь источника (задача source-calendar): один запрос, новые старты и переносы дат в журнал.
    //   dotnet run -- --source-calendar-run [--dry-run]
    internal static async Task RunCalendarAsync(WebApplication app, string[] args)
    {
        var dryRun = args.Contains("--dry-run");
        using var scope = app.Services.CreateScope();
        await using var claim = await JobClaim.TakeAsync(scope.ServiceProvider, JobNames.SourceCalendar, dryRun);
        if (claim is null) return;
        var startedAt = DateTime.UtcNow;
        var report = await scope.ServiceProvider.GetRequiredService<ISourceCalendarService>().RunAsync(dryRun, CancellationToken.None);
        foreach (var line in report.Lines) Console.WriteLine(line);
        var summary = JobRunSummaries.SourceCalendar(report);
        Console.WriteLine(summary + (dryRun ? " (пробный прогон — ничего не записано)" : ""));
        if (!dryRun)
            await scope.ServiceProvider.GetRequiredService<IJobRunStore>().AppendLogAsync(
                new JobRunRecord(JobNames.SourceCalendar, JobTriggers.Cli, startedAt, DateTime.UtcNow, Success: true, summary, null, null),
                CancellationToken.None);
    }

    /// <summary>
    /// Заявка на задачу (замок П1) на время ручного прогона: расписание на проде ту же задачу не начнёт, а
    /// если она уже идёт — ручной прогон не стартует. Пробному прогону заявка не нужна.
    /// </summary>
    private sealed class JobClaim(IJobRunStore? store, string name, string owner) : IAsyncDisposable
    {
        public static async Task<JobClaim?> TakeAsync(IServiceProvider sp, string name, bool dryRun)
        {
            var owner = BackgroundServices.JobClaimOwner.Of(sp.GetRequiredService<IHostEnvironment>());
            if (dryRun) return new JobClaim(null, name, owner);
            var store = sp.GetRequiredService<IJobRunStore>();
            var claim = await store.TryClaimAsync(name, owner, JobSchedule.ClaimStaleAfter, CancellationToken.None);
            if (claim.Taken) return new JobClaim(store, name, owner);
            Console.WriteLine($"Задача {name} уже идёт: {claim.HeldBy ?? "другой процесс"} с {claim.HeldSince:u}. Повтори позже.");
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            if (store is not null) await store.ReleaseClaimAsync(name, owner, CancellationToken.None);
        }
    }
}
