using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// <see cref="ILogligSplitProbeService"/> (этап 2а, docs/plans/loglig-2a-probe-spec.md): узнаёт, есть ли у соревнования на
/// loglig промежуточные, и пишет ответ всем дням прогона. Чемпионат — «есть» без запроса. Остальным: сетка дисциплин
/// (вид «программа»), затем PDF одной (уровень 2) или до двух (уровень 3) дисциплин строго под целью
/// <see cref="Loglig2053Rows.Probe"/>. Сетка своей памяти не имеет: провайдер ходит мимо 5-минутной памяти страницы
/// программы <c>LogligClient</c>, поэтому проба стоит 2 запроса (программа + проба), а не один.
/// Отказ потолка и 429 останавливают проход целиком и <c>Tries</c> не трогают.
/// </summary>
public sealed class LogligSplitProbeService(
    SwimmDbContext db,
    ICompetitionDiscoveryProvider loglig,
    ILogligSplitProbeSource source,
    ISettingsService settings,
    IAdminAuditService audit,
    ICurrentActor actor,
    ILogger<LogligSplitProbeService> logger,
    TimeProvider? time = null) : ILogligSplitProbeService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<IReadOnlyList<int>> ListPendingAsync(CancellationToken ct = default) =>
        (await PendingAsync(ct)).Select(t => t.OrgCompId).ToList();

    public async Task<int> PendingCountAsync(DateTime nowUtc, CancellationToken ct = default) =>
        (await PendingAsync(ct)).Count;

    public async Task<LogligSplitProbeReport> ProbePendingAsync(int maxRequests, CancellationToken ct = default)
    {
        var level = LogligLevels.Current(settings);
        if (level < LogligLevels.Level2 || maxRequests <= 0) return LogligSplitProbeReport.Empty;

        var pending = await PendingAsync(ct);
        var results = new List<LogligSplitProbeResult>();
        var remaining = maxRequests;
        string? stop = null;
        var reached = 0;
        foreach (var target in pending)
        {
            if (!LogligSplitProbeRules.CanStart(remaining, level, target.Championship)) break;
            reached++;
            var (result, stopped) = await ProbeTargetAsync(target, level, ct);
            results.Add(result);
            remaining -= result.Requests;
            if (stopped is not null) { stop = stopped; break; }
        }
        return new LogligSplitProbeReport(results, pending.Count - reached, stop);
    }

    public async Task<LogligSplitProbeResult> ProbeAsync(int orgCompId, CancellationToken ct = default)
    {
        var target = await LogligSplitProbeCandidates.LoadAsync(db, orgCompId, ct);
        if (target is null)
            return new(orgCompId, null, 0, LogligSplitProbeRules.Text.Line(orgCompId, "дней с этим compID в базе нет"));
        if (target.LogligId is not > 0)
            return new(orgCompId, null, 0, LogligSplitProbeRules.Text.Line(orgCompId, "loglig-id неизвестен"));
        // Ручная работа: числа таблицы не держат, но проба идёт и на уровне 1 — как уровень 2.
        var level = Math.Max(LogligLevels.Level2, LogligLevels.Current(settings));
        return (await ProbeTargetAsync(target, level, ct)).Result;
    }

    private async Task<List<LogligProbeTarget>> PendingAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var targets = new List<LogligProbeTarget>();
        foreach (var org in await LogligSplitProbeCandidates.RecentOrgCompIdsAsync(db, now, ct))
            if (await LogligSplitProbeCandidates.LoadAsync(db, org, ct) is { } t && LogligSplitProbeRules.IsCandidate(t.Facts, now))
                targets.Add(t);
        return targets.OrderByDescending(t => t.Facts.LastImportAt).ToList();
    }

    /// <summary>Проба одного соревнования; второй элемент — причина остановки прохода целиком (отказ потолка / 429).</summary>
    private async Task<(LogligSplitProbeResult Result, string? Stop)> ProbeTargetAsync(
        LogligProbeTarget target, int level, CancellationToken ct)
    {
        var org = target.OrgCompId;
        if (target.Championship)
        {
            await WriteAsync(target, true, target.Facts.Tries, "чемпионат", null, ct);
            return (new(org, true, 0, LogligSplitProbeRules.Text.Line(org, $"{LogligSplitProbeRules.Text.Yes} ({LogligSplitProbeRules.Text.Championship})")), null);
        }

        var requests = 0;
        try
        {
            var grid = await loglig.FetchDisciplineGridAsync(target.LogligId!.Value, ct);
            var plan = LogligSplitProbeRules.Plan(grid, target.Facts.Tries, level);
            if (plan.Count == 0)
            {
                await WriteAsync(target, false, target.Facts.Tries, LogligSplitProbeRules.Text.NoDisciplines, null, ct);
                return (new(org, false, 0, LogligSplitProbeRules.Text.Line(org, $"{LogligSplitProbeRules.Text.No} ({LogligSplitProbeRules.Text.NoDisciplines})")), null);
            }

            var steps = new List<LogligSplitProbeStep>();
            int? lastDiscipline = null;
            foreach (var d in plan)
            {
                LogligSplitProbeStep step;
                try
                {
                    requests++;
                    lastDiscipline = d.DisciplineId;
                    // Только этот запрос — вид «проба»; сетка выше — «программа».
                    using var purpose = Loglig2053Purpose.Begin(Loglig2053Rows.Probe);
                    step = await source.ProbeDisciplineAsync(target.LogligId.Value, d.DisciplineId, ct);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    return (Unanswered(org, requests, "отказ потолка / 429"), ex.Message);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Проба промежуточных: compID {Org}, дисциплина {Discipline} не прочиталась", org, d.DisciplineId);
                    step = LogligSplitProbeStep.Failed;
                }
                steps.Add(step);
                if (step is LogligSplitProbeStep.Yes or LogligSplitProbeStep.Failed) break;
            }

            var decision = LogligSplitProbeRules.Decide(steps, plan.Count, target.Facts.Tries);
            if (decision.Answer is not null || decision.Tries != target.Facts.Tries)
                await WriteAsync(target, decision.Answer, decision.Tries, decision.Text, lastDiscipline, ct);
            return (new(org, decision.Answer, requests, LogligSplitProbeRules.Text.Line(org, decision.Text)), null);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return (Unanswered(org, requests, "отказ потолка / 429 на сетке"), ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Проба промежуточных: compID {Org} не удалась", org);
            return (Unanswered(org, requests, $"не удалась: {ex.Message}"), null);
        }
    }

    private static LogligSplitProbeResult Unanswered(int org, int requests, string text) =>
        new(org, null, requests, LogligSplitProbeRules.Text.Line(org, text));

    /// <summary>Ответ всем дням прогона и одна строка аудита на прогон.</summary>
    private async Task WriteAsync(LogligProbeTarget target, bool? answer, int tries, string verdict, int? discipline, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var days = await db.Competitions.Where(c => target.DayIds.Contains(c.Id)).ToListAsync(ct);
        foreach (var c in days)
        {
            if (answer is not null)
            {
                c.LogligHasSplits = answer;
                c.LogligSplitsProbedAt = now;
            }
            c.LogligSplitsProbeTries = tries;
        }
        await db.SaveChangesAsync(ct);
        await audit.LogAsync(LogligSplitProbeRules.AuditAction, "Competition", target.DayIds.Min().ToString(),
            $"Проба промежуточных loglig: compID {target.OrgCompId} — {verdict}",
            new { target.OrgCompId, target.LogligId, Discipline = discipline, Answer = answer, Tries = tries, Verdict = verdict, Actor = actor.Name },
            CancellationToken.None);
    }
}
