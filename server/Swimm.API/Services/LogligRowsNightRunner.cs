using System.Diagnostics;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Services;

/// <summary>
/// Ночная служба <see cref="JobNames.LogligRowsNight"/> (решение Влада 08.12.2026): план — из базы
/// (<see cref="ILogligRowsNightService"/> + <see cref="LogligRowsNightRules.Plan"/>), затем по каждому
/// старту шаг игроков по строкам (Р122, привязка карточек Р132 в его конце) и пол с карточек loglig
/// (Р125, под своим тумблером). Те же сервисы, бюджеты и потолки, что у results-auto после импорта
/// (<see cref="ResultsAutoImporter"/>); каждый шаг — в своём скоупе (свой DbContext, свой актор аудита).
/// </summary>
public sealed class LogligRowsNightRunner(IServiceScopeFactory scopes, ILogger<LogligRowsNightRunner> logger)
    : ILogligRowsNightRunner
{
    /// <summary>Бюджет ночи; тесты подставляют свой.</summary>
    internal TimeSpan RunBudget { get; init; } = LogligRowsNightRules.RunBudget;

    public async Task<LogligRowsNightReport> RunAsync(CancellationToken ct = default)
    {
        IReadOnlyList<LogligRowsNightDay> days;
        bool gender;
        bool open;
        await using (var scope = scopes.CreateAsyncScope())
        {
            days = await scope.ServiceProvider.GetRequiredService<ILogligRowsNightService>().PendingDaysAsync(DateTime.UtcNow, ct);
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            gender = settings.GetValue(LogligCardGenderRule.SettingKey, true);
            open = OutboundPaceRules.Loglig2053Allowed(settings);
        }
        var (targets, noLoglig) = LogligRowsNightRules.Plan(days);

        // Игроки и пол — целиком loglig.com:2053 (09.12.2026). Закрыт — не обходим, а дни окна помечаем
        // «затянуто без :2053»: окно 3 дня, без пометки они выпали бы из него и не добрались никогда.
        if (!open && targets.Count > 0)
        {
            var skipped = OutboundPaceRules.Loglig2053SkippedText();
            var marked = await MarkAsync(days, ct);
            logger.LogInformation("loglig-rows-night: {Skipped}; помечено «без :2053» {Marked}", skipped, marked);
            return new LogligRowsNightReport(targets.Count, noLoglig, 0, 0, 0, 0, 0, 0, 0, [], skipped);
        }

        var clock = Stopwatch.StartNew();
        var lines = new List<string>();
        int done = 0, failed = 0, notReached = 0, requests = 0, written = 0, linked = 0, genderSet = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            if (clock.Elapsed > RunBudget)
            {
                notReached = targets.Count - i;
                lines.Add($"не успели {notReached}: {string.Join(", ", targets.Skip(i).Select(t => t.Label))} — следующей ночью");
                break;
            }

            var target = targets[i];
            var rows = await RowPlayersAsync(target, ct);
            if (rows is not { Ok: true })
            {
                failed++;
                lines.Add($"{target.Label}: игроки не записаны — {rows?.Message ?? "сбой, см. лог"}");
                continue;
            }

            done++;
            requests += rows.Requests;
            written += rows.Written;
            linked += rows.LinkedCards;
            var line = $"{target.Label}: {rows.Message}";
            if (gender && await GenderAsync(target, ct) is { } g)
            {
                genderSet += g.Set;
                requests += g.Requests;
                line += $"; пол: {g.Message}";
            }
            lines.Add(line);
        }

        foreach (var line in lines) logger.LogInformation("loglig-rows-night: {Line}", line);
        return new LogligRowsNightReport(targets.Count, noLoglig, done, failed, notReached,
            requests, written, linked, genderSet, lines);
    }

    public async Task<int> MarkPendingAsync(CancellationToken ct = default)
    {
        IReadOnlyList<LogligRowsNightDay> days;
        await using (var scope = scopes.CreateAsyncScope())
            days = await scope.ServiceProvider.GetRequiredService<ILogligRowsNightService>().PendingDaysAsync(DateTime.UtcNow, ct);
        // Без loglig-id обходу читать нечего — и на уровне 2 он их не возьмёт; пометка их не спасёт.
        var (targets, _) = LogligRowsNightRules.Plan(days);
        return targets.Count == 0 ? 0 : await MarkAsync(days, ct);
    }

    /// <summary>Пометить дни «затянуто без :2053» (у уже помеченных время не меняется).</summary>
    private async Task<int> MarkAsync(IReadOnlyList<LogligRowsNightDay> days, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ICompetitionLoglig2053Marks>()
            .MarkAsync(days.Select(d => d.CompetitionId).Distinct().ToList(), ct);
    }

    /// <summary>Шаг игроков старта; null — сбой (в лог). Сервис сам пишет строку аудита на каждый прогон.</summary>
    private async Task<LogligRowPlayerReport?> RowPlayersAsync(LogligRowsNightTarget target, CancellationToken ct)
    {
        try
        {
            await using var scope = Scope(out var sp, LogligRowsNightRules.ActorName);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(LogligRowPlayerRules.Timeout);
            var players = sp.GetRequiredService<ILogligRowPlayerService>();
            return target is { DayId: int day, LogligId: int lg }
                ? await players.StampDayAsync(day, lg, LogligRowsNightRules.Trigger, cts.Token, LogligRowPlayerRules.ReadBudget)
                : await players.StampAsync(target.OrgCompId, LogligRowsNightRules.Trigger, cts.Token, LogligRowPlayerRules.ReadBudget);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "loglig-rows-night: игроки по строкам {Target} сорвались", target.Label);
            return null;
        }
    }

    /// <summary>Пол с карточек — после игроков: привязки Р132 этого прогона он уже видит. null — сбой (в лог).</summary>
    private async Task<LogligCardGenderReport?> GenderAsync(LogligRowsNightTarget target, CancellationToken ct)
    {
        try
        {
            await using var scope = Scope(out var sp, LogligRowsNightRules.ActorName);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(LogligCardGenderRule.Timeout);
            var genders = sp.GetRequiredService<ILogligCardGenderService>();
            return target.DayId is int day
                ? await genders.FillDayAfterImportAsync(day, cts.Token)
                : await genders.FillAfterImportAsync(target.OrgCompId, cts.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "loglig-rows-night: пол с карточек {Target} не взят", target.Label);
            return null;
        }
    }

    private AsyncServiceScope Scope(out IServiceProvider sp, string actor)
    {
        var scope = scopes.CreateAsyncScope();
        sp = scope.ServiceProvider;
        if (sp.GetService<ICurrentActor>() is HttpCurrentActor a) a.BackgroundName = actor;
        return scope;
    }
}
