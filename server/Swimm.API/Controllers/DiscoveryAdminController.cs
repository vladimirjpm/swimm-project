using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using System.Globalization;
using System.Text;

namespace Swimm.API.Controllers;

/// <summary>
/// Админ-API «входящих» автозабора isr.org.il (фаза 6): синхронизация списка, детали,
/// «затянуть» (PDF из loglig → превью существующего парсера → импорт через очередь).
/// </summary>
[ApiController]
[Route("api/admin/discovery")]
[Authorize(Roles = "Admin")]
[AutoValidateAntiforgeryToken]
public class DiscoveryAdminController : ControllerBase
{
    private readonly ICompetitionDiscoveryService _discovery;
    private readonly IDiscoveryPreviewService _previews;
    private readonly IResultSourceProvider _sourceProvider;
    private readonly ISwimmerNameSyncService _nameSync;
    private readonly IImportJobQueue _jobs;
    private readonly IImportService _import;
    private readonly IImportRecordPreviewService _recordPreview;
    private readonly IOfficialClubStandingService _clubStandings;
    private readonly IPointRulesAdminRepository _rules;
    private readonly IRegulationFetchService _regulationFetch;
    private readonly IBulkPullService _bulkPull;
    private readonly IPreviewRecordCheckService _recordCheck;
    private readonly ILogligStampService _logligStamp;
    private readonly IAdminAuditService _audit;
    private readonly IStartListPullService _startList;
    private readonly IMeetInfoAdminService _meetInfo;
    private readonly IJobRunStore _jobRuns;
    private readonly ILogger<DiscoveryAdminController> _logger;

    public DiscoveryAdminController(
        ICompetitionDiscoveryService discovery,
        IDiscoveryPreviewService previews,
        IResultSourceProvider sourceProvider,
        ISwimmerNameSyncService nameSync,
        IImportJobQueue jobs,
        IImportService import,
        IImportRecordPreviewService recordPreview,
        IOfficialClubStandingService clubStandings,
        IPointRulesAdminRepository rules,
        IRegulationFetchService regulationFetch,
        IBulkPullService bulkPull,
        IPreviewRecordCheckService recordCheck,
        ILogligStampService logligStamp,
        IAdminAuditService audit,
        IStartListPullService startList,
        IMeetInfoAdminService meetInfo,
        IJobRunStore jobRuns,
        ILogger<DiscoveryAdminController> logger)
    {
        _discovery = discovery;
        _previews = previews;
        _sourceProvider = sourceProvider;
        _nameSync = nameSync;
        _jobs = jobs;
        _import = import;
        _recordPreview = recordPreview;
        _clubStandings = clubStandings;
        _rules = rules;
        _regulationFetch = regulationFetch;
        _bulkPull = bulkPull;
        _recordCheck = recordCheck;
        _logligStamp = logligStamp;
        _audit = audit;
        _startList = startList;
        _meetInfo = meetInfo;
        _jobRuns = jobRuns;
        _logger = logger;
    }

    [HttpGet("list")]
    public async Task<IActionResult> GetList(CancellationToken ct)
        => Ok(await _discovery.GetAllAsync(ct));

    [HttpPost("sync")]
    public async Task<IActionResult> Sync([FromQuery] int? year, CancellationToken ct = default)
    {
        // year — сезон isr.org.il (cYear); null = текущий. Ограничение — здравый диапазон,
        // чтобы случайный ?year=1 не гонял чужой прод впустую.
        if (year is not null and (< 2000 or > 2100))
            return BadRequest(new { error = "Сезон вне диапазона 2000–2100." });
        var startedAt = DateTime.UtcNow;
        var seasonPrefix = year is null ? "" : $"сезон {year}: ";
        try
        {
            var result = await _discovery.SyncAsync(year, ct);
            var run = new JobRunRecord(JobNames.Discovery, JobTriggers.Manual, startedAt, DateTime.UtcNow,
                Success: true, seasonPrefix + JobRunSummaries.Discovery(result), Error: null,
                Details: JobRunDetails.Discovery(result));
            // Текущий сезон проверен руками — это тот же успех, что у фона (В12): иначе фоновое
            // расписание тут же сходило бы на сайт второй раз. Прошлый сезон (year) — другой
            // список: только строка истории, расписание не сдвигаем.
            if (year is null)
                await _jobRuns.RecordAsync(run, ct);
            else
                await _jobRuns.AppendLogAsync(run, ct);
            return Ok(result);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException)
        {
            // B4: ошибка вёрстки/сети — явным текстом в админку, не тихий ноль.
            _logger.LogWarning(ex, "Discovery sync failed");
            // В историю — да (/Admin/Jobs), в расписание — нет: упавшая кнопка не должна
            // переводить фон на «повтор через час».
            await _jobRuns.AppendLogAsync(new JobRunRecord(JobNames.Discovery, JobTriggers.Manual, startedAt,
                DateTime.UtcNow, Success: false, Summary: year is null ? null : $"сезон {year}", ex.Message), ct);
            return StatusCode(502, new { error = ex.Message });
        }
    }

