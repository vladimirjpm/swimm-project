using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Cli;

/// <summary>
/// Ночная очередь :2053 из консоли (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §8):
///   dotnet run -- --loglig-night --dry-run     — что в очереди и что сделала бы ночь при нынешнем остатке; ни сети, ни записи
///   dotnet run -- --loglig-night-enqueue       — только постановка в очередь (база, без сети)
/// Боевой ночи из консоли нет: её ведёт служба loglig-rows-night в окне 01–06.
/// </summary>
internal static class LogligNightCli
{
    internal static async Task EnqueueAsync(WebApplication app, string[] args)
    {
        using var scope = app.Services.CreateScope();
        var r = await scope.ServiceProvider.GetRequiredService<ILogligRowsNightRunner>().EnqueueAsync();
        Console.WriteLine($"Ночная очередь :2053 — постановка: новых {r.Added}, возвращено переимпортом {r.Reopened}, " +
                          $"удалено старых {r.Pruned}, дней без loglig-id {r.NoLoglig}.");
        await PrintQueueAsync(scope.ServiceProvider);
    }

    internal static async Task NightAsync(WebApplication app, string[] args)
    {
        if (!args.Contains("--dry-run"))
        {
            Console.WriteLine("Usage: dotnet run -- --loglig-night --dry-run | --loglig-night-enqueue " +
                              "(боевая ночь — только служба loglig-rows-night, 01–06 по Израилю).");
            return;
        }

        using var scope = app.Services.CreateScope();
        Console.WriteLine("Ночь :2053 — СУХОЙ ПРОГОН (ни сети, ни записи; постановку делает --loglig-night-enqueue).");
        await PrintQueueAsync(scope.ServiceProvider);
        // Глазами службы: выключатель «расписания» (Loglig2053JobsEnabled), а не ручной.
        LogligNightReport report;
        using (BackgroundJobScope.Begin(JobNames.LogligRowsNight))
            report = await scope.ServiceProvider.GetRequiredService<ILogligRowsNightRunner>().RunAsync(dryRun: true);
        if (report.NotRunning is { } why)
        {
            Console.WriteLine($"Ночь не пошла бы: {why}.");
            return;
        }
        Console.WriteLine("Шаги по порядку таблицы «вид × уровень»:");
        foreach (var step in report.Steps) Console.WriteLine($"  {step.Row,-12} {step.Text}");
    }

    private static async Task PrintQueueAsync(IServiceProvider sp)
    {
        var queue = sp.GetRequiredService<ILogligNightQueue>();
        var c = await queue.CountsAsync();
        Console.WriteLine($"В очереди {c.Live} (частично {c.Partial}), сдались {c.GaveUp}, сделано {c.Done}; страниц в планах " +
                          $"{c.PagesPlanned}, без плана {c.Unplanned}; кандидатов смены клуба {c.Candidates}, предложенных id " +
                          $"{c.Suggestions}; промежуточных дисциплин в планах {c.SplitsPlanned}, без плана {c.SplitsUnplanned}; к повторной сверке клуба {c.RepeatDue}; работа ≈ {LogligForecastRules.NightWork(c)} запросов.");
        foreach (var i in (await queue.ListAsync()).Where(i => LogligNightQueueRules.IsLive(i.State) || i.State == LogligNightQueueRules.GaveUp))
            Console.WriteLine($"  #{i.Id} {i.Kind,-11} {(i.DayId is int d ? $"день #{d}" : $"compID {i.OrgCompId}"),-14} {i.State,-8} " +
                              $"стр. {(i.PagesLeft?.ToString() ?? "—")}/{i.PagesTotal} ночей {i.Nights} — {i.CompetitionName}");
    }
}
