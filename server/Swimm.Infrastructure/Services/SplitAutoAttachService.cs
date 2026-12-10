using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Боевые прогоны доклейки промежуточных с итогом в аудите: сама после импорта (решение Влада
/// 23.11.2026) и кнопкой «Промежуточные». Правило доклейки — в <see cref="ISplitAttachService"/>
/// (тот же, что у сухого прогона и CLI); здесь только: какие дни, исход и строка аудита КАЖДОМУ
/// дню прогона — всегда, и при «нечего», и при сбое: по последней строке шаг 9 чек-листа
/// показывает итог дня, поэтому повтор кнопкой обязан её перекрыть.
/// </summary>
public class SplitAutoAttachService : ISplitAutoAttachService
{
    private readonly SwimmDbContext _db;
    private readonly ISplitAttachService _attach;
    private readonly IAdminAuditService _audit;
    private readonly ILogger<SplitAutoAttachService> _logger;

    public SplitAutoAttachService(SwimmDbContext db, ISplitAttachService attach, IAdminAuditService audit,
        ILogger<SplitAutoAttachService> logger)
    {
        _db = db;
        _attach = attach;
        _audit = audit;
        _logger = logger;
    }

    public async Task<SplitAutoOutcome> AttachAfterImportAsync(int orgCompId, Guid jobId, CancellationToken ct = default)
    {
        // Дни этого compID — как у игроков loglig по строкам (LogligRowPlayerService): штамп
        // OrgCompId уникален и у многодневки стоит на ОДНОМ дне, поэтому день события БЕЗ штампа
        // тоже свой. До 01.12.2026 брались только дни со штампом — у 469 (5 дней) промежуточные
        // доклеились одному первому дню, 2143 пловца источника «не нашлись в базе» (И-74).
        // День с ЧУЖИМ compID не берём: в окружных чемпионатах дни одного события — разные compID
        // и разные турниры loglig (e1, e7, e10, e12); прогон по всему событию взял бы LogligId
        // соседнего дня. Один прогон на событие — дни внутри него качаются за один раз.
        var days = (await CompetitionIdentity.ResolveDaysAsync(_db, orgCompId, ct))
            .Where(c => c.OrgCompId is null || c.OrgCompId == orgCompId)
            .Select(c => new { c.Id, c.EventId })
            .ToList();
        if (days.Count == 0)
            return new SplitAutoOutcome(SplitAutoKind.Failed, 0, 0,
                $"дней с compID {orgCompId} в базе нет — доклеивать не к чему", []);

        var runs = days.GroupBy(d => d.EventId ?? -d.Id)
            .Select(g => (Head: g.Min(d => d.Id), Ids: g.Select(d => d.Id).ToList()))
            .OrderBy(r => r.Head).ToList();

        var kinds = new List<SplitAutoKind>();
        var touched = new List<int>();
        var messages = new List<string>();
        int swims = 0, legs = 0;
        foreach (var (head, ids) in runs)
        {
            var (run, kind) = await RunAsync(head, logligId: null, ids, ct);
            var result = run.Result;
            kinds.Add(kind);
            messages.Add(result.Message);
            swims += result.Report.SwimWrites;
            legs += result.Report.LegWrites;
            touched.AddRange(await RecordAsync(run, kind, ids, SplitAutoAttachRules.Trigger, new { JobId = jobId, OrgCompId = orgCompId }));
        }

        return new SplitAutoOutcome(SplitAutoAttachRules.Combine(kinds), swims, legs,
            string.Join(" | ", messages), touched);
    }

    /// <inheritdoc />
    public async Task<SplitAutoOutcome> AttachDayAfterImportAsync(int competitionId, int logligId, Guid jobId, CancellationToken ct = default)
    {
        // Только этот день (onlyDays) и номер соседа: прогон по событию взял бы и лежащий день,
        // а его протокол — другое соревнование loglig.
        var (run, kind) = await RunAsync(competitionId, logligId, [competitionId], ct);
        var result = run.Result;
        var touched = await RecordAsync(run, kind, [competitionId], SplitAutoAttachRules.Trigger,
            new { JobId = jobId, CompetitionId = competitionId, SiblingLogligId = logligId });
        return new SplitAutoOutcome(SplitAutoAttachRules.Combine([kind]), result.Report.SwimWrites,
            result.Report.LegWrites, result.Message, touched);
    }

    public Task<SplitButtonRun> AttachByButtonAsync(int competitionId, int? logligId, CancellationToken ct = default) =>
        AttachManuallyAsync(competitionId, logligId, SplitAutoAttachRules.ManualTrigger, ct);

    public Task<SplitButtonRun> AttachByCliAsync(int competitionId, int? logligId, CancellationToken ct = default) =>
        AttachManuallyAsync(competitionId, logligId, SplitAutoAttachRules.CliTrigger, ct);

    /// <summary>Ручной боевой прогон (кнопка или консоль): все дни события, итог в аудит каждому.</summary>
    private async Task<SplitButtonRun> AttachManuallyAsync(int competitionId, int? logligId, string trigger, CancellationToken ct)
    {
        var (run, kind) = await RunAsync(competitionId, logligId, onlyDays: null, ct);
        // Сбой отчёта по дням не даёт — итог пишем всем дням события, иначе у соседнего дня
        // остался бы прежний (например «не удалось») итог.
        var comp = await _db.Competitions.AsNoTracking().Where(c => c.Id == competitionId)
            .Select(c => new { c.Id, c.EventId }).FirstOrDefaultAsync(CancellationToken.None);
        var eventDays = comp is null ? []
            : comp.EventId is int ev
                ? await _db.Competitions.AsNoTracking().Where(c => c.EventId == ev).Select(c => c.Id).ToListAsync(CancellationToken.None)
                : [comp.Id];
        await RecordAsync(run, kind, eventDays, trigger, extra: null);
        return new SplitButtonRun(run.Result, kind, run.Threw);
    }

    /// <summary>
    /// Боевой прогон, переживающий любой сбой. Запись доклейки — одна транзакция, но отменённая
    /// посреди записи (потолок, остановка, ошибка базы) оставляет изменённые ноги и строки в
    /// трекере общего контекста — и следующий <c>SaveChanges</c> (аудит!) записал бы их частично.
    /// Поэтому при сбое трекер чистится до любой другой записи.
    /// </summary>
    private async Task<(RunResult Result, SplitAutoKind Kind)> RunAsync(
        int competitionId, int? logligId, IReadOnlyCollection<int>? onlyDays, CancellationToken ct)
    {
        try
        {
            var result = await _attach.AttachAsync(competitionId, logligId, apply: true, ct, onlyDays);
            return (new RunResult(result, Threw: false), SplitAutoAttachRules.Classify(result));
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex, "Доклейка промежуточных: сорвалась (competitionId={Id})", competitionId);
            var failed = SplitAttachResult.Failed(FailureText(ex, ct));
            return (new RunResult(failed, Threw: true), SplitAutoKind.Failed);
        }
    }

    /// <summary>
    /// Таймаут ОДНОГО запроса к loglig (HttpClient отменяет сам, наш токен цел) — не то же, что
    /// потолок всей доклейки или остановка процесса (отменён наш токен).
    /// </summary>
    internal static string FailureText(Exception ex, CancellationToken ct) => ex switch
    {
        OperationCanceledException when ct.IsCancellationRequested =>
            "прервано: доклейка шла дольше своего потолка, процесс останавливался или запрос закрыли",
        TaskCanceledException or TimeoutException => $"loglig не ответил вовремя (таймаут запроса): {ex.Message}",
        _ => $"не удалось: {ex.Message}",
    };

    /// <summary>Строка аудита каждому дню прогона; возвращает дни, которым она записана.</summary>
    private async Task<List<int>> RecordAsync(RunResult run, SplitAutoKind kind, IReadOnlyList<int> fallbackDays,
        string trigger, object? extra)
    {
        var r = run.Result;
        var rows = r.Days.Count > 0
            ? r.Days.Select(d => (d.CompetitionId, d.SwimWrites, d.LegWrites)).ToList()
            : fallbackDays.Select(id => (id, 0, 0)).ToList();
        foreach (var (dayId, daySwims, dayLegs) in rows)
        {
            var dayKind = SplitAutoAttachRules.DayKind(kind, daySwims + dayLegs);
            // Без токена: прогон мог кончиться отменой, а итог записать нужно всё равно.
            await _audit.LogAsync(SplitAutoAttachRules.AuditAction, "Competition", dayId.ToString(),
                SplitAutoAttachRules.AuditSummary(dayId, dayKind, daySwims, dayLegs, trigger),
                new
                {
                    Trigger = trigger,
                    Kind = SplitAutoAttachRules.Code(dayKind),
                    SwimWrites = daySwims,
                    LegWrites = dayLegs,
                    r.LogligId,
                    r.Message,
                    Extra = extra,
                }, CancellationToken.None);
        }
        var dayIds = rows.Select(x => x.Item1).ToList();
        await RecordLogligAnswerAsync(kind, dayIds);
        return dayIds;
    }

    /// <summary>
    /// Доклейка тоже отвечает на вопрос пробы «есть ли на loglig промежуточные» (этап 2а): поле пишется по исходу прогона,
    /// всем его дням. Сбой записи доклейку не роняет.
    /// </summary>
    private async Task RecordLogligAnswerAsync(SplitAutoKind kind, IReadOnlyList<int> dayIds)
    {
        if (LogligSplitProbeRules.AnswerFromAttach(kind) is not bool answer) return;
        try
        {
            var days = await _db.Competitions.Where(c => dayIds.Contains(c.Id)).ToListAsync(CancellationToken.None);
            var now = DateTime.UtcNow;
            foreach (var c in days)
            {
                c.LogligHasSplits = answer;
                c.LogligSplitsProbedAt = now;
            }
            await _db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogWarning(ex, "Доклейка промежуточных: ответ «есть ли на loglig» не записан");
        }
    }

    /// <summary>Итог прогона + бросил ли он (кнопке это ok:false).</summary>
    private sealed record RunResult(SplitAttachResult Result, bool Threw);
}