    [HttpPost("{id:int}/details")]
    public async Task<IActionResult> RefreshDetails(int id, CancellationToken ct)
    {
        var dto = await _discovery.RefreshDetailsAsync(id, ct);
        return dto is null ? NotFound(new { error = "Запись не найдена" }) : Ok(dto);
    }

    /// <summary>
    /// Затянуть стартовый протокол (docs/plans/start-list-plan.md, шаг С5). id — как у соседей,
    /// Sys_DiscoveredCompetitions.Id; идентичность самого забора — OrgCompId. Статус empty
    /// (посев не сделан / нет loglig-id) — ожидаемое состояние источника, не ошибка.
    /// </summary>
    [HttpPost("{id:int}/start-list")]
    public async Task<IActionResult> PullStartList(int id, CancellationToken ct)
    {
        var orgCompId = await _discovery.GetOrgCompIdAsync(id, ct);
        if (orgCompId is null) return NotFound(new { error = "Запись не найдена" });

        var report = await _startList.PullAsync(orgCompId.Value, ct);
        return Ok(report);
    }

    /// <summary>
    /// Стартовый протокол из PDF общего листа дня («SL»), который админ скачал в браузере
    /// (09.12.2026: страницы loglig.com:2053 отвечают нашему клиенту 429). Сеть не трогается;
    /// ответ — тот же отчёт, что у забора. Файл не разобрался — 400 с текстом причины.
    /// </summary>
    [HttpPost("{id:int}/start-list/pdf")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<IActionResult> ImportStartListPdf(
        int id, [FromForm] IFormFile file, [FromServices] IStartListPdfParser parser, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "PDF стартового листа не приложен" });

        var orgCompId = await _discovery.GetOrgCompIdAsync(id, ct);
        if (orgCompId is null) return NotFound(new { error = "Запись не найдена" });

        byte[] bytes;
        await using (var stream = file.OpenReadStream())
        using (var ms = new MemoryStream())
        {
            await stream.CopyToAsync(ms, ct);
            bytes = ms.ToArray();
        }

        LogligStartListPdfDto sheet;
        try
        {
            sheet = parser.Parse(bytes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Битый PDF у PdfPig — своё исключение, не InvalidOperationException; любое здесь — «файл не тот».
            _logger.LogWarning(ex, "Стартовый лист из PDF ({OrgCompId}): «{File}» не разобрался", orgCompId, file.FileName);
            return BadRequest(new { error = $"Файл «{file.FileName}» не разобрался: {ex.Message}" });
        }

        var report = await _startList.ImportSheetPdfAsync(orgCompId.Value, sheet, ct);
        return Ok(report);
    }

    /// <summary>
    /// Справка о старте (шаг Т1): чемпионат + разминка по дням. Читается редактором в
    /// модале «Разминка» на строке соревнования.
    /// </summary>
    [HttpGet("{id:int}/meet-info")]
    [IgnoreAntiforgeryToken] // GET, мутаций нет
    public async Task<IActionResult> GetMeetInfo(int id, CancellationToken ct)
    {
        var orgCompId = await _discovery.GetOrgCompIdAsync(id, ct);
        if (orgCompId is null) return NotFound(new { error = "Запись не найдена" });

        var info = await _meetInfo.GetAsync(orgCompId.Value, ct);
        return info is null ? NotFound(new { error = "Соревнование неизвестно" }) : Ok(info);
    }

