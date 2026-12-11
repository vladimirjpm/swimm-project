using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.API.Controllers;

/// <summary>
/// Этап 2.6 — обновление рекордов из URL-источников (World Aquatics / isr.org.il).
/// Fetch только парсит + строит дифф (см. <see cref="IRecordDiffService"/>); запись в БД —
/// только через Apply, отдельным явным шагом (превью перед применением, как договорено в
/// docs/tasks/phase2.6-records-import-sonnet.md).
/// </summary>
[ApiController]
[Route("api/admin/records")]
[Authorize(Roles = "Admin")]
[AutoValidateAntiforgeryToken]
public class RecordsImportController : ControllerBase
{
    private readonly IReadOnlyDictionary<string, IRecordSourceProvider> _providers;
    private readonly IRecordDiffService _diffService;
    private readonly IRecordQualityService _quality;
    private readonly IReadOnlyList<IRecordSourceLinksProvider> _links;
    private readonly IRecordCountriesProvider _countries;
    private readonly IRecordCountryRunQueue _runs;
    private readonly IRecordSourceCheckService _checks;

    public RecordsImportController(
        IEnumerable<IRecordSourceProvider> providers,
        IRecordDiffService diffService,
        IRecordQualityService quality,
        IEnumerable<IRecordSourceLinksProvider> links,
        IRecordCountriesProvider countries,
        IRecordCountryRunQueue runs,
        IRecordSourceCheckService checks)
    {
        _providers = providers.ToDictionary(p => p.Source, StringComparer.OrdinalIgnoreCase);
        _diffService = diffService;
        _quality = quality;
        _links = links.ToList();
        _countries = countries;
        _runs = runs;
        _checks = checks;
    }

    [HttpGet("source-status")]
    public async Task<IActionResult> GetSourceStatus()
        => Ok(await _diffService.GetSourceStatusAsync());

    /// <summary>
    /// Что именно скачает Fetch у этого источника: ссылки на PDF-справочники, найденные на его
    /// странице-оглавлении («שיאי ישראל» у isr.org.il, «Masters Records» у World Aquatics).
    /// Ходит в сеть, поэтому недоступность источника — не 500, а мягкий ответ с текстом
    /// ошибки: карточка в UI просто не покажет список файлов.
    /// </summary>
    [HttpGet("links")]
    public async Task<IActionResult> GetLinks([FromQuery] string source)
    {
        var provider = _links.FirstOrDefault(
            p => p.Sources.Contains(source ?? "", StringComparer.OrdinalIgnoreCase));
        if (provider == null)
            return NotFound(new { error = $"У источника '{source}' нет страницы-оглавления." });

        try
        {
            var links = await provider.GetLinksAsync(HttpContext.RequestAborted);
            return Ok(new { pageUrl = provider.PageUrl, links });
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            return Ok(new { pageUrl = provider.PageUrl, links = Array.Empty<object>(), error = ex.Message });
        }
    }

    /// <summary>
    /// Сверка справочника рекордов с нашими протоколами (docs/plans/records-quality-plan.md).
    /// Пересчитывает Sys_RecordVerifications целиком.
    ///
    /// ⚠ «Не найдено» — не приговор источнику: протоколы загружены не за все годы.
    /// </summary>
    [HttpPost("verify")]
    public async Task<IActionResult> Verify()
        => Ok(await _quality.VerifyAllAsync(HttpContext.RequestAborted));

