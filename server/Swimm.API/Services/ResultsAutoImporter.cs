using System.Text;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.API.Services;

/// <summary>
/// Автоимпорт results-auto (П6, docs/plans/prod-auto-pull-plan.md §4.4). Сам импорт — ТОТ ЖЕ
/// <see cref="IImportService"/>, что у «Затянуть» и пачки (транзакция, штамп OrgCompId,
/// <c>Sys_ImportHistory</c>, сверка с файлом, сшивка старт-листа, прогон проверок). После него — статус строки
/// «Входящих» и аудит; шаги на :2053 (клубный зачёт, промежуточные, игроки loglig, пол) фон не ведёт —
/// их берёт ночная очередь (<see cref="LogligRowsNightRunner"/>) и ручной чек-лист соревнования.
///
/// Каждый шаг — в своём скоупе (свой DbContext, свой актор аудита), как у фона импорта.
/// </summary>
public sealed class ResultsAutoImporter(IServiceScopeFactory scopes, ILogger<ResultsAutoImporter> logger) : IResultsAutoImporter
{
    /// <summary>Актор аудита автоимпорта и статуса строки «Входящих».</summary>
    public const string ActorName = "auto:results-auto";

    public async Task<ResultsAutoImportRun> ImportAsync(ResultsAutoImportRequest request, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        Actor(sp, ActorName);

        var before = await OpenErrorsAsync(sp, ct);
        try
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(request.ResultsJson), writable: false);
            var result = await sp.GetRequiredService<IImportService>().ImportAsync(
                stream, request.FileName, request.CategoryKeys, request.Options, request.OrgCompId);
            logger.LogInformation("results-auto: импорт compID {OrgCompId} — {Message}", request.OrgCompId, result.Message);
            return new ResultsAutoImportRun(result, before);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogError(ex, "results-auto: импорт compID {OrgCompId} упал", request.OrgCompId);
            return new ResultsAutoImportRun(null, before, ex.Message);
        }
    }

    public async Task<IReadOnlyList<string>> AftercareAsync(
        ResultsAutoImportRequest request, int? competitionId, CancellationToken ct = default)
    {
        var notes = new List<string>();
        var compId = request.OrgCompId;

        await StepAsync(notes, "статус «imported»", ActorName, ct, async sp =>
        {
            await sp.GetRequiredService<ICompetitionDiscoveryService>().SetStatusAsync(request.DiscoveredId, "imported", ct);
            await sp.GetRequiredService<IAdminAuditService>().LogAsync("competition.auto-import", "DiscoveredCompetition",
                request.DiscoveredId.ToString(),
                $"results-auto затянула сама: compID {compId} «{request.Name}» → соревнование #{competitionId?.ToString() ?? "?"}, " +
                $"бассейн {request.Options.PoolType}, категория {string.Join(",", request.CategoryKeys)}",
                new { request.DiscoveredId, OrgCompId = compId, CompetitionId = competitionId, request.Options.PoolType, request.FileName },
                ct);
            return "строка «Входящих» — imported, аудит записан";
        });

        // Шаги после импорта на :2053 (клубный зачёт, промежуточные, игроки loglig, пол) фон не ведёт — их берёт
        // ночная очередь, а вручную — шаги чек-листа страницы соревнования.
        notes.Add($"клубный зачёт, промежуточные, игроки loglig, пол с карточек: {ResultsAutoLevelRules.PostImportSkippedText}");
        logger.LogInformation("results-auto: шаги после импорта compID {OrgCompId} — {Skipped}", compId, ResultsAutoLevelRules.PostImportSkippedText);
        return notes;
    }

    /// <summary>
    /// Шаг в своём скоупе; сбой или свой таймаут — строкой в итог и в лог, дальше следующий шаг.
    /// Отмена <paramref name="ct"/> (общий потолок шагов, остановка приложения) — летит наружу.
    /// </summary>
    private async Task StepAsync(List<string> notes, string title, string actor, CancellationToken ct,
        Func<IServiceProvider, Task<string>> run)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            Actor(scope.ServiceProvider, actor);
            notes.Add($"{title}: {await run(scope.ServiceProvider)}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            notes.Add($"{title}: прерван — общий потолок шагов или остановка; доберёт кнопка / CLI");
            throw;
        }
        catch (OperationCanceledException)
        {
            notes.Add($"{title}: не уложился в свой потолок — доберёт кнопка / CLI");
            logger.LogWarning("results-auto: шаг «{Step}» прерван по времени", title);
        }
        catch (Exception ex)
        {
            notes.Add($"{title}: сбой — {ex.Message.Split('\n', 2)[0]}");
            logger.LogWarning(ex, "results-auto: шаг после импорта «{Step}» сорвался", title);
        }
    }

    /// <summary>Открытых ошибок проверок до импорта — по последнему прогону реестра. null — не прочитали.</summary>
    private async Task<int?> OpenErrorsAsync(IServiceProvider sp, CancellationToken ct)
    {
        try
        {
            var (_, states) = await sp.GetRequiredService<IDataCheckRunner>().GetStateAsync(ct);
            return states.Where(s => s.Severity == DataCheckSeverity.Error).Sum(s => s.Open);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "results-auto: состояние проверок до импорта не прочитано");
            return null;
        }
    }

    private static void Actor(IServiceProvider sp, string name)
    {
        if (sp.GetService<ICurrentActor>() is HttpCurrentActor actor) actor.BackgroundName = name;
    }
}