    /// <summary>
    /// Сохранить справку. Пишутся ТОЛЬКО ручные поля: время разминки и переопределение
    /// флага «чемпионат». Сам флаг ставит забор по регламенту — сюда он не приходит,
    /// иначе следующий же перезабор затёр бы решение админа.
    /// </summary>
    [HttpPost("{id:int}/meet-info")]
    public async Task<IActionResult> SaveMeetInfo(
        int id, [FromBody] MeetInfoSaveRequest request, CancellationToken ct)
    {
        var orgCompId = await _discovery.GetOrgCompIdAsync(id, ct);
        if (orgCompId is null) return NotFound(new { error = "Запись не найдена" });

        var info = await _meetInfo.SaveAsync(orgCompId.Value, request, ct);
        return info is null ? NotFound(new { error = "Соревнование неизвестно" }) : Ok(info);
    }

    [HttpPost("{id:int}/status")]
    public async Task<IActionResult> SetStatus(int id, [FromBody] SetStatusRequest request, CancellationToken ct)
        => await _discovery.SetStatusAsync(id, request.Status, ct)
            ? Ok(new { ok = true })
            : BadRequest(new { error = "Запись не найдена или статус неизвестен" });

    /// <summary>Правка вида спорта строки: эвристика по названию иногда промахивается.</summary>
    [HttpPost("{id:int}/discipline")]
    public async Task<IActionResult> SetDiscipline(int id, [FromBody] SetDisciplineRequest request, CancellationToken ct)
        => await _discovery.SetDisciplineAsync(id, request.Discipline, ct)
            ? Ok(new { ok = true })
            : BadRequest(new { error = "Запись не найдена или дисциплина неизвестна" });

    /// <summary>Скачать PDF-протокол вручную (для существующего Import-флоу или глазами посмотреть).</summary>
    [HttpGet("{id:int}/pdf")]
    [IgnoreAntiforgeryToken] // GET-скачивание файла; мутаций нет
    public async Task<IActionResult> DownloadPdf(int id, [FromQuery] string language = "he", CancellationToken ct = default)
    {
        var p = await _previews.FetchProtocolAsync(id, language, refreshIfMissing: false, ct);
        if (p.Pdf is null) return BadRequest(new { error = p.Error });
        return File(p.Pdf, "application/pdf", p.FileName);
    }

    /// <summary>«Затянуть»: скачать оба PDF из loglig (HE + EN) и прогнать через парсер → превью.
    /// Вся работа — в <see cref="IDiscoveryPreviewService"/>: её же зовёт пакетный забор.</summary>
    [HttpPost("{id:int}/preview")]
    public async Task<IActionResult> Preview(int id, CancellationToken ct = default)
    {
        var p = await _previews.PreviewAsync(id, ct);
        if (p.Error != null) return BadRequest(new { error = p.Error });
        return Ok(DiscoveryPreviewResponse.Build(p));
    }

    public sealed record EmptySourceRequest(bool Empty);

    /// <summary>
    /// Пометить/снять вручную «у соревнования нет протокола». Нужно для случаев, когда PDF
    /// пуст не навсегда или наоборот — админ знает, что протокола не будет.
    /// </summary>
    [HttpPost("{id:int}/empty-source")]
    public async Task<IActionResult> SetEmptySource(int id, [FromBody] EmptySourceRequest request, CancellationToken ct = default)
    {
        var by = User.Identity?.Name ?? "admin";
        if (!await _discovery.SetEmptySourceAsync(id, request.Empty, by, ct))
            return NotFound(new { error = $"Строка входящих {id} не найдена" });

        return Ok(new { id, request.Empty });
    }

    /// <summary>
    /// Ленивая проверка подозрительных заплывов превью по карточкам loglig: то ли это время,
    /// что напечатано в протоколе. Отдельным запросом, а не внутри превью — карточки тянутся
    /// по одной на пловца, и разбор из-за них ждать не должен.
    /// </summary>
    [HttpPost("preview/{previewId:guid}/record-check")]
    public async Task<IActionResult> RecordCheck(Guid previewId, CancellationToken ct = default)
        => Ok(await _recordCheck.CheckAsync(previewId, ct));

    public sealed record StampLogligRequest(int OrgCompId);