    [HttpPost("fetch")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<IActionResult> Fetch(
        [FromForm] string source,
        [FromForm] IFormFile? primaryFile = null,
        [FromForm] IFormFile? secondaryFile = null,
        [FromForm] string? poolType = null)
    {
        if (!_providers.ContainsKey(source))
            return BadRequest(new { error = $"Неизвестный источник '{source}'. Доступны: {string.Join(", ", _providers.Keys)}" });

        var request = new RecordSourceRequest(
            source,
            primaryFile?.OpenReadStream(),
            primaryFile?.FileName,
            secondaryFile?.OpenReadStream(),
            secondaryFile?.FileName,
            poolType);

        // Fetch — это проверка источника: пишет строку журнала (records-freshness-plan U2),
        // и файл, загруженный руками, тоже — это то, что источник сказал.
        var check = await _checks.CheckAsync(source, request, HttpContext.RequestAborted);
        if (check.Diff is null)
            return StatusCode(502, new { error = $"Источник не отдал данные: {check.Error}" });

        return Ok(check.Diff);
    }

    /// <summary>
    /// «Проверить все источники» (U2): по очереди fetch + dry-run дифф каждого, в журнал.
    /// Ничего не применяет. Долгий запрос — World Aquatics отвечает до полутора минут на отчёт.
    /// </summary>
    [HttpPost("check-all")]
    public async Task<IActionResult> CheckAll([FromServices] IJobRunStore jobRuns)
    {
        var startedAt = DateTime.UtcNow;
        var results = await _checks.CheckAllAsync(HttpContext.RequestAborted);

        // Кнопка — тот же прогон, что у расписания records-check: пишем его в Sys_JobRuns, чтобы
        // ночной джоб не повторил проверку сразу после ручной и прогон был виден в /Admin/Jobs.
        await jobRuns.RecordAsync(new JobRunRecord(JobNames.RecordsCheck, JobTriggers.Manual, startedAt,
            DateTime.UtcNow, Success: true, JobRunSummaries.RecordsCheck(results), null, null),
            HttpContext.RequestAborted);

        return Ok(results.Select(r => new
        {
            r.Source, r.CheckId, r.Outcome, r.CheckedAt, r.Error,
            added = r.Diff?.AddedCount, changed = r.Diff?.ChangedCount,
            missing = r.Diff?.MissingInSourceCount, diffId = r.Diff?.DiffId,
        }));
    }

    /// <summary>
    /// «Применить все (кроме сомнительных)»: проверка всех источников, затем применение по порядку
    /// World Aquatics → федерация. Сомнительные строки не пишутся (остаются в диффе до ручного
    /// Apply). Хоть один источник не скачался — ничего не применяется (<c>aborted</c>). Запрос долгий,
    /// как <see cref="CheckAll"/>.
    /// </summary>
    [HttpPost("apply-all")]
    public async Task<IActionResult> ApplyAll(
        [FromServices] IJobRunStore jobRuns, [FromServices] ILogger<RecordsImportController> logger)
    {
        var startedAt = DateTime.UtcNow;
        var result = await _checks.ApplyAllAsync(HttpContext.RequestAborted);

        var skipped = result.Sources.Sum(s => s.SkippedSuspicious);
        var summary = result.Aborted
            ? "прервано: не скачался " + string.Join(", ", result.Sources.Where(s => s.Outcome == "failed").Select(s => s.Source))
            : "применено: " + string.Join(", ", result.Sources.Select(s => $"{s.Source} {s.Applied}"))
              + (skipped > 0 ? $"; сомнительных пропущено {skipped}" : "")
              + (result.Warning != null ? "; " + result.Warning : "");

        // Проверка состоялась — пишем под records-check, чтобы ночной джоб не повторял её сразу.
        await jobRuns.RecordAsync(new JobRunRecord(JobNames.RecordsCheck, JobTriggers.Manual, startedAt,
            DateTime.UtcNow, Success: !result.Aborted, summary, null, null),
            HttpContext.RequestAborted);

        logger.LogInformation("Records apply-all by {Admin}: {Summary}",
            User.Identity?.Name ?? "unknown", summary);

        return Ok(new
        {
            aborted = result.Aborted,
            warning = result.Warning,
            sources = result.Sources.Select(s => new
            {
                s.Source, s.Outcome, s.Error, s.Added, s.Changed, s.Applied,
                s.SkippedSuspicious, s.CandidatesCreated, s.ProtectedCount,
            }),
        });
    }

    /// <summary>Свежесть по каждому источнику: проверено / исход / ждёт Apply / пора проверить.</summary>
    [HttpGet("freshness")]
    public async Task<IActionResult> GetFreshness()
        => Ok(await _checks.GetFreshnessAsync(HttpContext.RequestAborted));

    /// <summary>
    /// Национальные рекорды медленнее мирового своего же пловца (решение Влада 07.12.2026) —
    /// список под «Прогнать все страны». Тот же запрос, что проверка данных
    /// <c>records.country-slower-than-own-wr</c>, только живой, без ожидания прогона реестра.
    /// </summary>
    [HttpGet("countries/behind-world")]
    public async Task<IActionResult> GetCountriesBehindWorld([FromServices] ICountryRecordsBehindWorldQuery query)
        => Ok(await query.ListAsync(HttpContext.RequestAborted));

    /// <summary>
    /// Строка состояния дашборда «ждём национальные / можно брать» (решение Влада 11.12.2026):
    /// живой список ожидающих + итог последней пробы из подробностей прогона records-check.
    /// Правило и тексты — <see cref="RecordsWaitingStatus"/>.
    /// </summary>
    [HttpGet("countries/waiting-status")]
    public async Task<IActionResult> GetCountriesWaitingStatus(
        [FromServices] ICountryRecordsBehindWorldQuery query, [FromServices] IJobRunStore jobRuns)
    {
        var ct = HttpContext.RequestAborted;
        var behind = await query.ListWaitingAsync(ct); // без принятых «как есть»
        var lastProbe = await jobRuns.GetLatestWithDetailsAsync(JobNames.RecordsCheck, ct);
        return Ok(RecordsWaitingStatus.Evaluate(behind, RecordsWaitingProbeDetails.Parse(lastProbe?.Details)));
    }

    /// <summary>
    /// Страны источника для выбора в админке (11.1.1): 235 реальных, псевдо-сборные отсеяны.
    /// Ходит в сеть, поэтому недоступность источника — мягкий ответ с текстом ошибки, как у
    /// ссылок isr.org.il: список стран не должен ронять страницу целиком.
    /// </summary>
    [HttpGet("countries")]
    public async Task<IActionResult> GetCountries()
    {
        try
        {
            var countries = await _countries.GetCountriesAsync(HttpContext.RequestAborted);
            return Ok(new { countries, skipped = RecordCountryRun.SkippedCode });
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            return Ok(new { countries = Array.Empty<RecordCountryDto>(), error = ex.Message });
        }
    }

    /// <summary>
    /// Запустить прогон по странам (11.1.2). Отвечает сразу: 470 файлов качаются час-два,
    /// ход прогона смотреть через <see cref="GetCountryRun"/>, применять — обычным Apply по
    /// <c>DiffId</c> из результата.
    ///
    /// Пустой список кодов — все страны источника. Израиль в прогон не попадает никогда
    /// (инвариант 2 плана): его обновляет только <c>--records-refresh</c>.
    /// </summary>
    [HttpPost("countries/run")]
    public IActionResult StartCountryRun([FromBody] RecordCountryRunRequest? request)
        => Ok(new { runId = _runs.Enqueue(request?.Codes) });

    /// <summary>Ход прогона: сколько стран пройдено, кто упал, готов ли дифф.</summary>
    [HttpGet("countries/run/{runId:guid}")]
    public IActionResult GetCountryRun(Guid runId)
        => _runs.GetStatus(runId) is { } status
            ? Ok(status)
            : NotFound(new { error = "Прогон не найден: он живёт в памяти процесса и теряется при рестарте." });

    [HttpPost("apply")]
    public async Task<IActionResult> Apply([FromBody] RecordDiffApplyRequest request)
    {
        // Через журнал: отмечает применённую проверку и не даёт применить устаревший дифф (U3).
        var result = await _checks.ApplyAsync(request, HttpContext.RequestAborted);
        if (!result.Success) return BadRequest(new { error = result.Error });

        // Подозрительные значения записаны как в источнике, но заведены в реестр кандидатами —
        // админ должен узнать об этом сразу, а не при следующем заходе на дашборд.
        var message = $"Применено: {result.AppliedCount}";
        if (result.CandidatesCreated > 0)
            message += $". В реестр спорных — кандидатов: {result.CandidatesCreated} (/Admin/Records?tab=issues)";
        // Защита оспоренного времени (И-25): молчать тут нельзя — «применено 0» при непустом
        // диффе иначе выглядит как сбой.
        if (result.ProtectedCount > 0)
            message += $". Защищено реестром (не перезаписано): {result.ProtectedCount}";
        return Ok(new
        {
            message,
            applied = result.AppliedCount,
            candidates = result.CandidatesCreated,
            protectedCount = result.ProtectedCount,
        });
    }
}
