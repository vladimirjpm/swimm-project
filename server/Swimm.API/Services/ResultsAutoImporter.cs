using System.Text;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.API.Services;

/// <summary>
/// Автоимпорт results-auto (П6, docs/plans/prod-auto-pull-plan.md §4.4). Сам импорт — ТОТ ЖЕ
/// <see cref="IImportService"/>, что у «Затянуть» и пачки (транзакция, штамп OrgCompId,
/// <c>Sys_ImportHistory</c>, сверка с файлом, сшивка старт-листа, прогон проверок). Шаги после него —
/// те же сервисы и тумблеры, что у <c>ImportBackgroundService.AfterImportAsync</c> и его петли loglig,
/// только последовательно в этом вызове: очереди импорта на проде нет (она живёт с админкой), а
/// в памяти задания терялись бы при деплое. Отличие (08.12.2026): игроки по строкам и пол с карточек
/// здесь идут сразу — запросы уходят с прода; импорт из ProdAdmin их не делает, их доберёт ночь
/// (<see cref="LogligRowsNightRunner"/>).
///
/// Каждый шаг — в своём скоупе (свой DbContext, свой актор аудита), как у фона импорта: сорвавшийся
/// посреди записи шаг не должен оставить следующему трекер с недописанным.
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

        var settings = ReadSettings();

        // Выключатель :2053 (решение Влада 09.12.2026): клубный зачёт, промежуточные, игроки и пол живут
        // целиком на loglig.com:2053 — выключен, шаги не стартуют и пишут почему.
        if (!settings.Full)
        {
            notes.Add($"клубный зачёт, промежуточные, игроки loglig, пол с карточек: {ResultsAutoScopes.SkippedText}");
            logger.LogInformation("results-auto: шаги после импорта compID {OrgCompId} — {Skipped}", compId, ResultsAutoScopes.SkippedText);
            return notes;
        }

        if (!settings.Loglig2053)
        {
            var skipped = OutboundPaceRules.Loglig2053SkippedText();
            notes.Add($"клубный зачёт, промежуточные, игроки loglig, пол с карточек: {skipped}");
            logger.LogInformation("results-auto: шаги loglig после импорта compID {OrgCompId} — {Skipped}", compId, skipped);
            return notes;
        }

        await StepAsync(notes, "клубный зачёт", ActorName, ct, async sp =>
            (await sp.GetRequiredService<IOfficialClubStandingService>().ProbeAndStampAsync(compId, ct))?.Message
            ?? "проверить не удалось");

        if (settings.Splits)
            await StepAsync(notes, "промежуточные", SplitAutoAttachRules.ActorName, ct, async sp =>
            {
                using var cts = Linked(ct, SplitAutoAttachRules.Timeout);
                var o = await sp.GetRequiredService<ISplitAutoAttachService>().AttachAfterImportAsync(compId, Guid.NewGuid(), cts.Token);
                return SplitAutoAttachRules.Text(o.Kind, o.SwimWrites, o.LegWrites);
            });
        // loglig-id по имени (LogligStampService) после импорта не идёт с 08.12.2026: те же страницы
        // дисциплин читает шаг игроков ниже, а его привязка Р132 (заплыв + дорожка + время, плюс имя и
        // год) повторила 708 из 709 привязок «по имени» (замер 08.12.2026, prod-auto-pull-plan).
        // Импорт идёт с прода, не из дома, — поэтому игроки и пол здесь сразу, а не ночью.
        if (settings.RowPlayers)
            await StepAsync(notes, "игроки loglig по строкам", LogligRowPlayerRules.ActorName, ct, async sp =>
            {
                using var cts = Linked(ct, LogligRowPlayerRules.Timeout);
                return (await sp.GetRequiredService<ILogligRowPlayerService>()
                    .StampAsync(compId, "import", cts.Token, LogligRowPlayerRules.ReadBudget)).Message;
            });
        if (settings.Gender)
            await StepAsync(notes, "пол с карточек loglig", LogligCardGenderRule.ActorName, ct, async sp =>
            {
                using var cts = Linked(ct, LogligCardGenderRule.Timeout);
                return (await sp.GetRequiredService<ILogligCardGenderService>().FillAfterImportAsync(compId, cts.Token)).Message;
            });

        return notes;
    }

    private sealed record StepSettings(bool Splits, bool RowPlayers, bool Gender, bool Loglig2053, bool Full);

    /// <summary>Тумблеры шагов loglig (Admin/Settings).</summary>
    private StepSettings ReadSettings()
    {
        using var scope = scopes.CreateScope();
        var s = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        return new StepSettings(
            s.GetValue(SplitAutoAttachRules.SettingKey, true),
            s.GetValue(LogligRowPlayerRules.SettingKey, true),
            s.GetValue(LogligCardGenderRule.SettingKey, true),
            OutboundPaceRules.Loglig2053Allowed(s),
            // Правила забора уровня 1 — на всех уровнях с 12.2026 (loglig-week-budget-plan §8): шаги после импорта на :2053 не
            // идут — режим One PDF; Full (ResultsAutoScope) недостижим до уборки.
            ResultsAutoScopes.Parse(s.Get(ResultsAutoScopes.SettingKey)?.Value) == ResultsAutoScopes.Full
                && !LogligLevels.GentlePulls);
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

    private static CancellationTokenSource Linked(CancellationToken ct, TimeSpan timeout)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        return cts;
    }
}
