using System.Diagnostics;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Services;

/// <summary>
/// Ночь :2053, служба <see cref="JobNames.LogligRowsNight"/> (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §7).
/// Тонкая: постановка в очередь (без сети, идёт всегда) → если ночь не идёт (уровень 1, :2053 выключен фону, «закрыт
/// до») — итог «поставлено N, ночь не идёт» → иначе шаги (<see cref="ILogligNightStep"/>) в порядке таблицы «вид ×
/// уровень»: остаток вида (<see cref="ILoglig2053Budget.RoomAsync"/>) → шаг под пометкой цели и наблюдением отказа.
/// Первый отказ потолка или 429 обрывает ночь: остальным шагам — «не дошли». Каждый шаг — в своём скоупе (свой
/// DbContext, актор аудита <see cref="LogligRowsNightRules.ActorName"/>).
/// </summary>
public sealed class LogligRowsNightRunner(
    IServiceScopeFactory scopes, ILoglig2053Budget budget, IOutboundPaceStatus pace, ILogger<LogligRowsNightRunner> logger)
    : ILogligRowsNightRunner
{
    /// <summary>Бюджет ночи по времени; тесты подставляют свой.</summary>
    internal TimeSpan RunBudget { get; init; } = LogligRowsNightRules.RunBudget;

    /// <summary>Часы; тесты подставляют свои.</summary>
    internal Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

    public async Task<LogligNightEnqueueReport> EnqueueAsync(CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ILogligNightQueue>().EnqueueAsync(UtcNow(), ct);
    }

    public async Task<LogligNightReport> RunAsync(CancellationToken ct = default, bool dryRun = false)
    {
        var queue = dryRun ? new LogligNightEnqueueReport(0, 0, 0, 0) : await EnqueueAsync(ct);

        string? notRunning;
        Loglig2053Table table;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            notRunning = LogligNightRules.NotRunning(LogligLevels.Current(settings), OutboundPaceRules.Loglig2053Allowed(settings),
                BlockedUntil(), OutboundPaceRules.Loglig2053SkippedText(settings));
            table = Loglig2053Table.From(settings);
        }
        if (notRunning is not null)
        {
            var idle = new LogligNightReport(queue, notRunning, 0, [], null, await LiveAsync(ct));
            logger.LogInformation("loglig-rows-night: {Summary}", LogligNightRules.Summary(idle));
            return idle;
        }

        var clock = Stopwatch.StartNew();
        var steps = new List<LogligNightStepReport>();
        int requests = 0;
        string? stopped = null;
        foreach (var row in table.Ordered().Where(r => LogligNightRules.Rows.Contains(r.Key)).Select(r => r.Key))
        {
            var (report, stop) = await StepAsync(row, stopped, clock, dryRun, ct);
            steps.Add(report);
            requests += report.Requests;
            stopped ??= stop;
        }

        var result = new LogligNightReport(queue, null, requests, steps, stopped, await LiveAsync(ct));
        logger.LogInformation("loglig-rows-night{Dry}: {Summary}", dryRun ? " (dry-run)" : "", LogligNightRules.Summary(result));
        return result;
    }

    /// <summary>Один шаг ночи; вторым — причина обрыва ночи, если шаг её встретил.</summary>
    private async Task<(LogligNightStepReport, string?)> StepAsync(
        string row, string? stopped, Stopwatch clock, bool dryRun, CancellationToken ct)
    {
        if (stopped is not null) return (LogligNightRules.NotReached(row, "ночь оборвана отказом :2053"), null);
        if (clock.Elapsed > RunBudget) return (LogligNightRules.NotReached(row, "кончилось время ночи"), null);

        await using var scope = Scope(out var sp);
        if (LogligNightRules.OffBy(row, sp.GetRequiredService<ISettingsService>()) is { } key)
            return (LogligNightRules.NotReached(row, $"выключено ({key})"), null);

        var room = await budget.RoomAsync(row, ct);
        var min = LogligNightRules.MinRoom(row);
        if (room < min)
            return (LogligNightRules.NotReached(row, room == 0 ? "остаток 0 / число вида 0" : $"остаток {room}, нужно от {min}"), null);
        if (dryRun) return (new LogligNightStepReport(row, 0, $"{LogligNightRules.Label(row)}: пошёл бы, остаток {room}", Ran: false), null);

        var step = sp.GetServices<ILogligNightStep>().FirstOrDefault(s => s.Row == row);
        if (step is null) return (LogligNightRules.NotReached(row, "шага нет"), null);

        using var purpose = Loglig2053Purpose.Begin(row);
        using var watch = Loglig2053Stop.Watch();
        try
        {
            var report = await step.RunAsync(room, ct);
            // Счёт запросов — по обработчику очереди: шаг может не знать о части своих (программа, зачёт у шкалы).
            report = report with { Requests = Math.Max(report.Requests, Loglig2053Stop.Sent) };
            var stop = Loglig2053Stop.Reason ?? (report.Stopped ? report.Text : null);
            return (report, stop);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "loglig-rows-night: шаг {Row} сорвался", row);
            return (new LogligNightStepReport(row, Loglig2053Stop.Sent, $"{LogligNightRules.Label(row)}: сбой — {ex.Message}"),
                Loglig2053Stop.Reason);
        }
    }

    private DateTime? BlockedUntil() =>
        pace.BlockedHosts.TryGetValue(LogligNightRules.BlockKey, out var until) && until > UtcNow() ? until : null;

    private async Task<int> LiveAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ILogligNightQueue>().CountsAsync(ct)).Live;
    }

    private AsyncServiceScope Scope(out IServiceProvider sp)
    {
        var scope = scopes.CreateAsyncScope();
        sp = scope.ServiceProvider;
        if (sp.GetService<ICurrentActor>() is HttpCurrentActor a) a.BackgroundName = LogligRowsNightRules.ActorName;
        return scope;
    }
}
