using Swimm.Application.Constants;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Задача results-auto (П5–П6, docs/plans/prod-auto-pull-plan.md §4.4–4.5). За тик:
/// выбрать одну строку (<see cref="ResultsAutoRules.Pick"/>) → гейты без сети → тот же путь, что
/// строка пакетного затягивания (<see cref="IBulkPullService.PullOneAsync"/>: превью «Затянуть» +
/// регламент + классификатор) → гейты §4.4 (<see cref="ResultsAutoRules.Decide"/>) → вердикт и
/// причина в полях строки «Входящих».
///
/// Режим report — на этом всё: превью снимается из кэша, в Competitions / Results не пишется ничего.
/// Режим import (П6) — строку «взяла бы сама» тут же импортирует <see cref="IResultsAutoImporter"/>
/// (тот же <see cref="IImportService"/>, что «Затянуть»; опции — как у пачки,
/// <see cref="BulkPullImportOptions"/>), оценивает итог (<see cref="ResultsAutoRules.AfterImport"/>):
/// не сошлось / не удалось — письмо сразу (<see cref="IResultsAutoMailer"/>); затем шаги после
/// импорта (статус, зачёт, промежуточные, loglig-id).
///
/// Превью само по себе пишет только в строку «Входящих» (пометка «протокола нет», языки PDF) —
/// так же, как одиночная кнопка «Затянуть».
/// </summary>
public sealed class ResultsAutoService(
    SwimmDbContext db,
    ICompetitionDiscoveryService discovery,
    IBulkPullService bulkPull,
    IDiscoveryPreviewService previews,
    IVenuePoolService venuePools,
    ISettingsService settings,
    ILogger<ResultsAutoService> logger,
    TimeProvider? time = null,
    IResultsAutoImporter? importer = null,
    IResultsAutoMailer? mailer = null,
    IRegulationStore? regulations = null) : IResultsAutoService
{
    /// <summary>
    /// Потолок на одну строку (два PDF, проба зачёта, регламент, превью рекордов). Обычно — минута-две;
    /// зависший loglig не должен держать заявку прогона часами (§6: публичный процесс).
    /// </summary>
    public static readonly TimeSpan RowTimeout = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Потолок шагов после импорта (промежуточные, loglig-id, игроки, пол — все ходят на loglig с паузой
    /// 6 с). Заявка прогона протухает через 2 ч (<see cref="JobSchedule.ClaimStaleAfter"/>) — тик
    /// обязан уложиться: разбор ≤ 10 мин + импорт + этот потолок.
    /// </summary>
    public static readonly TimeSpan AftercareTimeout = TimeSpan.FromMinutes(75);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<IReadOnlyList<ResultsAutoCandidate>> ListCandidatesAsync(CancellationToken ct = default) =>
        (await LoadCandidatesAsync(ct)).Candidates;

    /// <summary>Строки «Входящих» и они же глазами results-auto — общий вход тика и прогноза /Admin/Jobs.</summary>
    private async Task<(IReadOnlyList<DiscoveredCompetitionDto> Rows, List<ResultsAutoCandidate> Candidates)> LoadCandidatesAsync(CancellationToken ct)
    {
        var rows = await discovery.GetAllAsync(ct);
        var state = await db.DiscoveredCompetitions.AsNoTracking()
            .Select(d => new { d.Id, d.Discipline, d.EmptySourceAt, d.EmptySourceBy, d.MissingSince, d.AutoPullCheckedAt, d.AutoPullVerdict })
            .ToDictionaryAsync(d => d.Id, ct);

        // Дубль страницы федерации (тот же LogligId, что у строки в базе) затянут вместе с ней —
        // тянуть его второй раз нельзя (DiscoveryLogligTwinRule, решение Влада 26.11.2026).
        var twinOf = DiscoveryLogligTwinRule.TwinOf(rows.Select(r => new DiscoveryLogligTwinRule.Row(
            r.Id, r.OrgCompId, r.LogligId, r.DateStart, r.DateEnd, InDb: r.MatchedCompetitionId is not null)));

        var candidates = rows
            .Where(r => state.ContainsKey(r.Id))
            .Select(r =>
            {
                var s = state[r.Id];
                return new ResultsAutoCandidate(
                    r.Id, r.Name, r.Status, s.Discipline, r.LogligId, r.DateStart, r.DateEnd,
                    AlreadyInDb: r.MatchedCompetitionId is not null || twinOf.ContainsKey(r.Id),
                    // «Нет протокола» от разбора («auto») перепроверяем — файл выкладывают позже;
                    // поставленную человеком пометку — нет.
                    ManualEmpty: s.EmptySourceAt is not null && s.EmptySourceBy != UnifiedSiteInfo.EmptySourceByParse,
                    s.MissingSince, s.AutoPullCheckedAt, s.AutoPullVerdict);
            })
            .ToList();
        return (rows, candidates);
    }

    public Task<ResultsAutoTickReport> RunTickAsync(CancellationToken ct = default) => RunOnceAsync(new(), ct);

    public async Task<ResultsAutoTickReport> RunOnceAsync(ResultsAutoRunOptions options, CancellationToken ct = default)
    {
        var mode = ResultsAutoModes.Parse(options.Mode ?? settings.Get(ResultsAutoModes.SettingKey)?.Value);
        if (mode == ResultsAutoModes.Off)
            return new ResultsAutoTickReport(mode, 0, 0, null);

        var now = _time.GetUtcNow().UtcDateTime;
        var (rows, candidates) = await LoadCandidatesAsync(ct);

        var pick = ResultsAutoRules.Pick(candidates, now + (options.PickAhead ?? TimeSpan.Zero));
        if (options.DiscoveredId is int forced)
            pick = pick with { Next = candidates.FirstOrDefault(c => c.Id == forced) };
        if (pick.Next is not { } next)
            return new ResultsAutoTickReport(mode, pick.InWindow, pick.Due, null);

        var dto = rows.First(r => r.Id == next.Id);
        var outcome = await CheckRowAsync(dto, next, mode, now, ct);

        logger.LogInformation("results-auto ({Mode}): строка {Id} «{Name}» → {Verdict}: {Reason}",
            mode, outcome.DiscoveredId, outcome.Name, outcome.Verdict, ResultsAutoRules.JoinReasons(outcome.Reasons));
        return new ResultsAutoTickReport(mode, pick.InWindow, pick.Due, outcome);
    }

    private async Task<ResultsAutoRowOutcome> CheckRowAsync(
        DiscoveredCompetitionDto row, ResultsAutoCandidate candidate, string mode, DateTime now, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();

        // Чемпионат и многодневка видны по имени и датам — PDF ради них не качаем.
        if (ResultsAutoRules.PreGate(candidate) is { } early)
            return await SaveAsync(Outcome(row, early, null, null, watch), now, ct);

        // Регламент и клубный зачёт — на loglig.com:2053 (09.12.2026). Закрыт — без них строку не решить:
        // «сбой» с честной причиной и повтор через FailedRecheck, а не «blocked без регламента» на сутки.
        // Регламент, загруженный из PDF (шаг «§ Регламент»), снимает этот вопрос — строку решаем дальше.
        if (!OutboundPaceRules.Loglig2053Allowed(settings)
            && (regulations is null || await regulations.GetAsync(row.OrgCompId, ct) is null))
            return await SaveAsync(Outcome(row, new ResultsAutoDecision(ResultsAutoVerdicts.Failed,
                [$"регламент не проверить: {OutboundPaceRules.Loglig2053SkippedText()} — загрузи תקנון «Из PDF» (шаг «§ Регламент»)"]), null, null, watch), now, ct);

        using var rowCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        rowCts.CancelAfter(RowTimeout);

        BulkPullRowPull pull;
        try
        {
            pull = await bulkPull.PullOneAsync(row, rowCts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw; // остановка приложения — не вердикт
        }
        catch (Exception ex)
        {
            // Сеть, вёрстка, таймаут строки: «сбой», повтор через ResultsAutoRules.FailedRecheck.
            logger.LogWarning(ex, "results-auto: строка {Id} не затянулась", row.Id);
            var reason = ex is OperationCanceledException
                ? $"не уложилась в {RowTimeout.TotalMinutes:0} мин — loglig отвечает слишком долго"
                : $"сбой затягивания: {ex.Message.Split('\n', 2)[0].Trim()}";
            return await SaveAsync(Outcome(row, new ResultsAutoDecision(ResultsAutoVerdicts.Failed, [reason]), null, null, watch), now, ct);
        }

        ResultsAutoRowOutcome outcome;
        ResultsAutoImportRequest? request = null;
        try
        {
            var preview = pull.Preview;
            CompetitionProgressSummary? progress = null;
            if (preview.Parsed is { } parsed)
            {
                try { progress = CompetitionProgress.EvaluateJson(parsed.ResultsJson); }
                catch (System.Text.Json.JsonException ex)
                {
                    logger.LogWarning(ex, "results-auto: разбор строки {Id} не читается как JSON", row.Id);
                }
            }

            var analysis = pull.Regulation?.Analysis;
            var directory = await venuePools.LoadAsync(ct);
            var input = new ResultsAutoGateInput(
                pull.Row.Verdict,
                pull.Row.Reasons,
                CompetitionAdminRepository.IsChampionship(row.Name, analysis?.IsChampionship ?? false),
                preview.Parsed?.Competitions.Count ?? 0,
                progress,
                analysis?.PoolType,
                directory.Resolve(row.Venue),
                IsOpenWater: WaterKinds.IsOpenWaterCourse(preview.Flags?.PoolType),
                PreviewPoolType: preview.Flags?.PoolType);

            var decision = ResultsAutoRules.Decide(input);
            outcome = Outcome(row, decision, pull, progress, watch);

            if (ResultsAutoRules.ShouldImport(mode, decision))
                request = BuildRequest(row, pull, decision);
        }
        finally
        {
            // Разбор (мегабайты JSON) в кэше не держим: report импортировать некому, а import уже
            // забрал JSON в запрос импорта.
            if (pull.Preview.PreviewId != Guid.Empty)
                previews.RemoveEntry(pull.Preview.PreviewId);
        }

        if (request is null)
        {
            if (mode == ResultsAutoModes.Import && outcome.Verdict == ResultsAutoVerdicts.WouldTake)
                outcome = outcome with
                {
                    Verdict = ResultsAutoVerdicts.Blocked,
                    Reasons = [importer is null
                        ? "автоимпорт не подключён в этом процессе — затяни руками"
                        : "разбор истёк в кэше до импорта — повтор на следующем тике"],
                };
            return await SaveAsync(outcome, now, ct);
        }

        return await ImportAsync(outcome, request, now, ct);
    }

    /// <summary>
    /// Запрос импорта — из разбора превью и строки классификатора, как у пачки. null — импортировать
    /// нечем: процесс без импортёра (CLI, тесты) или разбор уже выпал из кэша.
    /// </summary>
    private ResultsAutoImportRequest? BuildRequest(DiscoveredCompetitionDto row, BulkPullRowPull pull, ResultsAutoDecision decision)
    {
        if (importer is null || pull.Preview.PreviewId == Guid.Empty) return null;
        if (previews.GetEntry(pull.Preview.PreviewId) is not { } entry) return null;
        return new ResultsAutoImportRequest(
            row.Id, row.OrgCompId, row.Name, entry.Parsed.ResultsJson, entry.FileName,
            [BulkPullImportOptions.CategoryKey],
            BulkPullImportOptions.For(pull.Row, decision.PoolType!));
    }

    /// <summary>
    /// П6: импорт → «сошлось ли» → вердикт строке → письмо, если не сошлось → шаги после импорта.
    /// Вердикт пишется ДО долгих шагов loglig: убитый посреди них процесс не должен оставить строку
    /// «взяла бы» (затянутое из окна и так выпадает — по штампу OrgCompId).
    /// </summary>
    private async Task<ResultsAutoRowOutcome> ImportAsync(
        ResultsAutoRowOutcome outcome, ResultsAutoImportRequest request, DateTime now, CancellationToken ct)
    {
        var run = await importer!.ImportAsync(request, ct);
        var result = run.Result;
        var check = new ResultsAutoImportCheck(
            Written: result is not null && ImportPostStepRules.Succeeded(result),
            Message: result?.Message ?? "",
            FirstError: result?.ErrorMessages.FirstOrDefault(),
            RowErrors: result?.Errors ?? 0,
            Reconciliation: result?.Reconciliation ?? "",
            ReconciliationMismatches: result?.ReconciliationMismatches ?? 0,
            DataChecks: result?.DataChecks ?? "",
            OpenErrorsBefore: run.OpenErrorsBefore,
            OpenErrorsAfter: result?.DataCheckErrors ?? 0,
            Days: result?.CompetitionIds.Count ?? 0,
            Exception: run.Exception);
        var after = ResultsAutoRules.AfterImport(check);
        int? competitionId = check.Written && result!.CompetitionIds.Count > 0 ? result.CompetitionIds[0] : null;

        var summary = new ResultsAutoImportSummary(
            competitionId, result?.Created ?? 0, check.Reconciliation, check.DataChecks,
            run.OpenErrorsBefore, check.OpenErrorsAfter, []);
        outcome = outcome with { Verdict = after.Verdict, Reasons = after.Reasons, Import = summary };
        await SaveAsync(outcome, now, ct);

        logger.LogInformation("results-auto (import): строка {Id} «{Name}» → {Verdict}, соревнование {CompetitionId}, строк {Created}",
            outcome.DiscoveredId, outcome.Name, outcome.Verdict, competitionId, summary.Created);

        if (outcome.Verdict != ResultsAutoVerdicts.Imported && mailer is not null)
        {
            var sent = await mailer.SendImportAlertAsync(outcome, ct);
            summary = summary with { Alerted = sent };
        }

        if (check.Written)
        {
            using var careCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            careCts.CancelAfter(AftercareTimeout);
            IReadOnlyList<string> notes;
            try
            {
                notes = await importer.AftercareAsync(request, competitionId, careCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                notes = [$"шаги после импорта не уложились в {AftercareTimeout.TotalMinutes:0} мин — доберёт кнопка / CLI"];
            }
            summary = summary with { Aftercare = notes };
        }

        return outcome with { Import = summary };
    }

    private static ResultsAutoRowOutcome Outcome(
        DiscoveredCompetitionDto row, ResultsAutoDecision decision, BulkPullRowPull? pull,
        CompetitionProgressSummary? progress, Stopwatch watch) =>
        new(row.Id, row.OrgCompId, row.Name, row.DateEnd, row.Venue,
            decision.Verdict, decision.Reasons, decision.PoolType, decision.PoolTypeSource,
            pull?.Row.Verdict.ToString(),
            pull?.Row.ResultCount ?? 0,
            pull?.Row.DayCount ?? 0,
            progress?.Events.Count ?? 0,
            progress?.Events.Count(e => !e.Finished) ?? 0,
            watch.ElapsedMilliseconds);

    /// <summary>Вердикт в строку «Входящих». Строку могли удалить, пока шёл разбор, — тогда молча нечего писать.</summary>
    private async Task<ResultsAutoRowOutcome> SaveAsync(ResultsAutoRowOutcome outcome, DateTime now, CancellationToken ct)
    {
        var entity = await db.DiscoveredCompetitions.FirstOrDefaultAsync(d => d.Id == outcome.DiscoveredId, ct);
        if (entity is null) return outcome;
        entity.AutoPullVerdict = outcome.Verdict;
        entity.AutoPullBlockedReason = ResultsAutoRules.JoinReasons(outcome.Reasons);
        entity.AutoPullCheckedAt = now;
        entity.AutoPullPoolType = outcome.Verdict is ResultsAutoVerdicts.WouldTake or ResultsAutoVerdicts.Imported
            or ResultsAutoVerdicts.ImportMismatch or ResultsAutoVerdicts.ImportFailed
            ? outcome.PoolType
            : null;
        await db.SaveChangesAsync(ct);
        return outcome;
    }
}