    /// <summary>
    /// Проставить пловцам соревнования loglig-id из его же протокола (по имени и году). После импорта
    /// не идёт с 08.12.2026 (привязка — Р132 в шаге игроков по строкам); кнопка — ручной догон старых стартов:
    /// их сотня, а привязок в базе меньше сотни на 5.5 тысяч пловцов.
    /// </summary>
    [HttpPost("stamp-loglig")]
    public async Task<IActionResult> StampLoglig([FromBody] StampLogligRequest request, CancellationToken ct)
    {
        var report = await _logligStamp.StampFromProtocolAsync(request.OrgCompId, ct);

        if (report.Stamped > 0)
            await _audit.LogAsync("swimmer.stamp-loglig", "Competition", request.OrgCompId.ToString(),
                $"compID {request.OrgCompId}: {report.Message}",
                new { request.OrgCompId, report.Stamped, report.AlreadyLinked, report.NotFound, report.Skipped }, ct);

        return Ok(report);
    }

    // ── Пакетное затягивание (docs/plans/bulk-pull-plan.md) ───────────────────

    public sealed record BulkPullStartRequest(int[] Ids, bool IncludeChampionships = false);

    /// <summary>
    /// Затянуть пачкой всё, что видно в текущей выборке фильтров. Работа фоновая: ответ
    /// отдаёт batchId, дальше панель поллит состояние.
    /// </summary>
    [HttpPost("bulk-pull")]
    public async Task<IActionResult> BulkPull([FromBody] BulkPullStartRequest request, CancellationToken ct)
    {
        if (request.Ids is null || request.Ids.Length == 0)
            return BadRequest(new { error = "Список пуст — нечего затягивать." });
        // Сервер не обрезает молча: кнопка страницы берёт не больше потолка (BulkPullSelection).
        if (request.Ids.Distinct().Count() > _bulkPull.MaxBatchSize)
            return BadRequest(new { error = $"Больше {_bulkPull.MaxBatchSize} строк за раз нельзя — остальное следующим заходом." });

        var batch = await _bulkPull.StartAsync(request.Ids, request.IncludeChampionships, ct);

        await _audit.LogAsync("competition.bulk-pull", "DiscoveredCompetition", null,
            $"Пакетное затягивание: {batch.Total} строк"
            + (request.IncludeChampionships ? " (включая чемпионаты)" : "")
            + (batch.SkippedChampionships.Count > 0 ? $", исключено чемпионатов: {batch.SkippedChampionships.Count}" : ""),
            new { batch.BatchId, batch.Total, request.IncludeChampionships, batch.SkippedChampionships }, ct);

        return Accepted(batch);
    }

    /// <summary>Состояние пачки — поллинг панели.</summary>
    [HttpGet("bulk-pull/{batchId:guid}")]
    [IgnoreAntiforgeryToken] // GET-чтение статуса, мутаций нет
    public IActionResult BulkPullStatus(Guid batchId)
    {
        var batch = _bulkPull.GetStatus(batchId);
        return batch is null
            ? NotFound(new { error = "Пачка не найдена — возможно, приложение перезапускалось. Затяните заново." })
            : Ok(batch);
    }

    public sealed record BulkImportRequest(Guid BatchId, int[] Ids);

    /// <summary>
    /// Импортировать отмеченные строки пачки. Категория всем одна (results-8-99),
    /// перезапись и удаление лишнего не применяются никогда.
    /// </summary>
    [HttpPost("bulk-import")]
    public async Task<IActionResult> BulkImport([FromBody] BulkImportRequest request, CancellationToken ct)
    {
        if (request.Ids is null || request.Ids.Length == 0)
            return BadRequest(new { error = "Не отмечено ни одной строки." });

        var result = await _bulkPull.ImportAsync(request.BatchId, request.Ids, ct);

        // Основания решений (цитаты регламента) уезжают в аудит: в пачке галочки ставятся
        // автоматически, и проверить «почему» должно быть можно постфактум.
        var batch = _bulkPull.GetStatus(request.BatchId);
        var imported = batch?.Rows.Where(r => request.Ids.Contains(r.DiscoveredId)).Select(r => new
        {
            r.DiscoveredId, r.OrgCompId, r.Name, verdict = r.Verdict.ToString(),
            r.HasMedals, r.RegulationUrl, r.PointRuleClubsId, r.RegulationFindings
        }).ToList();

        await _audit.LogAsync("competition.bulk-import", "DiscoveredCompetition", null,
            $"Пакетный импорт: в очередь {result.Queued}"
            + (result.Skipped.Count > 0 ? $", пропущено {result.Skipped.Count}" : ""),
            new { request.BatchId, result.Queued, result.Skipped, rows = imported }, ct);

        return Ok(result);
    }

    public sealed record RegulationRequest(int? DiscoveredId, int? OrgCompId);

    /// <summary>
    /// Забрать регламент (תקנון) САМИ и разобрать — без файла от админа.
    ///
    /// Регламент лежит не на isr.org.il, а на loglig: на странице соревнования стоит ссылка
    /// «תקנון» → <c>ShowLeagueDoc/{docId}</c> (PDF). Поэтому вход — loglig-id из «входящих»;
    /// у соревнования, которого нет во «входящих» (PDF-импорт), взять его неоткуда — там
    /// остаётся загрузка файла руками.
    /// </summary>
    [HttpPost("regulation")]
    public async Task<IActionResult> Regulation([FromBody] RegulationRequest request, [FromServices] IRegulationStore regulations,
        CancellationToken ct = default)
    {
        var rows = await _discovery.GetAllAsync(ct);
        var row = request.DiscoveredId is int did
            ? rows.FirstOrDefault(d => d.Id == did)
            : rows.FirstOrDefault(d => d.OrgCompId == request.OrgCompId);

        if (row is null)
            return NotFound(new { error = "Соревнования нет во «входящих» — регламент можно только приложить файлом." });

        if (row.LogligId is not int logligId)
            return BadRequest(new { error = "У строки ещё не загружены детали (нет loglig-id) — нажмите «Затянуть» или «Обновить»." });

        // Найденный разбор сохраняется (IRegulationStore, 09.12.2026): пачка и results-auto возьмут его без loglig.
        var fetched = await regulations.FetchAsync(row.OrgCompId, logligId, ct);
        return RegulationResult(fetched);
    }

    /// <summary>
    /// Регламент из PDF, скачанного в браузере (09.12.2026: loglig.com:2053 отвечает нашему клиенту 429).
    /// Разбор сохраняется по compID — шаг «§ Регламент», пачка и results-auto берут его без loglig.
    /// </summary>
    [HttpPost("{id:int}/regulation/pdf")]
    [RequestSizeLimit(20 * 1024 * 1024)]
    public async Task<IActionResult> RegulationPdf(int id, [FromForm] IFormFile file, [FromServices] IRegulationStore regulations,
        CancellationToken ct = default)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "PDF регламента не приложен" });

        var orgCompId = await _discovery.GetOrgCompIdAsync(id, ct);
        if (orgCompId is not int compId) return NotFound(new { error = "Запись не найдена" });

        using var ms = new MemoryStream();
        await using (var stream = file.OpenReadStream()) await stream.CopyToAsync(ms, ct);
        var result = await regulations.UploadAsync(compId, ms.ToArray(), file.FileName, ct);
        if (result.Found)
            await _audit.LogAsync("discovery.regulation-pdf", "DiscoveredCompetition", id.ToString(),
                $"регламент compID {compId} из PDF «{file.FileName}»: {RegulationSources.Summary(result.Analysis!)}",
                new { OrgCompId = compId, file.FileName }, ct);
        return RegulationResult(result, file.FileName);
    }

    private IActionResult RegulationResult(RegulationFetchDto fetched, string? fileName = null)
    {
        if (!fetched.Found)
            return BadRequest(new { error = fetched.Error, url = fetched.Url });

        var a = fetched.Analysis!;
        return Ok(new
        {
            url = fetched.Url,
            hasMedals = a.HasMedals,
            hasClubStanding = a.HasClubStanding,
            isChampionship = a.IsChampionship,
            hasClubDivisions = a.HasClubDivisions,
            findings = a.Findings,
            source = fetched.Source,
            caption = RegulationSources.Caption(a, fetched.Source, fileName, fetched.CheckedAt)
        });
    }

    /// <summary>«Синхронизировать языки»: скачать оба PDF, склеить пару и дозаполнить
    /// EN/HE-имена пловцов в БД по уже импортированным результатам (без переимпорта).</summary>
    [HttpPost("{id:int}/sync-languages")]
    public async Task<IActionResult> SyncLanguages(int id, CancellationToken ct = default)
    {
        // Ошибки пишем в LastError записи — тост в админке живёт секунды, строка таблицы — нет.
        _logger.LogInformation("Discovery sync-languages: старт (id={Id})", id);

        var he = await _previews.FetchProtocolAsync(id, "he", refreshIfMissing: true, ct);
        if (he.Pdf is null) return await SyncFailedAsync(id, $"HE-протокол недоступен: {he.Error}", ct);
        var en = await _previews.FetchProtocolAsync(id, "en", refreshIfMissing: false, ct);
        if (en.Pdf is null) return await SyncFailedAsync(id, $"EN-экспорт недоступен: {en.Error}", ct);
        var (pdfHe, fileNameHe) = (he.Pdf, he.FileName);
        var (pdfEn, fileNameEn) = (en.Pdf, en.FileName);

        ParsedCompetition parsed;
        try
        {
            using var ms = new MemoryStream(pdfHe);
            using var msEn = new MemoryStream(pdfEn);
            parsed = await _sourceProvider.ParseAsync(new ResultSourceRequest(
                ms, fileNameHe, "IsrOrg",
                IsAward: false, PoolType: null,
                SecondaryStream: msEn, SecondaryFileName: fileNameEn, ExtraFiles: null,
                Country: null, Language: "he"));
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("No competitions found in PDF (language=") && pdfHe.Length == pdfEn.Length)
        {
            // Обе культуры отдали один и тот же файл (размер совпадает до байта, отличаются
            // только метаданные) — отдельной второй версии на loglig не существует
            // (Maccabiah-кейс). Это не ошибка, синхронизировать нечего.
            _logger.LogInformation("Discovery sync-languages: протокол одноязычный (id={Id})", id);
            await _discovery.AddLanguagesAsync(id, ["he"], ct);
            await _discovery.SetLastErrorAsync(id, null, ct);
            return Ok(new
            {
                monolingual = true,
                message = "Второй языковой версии протокола на loglig нет (обе культуры отдают один файл) — синхронизировать нечего."
            });
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("No competitions found in PDF (language="))
        {
            // Файлы разные (EN-версия существует), но парсер не распознал формат одной из
            // сторон — например, EN-ветка не знает мастерс-заголовки. Честная ошибка.
            return await SyncFailedAsync(id,
                $"EN-версия на loglig есть (файлы разного размера), но парсер не распознал её формат: {FirstLine(ex.Message)}", ct);
        }
        catch (InvalidOperationException ex)
        {
            return await SyncFailedAsync(id, $"Склейка HE+EN пары не удалась: {ex.Message}", ct);
        }

        var summary = await _nameSync.SyncFromResultsJsonAsync(parsed.ResultsJson, ct);
        await _discovery.AddLanguagesAsync(id, ["he", "en"], ct);
        await _discovery.SetLastErrorAsync(id, null, ct);
        _logger.LogInformation(
            "Discovery sync-languages: готово (id={Id}) — в протоколе {Total}, EN дозаполнено {Filled}, канонизировано {Canonized}, полных {Complete}, не найдено {NotFound}",
            id, summary.SwimmersInProtocol, summary.EnNamesFilled, summary.Canonized,
            summary.AlreadyComplete, summary.NotFound);
        return Ok(summary);
    }

    /// <summary>Первая строка сообщения парсера — без многостраничного DEBUG LOG.</summary>
    private static string FirstLine(string message)
    {
        var idx = message.IndexOf('\n');
        return idx > 0 ? message[..idx].TrimEnd() : message;
    }

    private async Task<IActionResult> SyncFailedAsync(int id, string error, CancellationToken ct)
    {
        _logger.LogWarning("Discovery sync-languages: ошибка (id={Id}): {Error}", id, error);
        await _discovery.SetLastErrorAsync(id, $"Синхр. языки: {error}", ct);
        return BadRequest(new { error });
    }

    /// <summary>Импорт превью в очередь (аналог import-parsed) + пометка записи imported.</summary>
    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] DiscoveryImportRequest request, CancellationToken ct)
    {
        var entry = _previews.GetEntry(request.PreviewId);
        if (entry == null)
            return NotFound(new { error = $"Превью не найдено или истекло ({_previews.EntryLifetime.TotalMinutes:0} мин)" });

        // Р124: разбор соседа-дня — не протокол этой строки. Обычный импорт положил бы его с compID
        // записи федерации; его импортирует только «Затянуть этот день» (свои перепроверки).
        if (entry.SiblingLogligId is int sibling)
            return BadRequest(new { error = $"Это превью дня-соседа loglig № {sibling} — импортируйте его кнопкой «Импортировать» в блоке «Затянуть этот день»." });

        _previews.RemoveEntry(request.PreviewId);

        // Правило клубных очков приезжает из превью: там оно подставлено по шкале
        // официального зачёта. Без него соревнование ушло бы на автоподбор по дате —
        // ровно так зимний чемпионат 2025 получил чужую шкалу (§10.3 плана).
        //
        // Опции собираем ВСЕГДА: кроме события и перезаписи в них теперь едут флаги
        // соревнования (медали, чемпионат, мастерс, «зачёт не ведётся», бассейн), а они
        // бывают заданы и без всего остального.
        var eventOptions = new ImportEventOptions(
            request.EventId, request.NewEventName, request.OverwriteExisting, request.DeleteMissing,
            request.PointRuleClubsId,
            IsAward: request.IsAward,
            IsChampionship: request.IsChampionship,
            IsMasters: request.IsMasters,
            ClubPointsDisabled: request.ClubPointsDisabled,
            PoolType: request.PoolType,
            AllowCollapsedProtocol: AllowsCollapsedProtocol(request, entry));

        // compID сайта — штампуется в Competition.OrgCompId для связи Discovery ↔ Competitions.
        var discoveredOrgCompId = (await _discovery.GetAllAsync(ct))
            .FirstOrDefault(d => d.Id == entry.DiscoveredId)?.OrgCompId;

        // Обход Р119 — в аудит до постановки в очередь: кто и на какой блок согласился. Это СОГЛАСИЕ,
        // а не результат: чем кончился импорт, видно в его журнале («⚠ Р119 обход» — если обход сработал).
        if (eventOptions.AllowCollapsedProtocol && entry.CollapsedProtocol is { } collapsed)
            await _audit.LogAsync("competition.import-collapsed-override", "DiscoveredCompetition",
                entry.DiscoveredId.ToString(),
                $"{Swimm.Application.Validation.CollapsedProtocolRule.OverrideMarker}: compID {discoveredOrgCompId} — " +
                $"разрешён обход Р119, импорт поставлен в очередь (файл одной датой {collapsed.FileDate}, " +
                $"{collapsed.FileRows} строк; затянутые дни — {collapsed.OtherDaysRows} строк) — «Я проверил — импортировать всё равно»",
                new
                {
                    entry.DiscoveredId, OrgCompId = discoveredOrgCompId, collapsed.FileDate, collapsed.FileRows,
                    collapsed.OtherDaysRows, collapsed.Days, request.EventId, request.OverwriteExisting
                }, ct);

        // Галочки «пометить сомнительным» из превью: адресуются порядковым номером строки
        // в разобранном файле (ImportRecordPreviewRow.RowIndex) и уезжают в сам payload
        // полем suspect_note — импорт положит такую строку сразу с ручной пометкой.
        var resultsJson = ImportPayloadSuspectFlags.Apply(entry.Parsed.ResultsJson, request.SuspectFlags);

        var jobId = _jobs.Enqueue(
            Encoding.UTF8.GetBytes(resultsJson),
            entry.FileName,
            request.CategoryKeys,
            eventOptions,
            entry.DiscoveredId,
            discoveredOrgCompId);

        // Статус imported проставляет фоновый обработчик после успешного завершения job (A1).
        return Accepted(new { jobId });
    }

    /// <summary>
    /// Завести правило клубных очков по шкале официального зачёта — прямо из превью, без
    /// похода в /Admin/PointsRules и повторного затягивания.
    ///
    /// Шкалу берём ИЗ КЭША ПРЕВЬЮ, а не из тела запроса: сервер уже снял её с loglig минуту
    /// назад, и сочинить её со стороны клиента быть не должно.
    /// </summary>
    [HttpPost("club-rule")]
    public async Task<IActionResult> CreateClubRule([FromBody] CreateClubRuleRequest request, CancellationToken ct)
    {
        var entry = _previews.GetEntry(request.PreviewId);
        if (entry == null)
            return NotFound(new { error = $"Превью не найдено или истекло ({_previews.EntryLifetime.TotalMinutes:0} мин)" });

        var probe = entry.ClubStanding;
        if (probe is null || !probe.HasStanding || probe.Scale.Count == 0)
            return BadRequest(new { error = "У этого соревнования нет официального зачёта со снятой шкалой" });

        if (probe.MatchedRuleId is int already)
            return BadRequest(new { error = $"Шкала уже совпадает с правилом #{already} — заводить новое незачем" });

        var scale = probe.Scale.OrderBy(p => p.Key).ToList();
        var version = string.IsNullOrWhiteSpace(request.Version)
            ? DiscoveryPreviewResponse.SuggestRuleVersion(scale, entry.Parsed)
            : request.Version.Trim();

        var year = DiscoveryPreviewResponse.ParseCompetitionYear(entry.Parsed);
        var name = entry.Parsed.Competitions.FirstOrDefault()?.Competition;

        var input = new PointRuleInputDto
        {
            Version = version,
            EffectiveFrom = new DateOnly(year ?? DateTime.UtcNow.Year, 1, 1),
            // Описание видно посетителю в попапе «Points system» — только по-английски.
            Description = $"Points scale taken from the official loglig club standings of {name}",
            Scope = "all",
            DefaultPoints = 0,
            MaxScoringPlace = scale[^1].Key,
            // ManualOnly обязателен: правило без него сразу входит в автоподбор и перехватывает
            // ВСЕ соревнования без явной привязки — этот баг мы уже ловили.
            ManualOnly = true,
            RelayMultiplier = 2,
            Entries = scale.Select(p => new PointRuleEntryDto { Place = p.Key, Points = p.Value }).ToList()
        };

        var result = await _rules.CreateAsync(PointRuleKind.Clubs, input);
        if (!result.Success) return BadRequest(new { error = result.Error });

        await _audit.LogAsync("pointrule.create", "PointRuleClubs", result.Id.ToString(),
            $"Правило «{version}» заведено из превью затягивания: шкала "
            + string.Join(",", scale.Select(p => p.Value)) + $" ({scale.Count} мест)");

        _logger.LogInformation("Discovery: заведено правило клубных очков {Version} (#{Id}) из превью",
            version, result.Id);
        return Ok(new { ruleId = result.Id, version });
    }

    public sealed record CreateClubRuleRequest(Guid PreviewId, string? Version);

    public sealed record SetStatusRequest(string Status);

    public sealed record SetDisciplineRequest(string Discipline);

    public sealed record DiscoveryImportRequest(
        Guid PreviewId,
        string[]? CategoryKeys,
        int? EventId,
        string? NewEventName,
        bool OverwriteExisting = false,
        bool DeleteMissing = false,
        IReadOnlyList<ImportSuspectFlag>? SuspectFlags = null,
        int? PointRuleClubsId = null,
        // Флаги соревнования из превью: null = «не трогать» (см. ImportEventOptions).
        bool? IsAward = null,
        bool? IsChampionship = null,
        bool? IsMasters = null,
        bool? ClubPointsDisabled = null,
        string? PoolType = null,
        // Р119: галочка «Я проверил — импортировать всё равно» под красным блоком превью.
        bool AllowCollapsedProtocol = false);

    /// <summary>
    /// Р119: обход свёрнутого протокола — только явная галочка И только когда у этого превью блок
    /// действительно был. Флаг без показанного блока не передаём: если база с тех пор изменилась и
    /// импорт найдёт свёрнутость сам, он откажет, как без галочки.
    /// </summary>
    internal static bool AllowsCollapsedProtocol(DiscoveryImportRequest request, DiscoveryPreviewEntry entry) =>
        request.AllowCollapsedProtocol && entry.CollapsedProtocol is not null;
}
