using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Application.Validation;
using Swimm.Infrastructure.Repositories;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// «Затянуть» строку входящих: PDF из loglig → парсер → превью рекордов и клубного зачёта.
/// Переехало сюда из <c>DiscoveryAdminController</c>, чтобы пакетный забор звал ТО ЖЕ САМОЕ,
/// а не свою копию (docs/plans/bulk-pull-plan.md, Б2).
/// </summary>
public class DiscoveryPreviewService : IDiscoveryPreviewService
{
    /// <summary>Признак мастерс-строки в JSON разбора — и строкой («"true"»), и булевым.</summary>
    internal static readonly Regex MastersFlagRx =
        new(@"""is_masters""\s*:\s*""?true""?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Сколько живёт отложенный разбор. Было 15 минут (одиночный поток: затянул — сразу
    /// импортировал), стало 60: в пакете два десятка строк тянутся минутами, и первый разбор
    /// не должен протухнуть, пока идёт последний.
    /// </summary>
    public TimeSpan EntryLifetime => TimeSpan.FromMinutes(60);

    private readonly ICompetitionDiscoveryService _discovery;
    private readonly ICompetitionDiscoveryProvider _provider;
    private readonly IResultSourceProvider _sourceProvider;
    private readonly IImportService _import;
    private readonly IImportRecordPreviewService _recordPreview;
    private readonly IOfficialClubStandingService _clubStandings;
    private readonly IRegulationFetchService _regulations;
    private readonly IRegulationStore? _regulationStore;
    private readonly ICategoryRepository _categories;
    private readonly IRelaySplitProvider _relaySplits;
    private readonly ICollapsedDaysFixer _collapsedDays;
    private readonly IVenuePoolService _venuePools;
    private readonly SwimmDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly ILogger<DiscoveryPreviewService> _logger;

    public DiscoveryPreviewService(
        ICompetitionDiscoveryService discovery,
        ICompetitionDiscoveryProvider provider,
        IResultSourceProvider sourceProvider,
        IImportService import,
        IImportRecordPreviewService recordPreview,
        IOfficialClubStandingService clubStandings,
        IRegulationFetchService regulations,
        ICategoryRepository categories,
        IRelaySplitProvider relaySplits,
        ICollapsedDaysFixer collapsedDays,
        IVenuePoolService venuePools,
        SwimmDbContext db,
        IMemoryCache cache,
        ILogger<DiscoveryPreviewService> logger,
        IRegulationStore? regulationStore = null)
    {
        _regulationStore = regulationStore;
        _discovery = discovery;
        _provider = provider;
        _sourceProvider = sourceProvider;
        _import = import;
        _recordPreview = recordPreview;
        _clubStandings = clubStandings;
        _regulations = regulations;
        _categories = categories;
        _relaySplits = relaySplits;
        _collapsedDays = collapsedDays;
        _venuePools = venuePools;
        _db = db;
        _cache = cache;
        _logger = logger;
    }

    public DiscoveryPreviewEntry? GetEntry(Guid previewId) =>
        _cache.TryGetValue(CacheKey(previewId), out DiscoveryPreviewEntry? entry) ? entry : null;

    public void RemoveEntry(Guid previewId) => _cache.Remove(CacheKey(previewId));

    /// <inheritdoc />
    public Task<DiscoveryPreviewResult> PreviewAsync(int discoveredId, CancellationToken ct = default) =>
        PreviewCoreAsync(discoveredId, sibling: null, ct);

    /// <inheritdoc />
    public Task<DiscoveryPreviewResult> PreviewSiblingAsync(int discoveredId, int siblingLogligId, CancellationToken ct = default) =>
        PreviewCoreAsync(discoveredId, siblingLogligId, ct);

    /// <param name="sibling">Р124: номер loglig соседа-дня вместо привязанного; null — обычное «Затянуть».
    /// У соседа запись федерации не трогается (пометка «нет протокола», языки — про её протокол).</param>
    private async Task<DiscoveryPreviewResult> PreviewCoreAsync(int discoveredId, int? sibling, CancellationToken ct)
    {
        var (pdfHe, fileNameHe, errorHe) = await FetchPdfAsync(discoveredId, "he", refreshIfMissing: sibling == null, ct, sibling);
        var (pdfEn, fileNameEn, _) = await FetchPdfAsync(discoveredId, "en", refreshIfMissing: false, ct, sibling);
        if (pdfHe is null && pdfEn is null)
            return DiscoveryPreviewResult.Failed(errorHe ?? "Протокол недоступен");

        // Основной файл — HE (канонические имена); EN вторым даёт LastNameEn/FirstNameEn.
        // Если HE недоступен (маловероятно) — парсим EN-only.
        var language = pdfHe != null ? "he" : "en";
        var primary = pdfHe ?? pdfEn!;
        var primaryName = pdfHe != null ? fileNameHe : fileNameEn;
        var languages = new List<string>();
        if (pdfHe != null) languages.Add("he");
        if (pdfEn != null) languages.Add("en");

        ParsedCompetition parsed;
        try
        {
            if (pdfHe != null)
            {
                // Пара HE + EN; не склеилась — HE-only (общее правило с консольным --repull).
                var pair = await ProtocolPairParser.ParseAsync(_sourceProvider, pdfHe, fileNameHe, pdfEn, fileNameEn);
                parsed = pair.Parsed;
                if (pair.PairError != null)
                {
                    // EN-имена добираются потом кнопкой «Синхр. языки» после починки.
                    _logger.LogWarning("Discovery: двуязычная пара не склеилась (id={Id}), парсим HE-only: {Error}",
                        discoveredId, pair.PairError);
                    languages.Remove("en");
                }
            }
            else
            {
                using var ms = new MemoryStream(primary);
                parsed = await _sourceProvider.ParseAsync(new ResultSourceRequest(
                    ms, primaryName, "IsrOrg", Language: language));
            }
        }
        catch (InvalidOperationException ex)
        {
            // «No competitions found in PDF» = у соревнования нет протокола (страница пустая).
            // Это не сбой, который стоит повторить, а факт «тянуть нечего» — помечаем строку,
            // чтобы её не пробовали затянуть снова и снова.
            if (sibling == null && LooksLikeEmptySource(ex.Message))
                await _discovery.SetEmptySourceAsync(discoveredId, true, UnifiedSiteInfo.EmptySourceByParse, ct);
            return DiscoveryPreviewResult.Failed(ex.Message);
        }

        if (parsed.ResultCount == 0)
        {
            // B4 — СБОЙ разбора, а не «тянуть нечего» (решение Влада, 23.11.2026): PDF скачан, парсер
            // отработал без исключения, но не собрал ни одного результата — вероятно, сменился формат.
            // Пометку «∅ нет протокола» НЕ ставим (иначе поломка парсера прячется в «закрыто»); уже
            // стоящую авто-пометку не трогаем — её снимает только удачный разбор ниже.
            // Настоящий пустой PDF — исключение «No competitions found» выше.
            return DiscoveryPreviewResult.Failed(
                "Парсер не распознал ни одного результата — формат протокола изменился? (B4)");
        }

        // Все строки — неявка (NS/DNS): соревнование не проводилось или результаты не внесены
        // (compID 14676). Протокола по сути нет — та же пометка, что у пустого PDF; снимется
        // сама, когда при следующем «Затянуть» в файле появится хоть одно время.
        if (NoStartProtocol.AllNoStart(parsed.ResultsJson))
        {
            if (sibling == null) await _discovery.SetEmptySourceAsync(discoveredId, true, UnifiedSiteInfo.EmptySourceByParse, ct);
            return DiscoveryPreviewResult.Failed(NoStartProtocol.Message(parsed.ResultCount));
        }

        // Разобралось — значит протокол всё-таки есть: снимаем прежнюю пометку «пусто»
        // (файл могли выложить позже, и строка не должна оставаться зачёркнутой навсегда).
        if (sibling == null)
        {
            await _discovery.SetEmptySourceAsync(discoveredId, false, UnifiedSiteInfo.EmptySourceByParse, ct);
            await _discovery.AddLanguagesAsync(discoveredId, languages, ct);
        }

        parsed = await AddRelaySplitsAsync(discoveredId, parsed, ct, sibling);
        parsed = await FixCollapsedDaysAsync(discoveredId, parsed, ct, sibling);

        // Официальный клубный зачёт: есть ли он и по какой шкале. Кладём В КЭШ вместе с превью —
        // из него потом заводится правило кнопкой, и второй поход в loglig (десяток запросов
        // ради той же шкалы) был бы лишним.
        var standingProbe = await ProbeClubStandingAsync(discoveredId, ct, sibling);

        // compID строки «Входящих» — то же сопоставление, что сделает импорт (Р118): без него
        // превью не узнаёт затянутый день с разошедшимся именем/бассейном, «Перезатянуть» не
        // взводит перезапись, а импорт находит день по compID и откатывается «Дублем».
        var orgCompId = await _discovery.GetOrgCompIdAsync(discoveredId, ct);
        var existingMatches = await _import.FindExistingCompetitionsAsync(parsed.Competitions, orgCompId);
        // «Имя → одно соревнование, compID → другое» и неоднозначная дата compID — админу в превью.
        var matchWarnings = existingMatches.Select(m => m.MatchWarning).OfType<string>().Distinct().ToList();
        if (matchWarnings.Count > 0)
            parsed = parsed with { Warnings = [.. parsed.Warnings, .. matchWarnings] };
        var existingCompetitionId = existingMatches.FirstOrDefault(m => m.ExistingCompetitionId != null)?.ExistingCompetitionId;

        // Р119: протокол свёрнут в одну дату, а дни этого compID уже затянуты другими датами (путь Б
        // по дням, e62) — импорт положил бы те же строки ещё раз. Тем же правилом, что импорт.
        // У соседа-дня (Р124) правило не считается: файл не из протокола этого compID, его одна дата —
        // законный недостающий день; дубль ловит сверка заплывов в SiblingDayPullService.
        var collapsed = sibling == null && orgCompId is int coc
            ? await CollapsedProtocolGuard.DetectAsync(
                _db, coc, parsed.Competitions.Select(c => c.Date), parsed.ResultCount, ct)
            : null;

        // Сколько рекордов побьёт файл (Б2). Считается ДО «Применить»: настоящий рекорд —
        // событие редкое, а десяток разом почти всегда значит, что протокол разобрался неверно.
        // Бассейн — тот, что превью предложит форме (регламент → справочник): в файле его нет,
        // и по умолчанию парсера «25m» летний чемпионат в Вингейте «бил» рекорды короткой воды
        // (compID 485, 06.12.2026). Поэтому флаги считаются ДО рекордов.
        var flags = await SuggestFlagsAsync(discoveredId, parsed, standingProbe, ct, sibling);
        var recordPreview = await _recordPreview.AnalyzeAsync(parsed.ResultsJson, ct, flags.PoolType);

        var previewId = Guid.NewGuid();
        _cache.Set(CacheKey(previewId),
            new DiscoveryPreviewEntry(parsed, primaryName, discoveredId, standingProbe, recordPreview, collapsed, sibling),
            EntryLifetime);

        return new DiscoveryPreviewResult(
            previewId, parsed, languages, existingCompetitionId, existingMatches, recordPreview,
            standingProbe, flags, CollapsedProtocol: collapsed);
    }

    /// <summary>
    /// Промежуточные эстафет — только у чемпионатов (решение Влада 19.09.2026): там эстафеты
    /// дают рекорды (первый этап засчитывается личным), и там организатор их публикует. На
    /// остальных стартах лишние десятки запросов к loglig ради пустых PDF не нужны.
    /// Сбой не роняет превью — протокол затягивается как раньше, причина уходит в предупреждения.
    /// </summary>
    private async Task<ParsedCompetition> AddRelaySplitsAsync(int discoveredId, ParsedCompetition parsed, CancellationToken ct, int? sibling = null)
    {
        var row = (await _discovery.GetAllAsync(ct)).FirstOrDefault(d => d.Id == discoveredId);
        // Имя ИЛИ галка соревнования в базе: у возрастных чемпионатов «ישראל» в имени нет.
        if (row == null || (sibling ?? row.LogligId) is not int logligId
            || !await CompetitionAdminRepository.ShouldFetchSplitsAsync(_db, row.Name, row.OrgCompId, ct))
            return parsed;
        if (!parsed.ResultsJson.Contains("\"is_relay\":true", StringComparison.Ordinal))
            return parsed;

        var outcome = await _relaySplits.EnrichAsync(logligId, parsed.ResultsJson, ct);
        _logger.LogInformation("Discovery {Id}: {Message}", discoveredId, outcome.Message);
        var enriched = parsed with { ResultsJson = outcome.ResultsJson };
        return outcome.IsNote
            ? enriched with { Notes = parsed.Notes.Append(outcome.Message).ToList() }
            : enriched with { Warnings = parsed.Warnings.Append(outcome.Message).ToList() };
    }

    /// <summary>
    /// Даты дисциплин многодневки из сетки loglig, если протокол схлопнул их в одну
    /// (docs/plans/multiday-split-plan.md, М3). Тот же круг стартов, что у эстафет, — чемпионаты:
    /// многодневные старты — они, а остальным лишний запрос к loglig ни к чему.
    ///
    /// Если в базе этот старт уже лежит ОДНИМ днём без события, импорт с разными датами положит
    /// второй день отдельным соревнованием, а строки первого дня в старом задвоит — говорим об
    /// этом прямо в предупреждениях: сначала <c>--split-days</c>.
    /// </summary>
    private async Task<ParsedCompetition> FixCollapsedDaysAsync(int discoveredId, ParsedCompetition parsed, CancellationToken ct, int? sibling = null)
    {
        var row = (await _discovery.GetAllAsync(ct)).FirstOrDefault(d => d.Id == discoveredId);
        if (row == null || (sibling ?? row.LogligId) is not int logligId
            || !await CompetitionAdminRepository.ShouldFetchSplitsAsync(_db, row.Name, row.OrgCompId, ct))
            return parsed;

        var fixedParsed = await _collapsedDays.FixAsync(logligId, parsed, ct);
        // Сосед-день (Р124) — один день по определению: несколько дат отвергнет его сервис, а
        // подсказка «сначала --split-days» про протокол записи федерации тут неверна.
        if (fixedParsed.Competitions.Count < 2 || sibling != null) return fixedParsed;

        var days = await CompetitionIdentity.ResolveDaysAsync(_db, row.OrgCompId, ct);
        if (days is [{ EventId: null } single])
            return fixedParsed with
            {
                Warnings = fixedParsed.Warnings.Append(
                    $"⚠ В базе этот старт лежит одним днём (#{single.Id}, {single.Date}) — сначала " +
                    $"--split-days {single.Id}, иначе строки первого дня задвоятся").ToList(),
            };
        return fixedParsed;
    }

    /// <summary>
    /// Что предложить проставить соревнованию: медали и чемпионат — из регламента (его мы
    /// теперь качаем сами), чемпионат ещё и по названию, мастерс — из разобранного файла,
    /// «зачёт не ведётся» — из пробы loglig, бассейн — из регламента, иначе из справочника по месту (П4; И-30: протокол loglig длину
    /// бассейна не пишет, а «25m» парсера — умолчание, а не распознавание).
    ///
    /// Раньше всё это ставилось руками ПОСЛЕ импорта, в панели строки, и про половину
    /// забывали. Сбой любого источника не роняет превью — флаг просто останется снятым.
    /// </summary>
    private async Task<CompetitionFlagSuggestion> SuggestFlagsAsync(
        int discoveredId, ParsedCompetition parsed, OfficialClubStandingProbe? standing, CancellationToken ct, int? sibling = null)
    {
        var row = (await _discovery.GetAllAsync(ct)).FirstOrDefault(d => d.Id == discoveredId);
        var reasons = new Dictionary<string, string>();

        RegulationFetchDto? regulation = null;
        if ((sibling ?? row?.LogligId) is int logligId)
        {
            try
            {
                // Сохранённый регламент заново не качаем (Влад, 11.12.2026): два запроса к :2053 за то, что уже лежит в
                // базе. Перечитать — кнопка «Проверить» шага «§ Регламент». Сосед-день (Р124) — чужой номер loglig, мимо хранилища.
                regulation = sibling is null && _regulationStore is not null && row is not null
                    ? await _regulationStore.GetOrFetchAsync(row.OrgCompId, logligId, ct)
                    : await _regulations.FetchAsync(logligId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Discovery: регламент для строки {Id} не прочитался", discoveredId);
            }
        }

        var analysis = regulation?.Analysis;
        var isAward = analysis?.HasMedals ?? false;
        if (isAward) reasons["isAward"] = Quote(analysis!, "medals", "регламент упоминает медали");

        // Чемпионат: имя — тот же предикат, что у фильтра списка; регламент — ВТОРАЯ улика,
        // и в одиночку он не считается (см. CompetitionAdminRepository.IsChampionship).
        var championshipByName = CompetitionAdminRepository.IsChampionship(row?.Name);
        var isChampionship = CompetitionAdminRepository.IsChampionship(
            row?.Name, analysis?.IsChampionship ?? false);
        if (isChampionship)
            reasons["isChampionship"] = championshipByName
                ? "в названии «אליפות … ישראל»"
                : Quote(analysis!, "championship", "регламент чемпионата Израиля")
                  + " + в названии есть «אליפות»";

        // Мастерс: признак стоит у строк файла — парсер уже разметил их при разборе (по имени
        // файла или по названию соревнования в шапке PDF, IsrOrgParser.IsMastersFile).
        // ⚠ Парсер пишет его СТРОКОЙ («"is_masters":"true"», Models.Result.IsMasters — string),
        // а проверка ждала голое true — и не срабатывала никогда (comp 6595, 06.10.2026).
        var isMasters = MastersFlagRx.IsMatch(parsed.ResultsJson);
        if (isMasters) reasons["isMasters"] = "в файле есть мастерс-заплывы";

        // «Зачёт не ведётся» предлагаем, только когда мы ТОЧНО знаем, что его нет: null —
        // это «не проверяли» (нет loglig-id, сайт лёг), и снимать по нему галочку нельзя.
        // Unavailable (сеть, выключатель :2053) — тоже «не проверяли», 09.12.2026.
        var clubPointsDisabled = standing is { HasStanding: false, Unavailable: false };
        if (clubPointsDisabled) reasons["clubPointsDisabled"] = "на loglig клубного зачёта нет";

        // Бассейн: регламент → справочник бассейнов по месту (П4) → «выбери вручную». Справочник
        // спрашиваем всегда: его ответ (в т.ч. «двусмысленное») нужен и пачке, и results-auto.
        VenuePoolLookup? venuePool = null;
        try
        {
            venuePool = await _venuePools.LookupAsync(row?.Venue, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Discovery: справочник бассейнов для строки {Id} не прочитался", discoveredId);
        }
        // Площадка раньше длины: название говорит «открытая вода» → курс openwater, бассейн не нужен.
        var pool = PoolTypeChooser.OpenWaterByName(
                       new[] { row?.Name }.Concat(parsed.Competitions.Select(c => (string?)c.Competition)))
                   ?? PoolTypeChooser.Choose(
                       analysis?.PoolType,
                       analysis?.PoolType != null ? Quote(analysis, "pool", "из регламента") : null,
                       venuePool);
        var poolType = pool.PoolType;
        reasons["poolType"] = pool.Reason;

        // Категории — по названию соревнования словами из самой таблицы категорий.
        var categories = (await _categories.GetCategoriesAsync())
            .Select(c => new CategoryWord(c.Key, new[] { c.Name, c.NameHe ?? "" }, c.MinAge, c.MaxAge))
            .ToList();
        var categoryKeys = CategoryNameMatcher.Suggest(row?.Name, categories, isMasters);
        if (categoryKeys.Count > 0)
        {
            var names = categories
                .Where(c => categoryKeys.Contains(c.Key))
                .Select(c => c.Words.FirstOrDefault() ?? c.Key);
            reasons["categories"] = "по названию: " + string.Join(", ", names);
        }

        return new CompetitionFlagSuggestion(
            isAward, isChampionship, isMasters, clubPointsDisabled, poolType, regulation?.Url,
            reasons, categoryKeys, pool.Source, venuePool);
    }

    /// <summary>Цитата регламента по флагу — основание, которое видит админ.</summary>
    private static string Quote(RegulationAnalysisDto analysis, string flag, string fallback)
    {
        var finding = analysis.Findings.FirstOrDefault(f => f.Flag == flag);
        return finding is null ? fallback : $"регламент: «{finding.Quote}»";
    }

    /// <summary>
    /// Официальный клубный зачёт соревнования. Сбой проверки превью не роняет: затянуть
    /// протокол важнее, чем узнать про зачёт — вернём «не проверено».
    /// </summary>
    private async Task<OfficialClubStandingProbe?> ProbeClubStandingAsync(int discoveredId, CancellationToken ct, int? sibling = null)
    {
        var row = (await _discovery.GetAllAsync(ct)).FirstOrDefault(d => d.Id == discoveredId);
        if ((sibling ?? row?.LogligId) is not int logligId) return null;

        try
        {
            return await _clubStandings.ProbeAsync(logligId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Discovery: не удалось проверить клубный зачёт для строки {Id}", discoveredId);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<DiscoveryProtocolPdf> FetchProtocolAsync(
        int discoveredId, string language, bool refreshIfMissing, CancellationToken ct = default)
    {
        var (pdf, fileName, error) = await FetchPdfAsync(discoveredId, language, refreshIfMissing, ct);
        return new DiscoveryProtocolPdf(pdf, fileName, error);
    }

    private async Task<(byte[]? pdf, string fileName, string? error)> FetchPdfAsync(
        int id, string language, bool refreshIfMissing, CancellationToken ct, int? sibling = null)
    {
        var all = await _discovery.GetAllAsync(ct);
        var row = all.FirstOrDefault(d => d.Id == id);
        if (row is null) return (null, "", "Запись не найдена");

        var logligId = sibling ?? row.LogligId;
        if (logligId is null)
        {
            if (!refreshIfMissing)
                return (null, "", "Детали не загружены — нажмите «Затянуть» (нет loglig-id).");

            // Детали могли ещё не загружаться — пробуем один раз.
            var refreshed = await _discovery.RefreshDetailsAsync(id, ct);
            logligId = refreshed?.LogligId;
            if (logligId is null)
                return (null, "", refreshed?.LastError ?? "Результаты не опубликованы (нет loglig-id).");
        }

        var culture = language == "en" ? "en-US" : "he-IL";
        try
        {
            var pdf = await _provider.FetchResultsPdfAsync(logligId.Value, culture, ct);
            return (pdf, $"isrorg-{row.OrgCompId}-loglig-{logligId}-{language}.pdf", null);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Discovery: не удалось скачать PDF logligId={LogligId}", logligId);
            return (null, "", ex.Message);
        }
    }

    /// <summary>
    /// Сообщения парсера, означающие «в файле ничего нет». Держим списком, а не подстрокой
    /// «not found»: иначе под пометку попали бы сетевые и форматные сбои, которые надо повторять.
    /// </summary>
    private static bool LooksLikeEmptySource(string message) =>
        message.Contains("No competitions found", StringComparison.OrdinalIgnoreCase)
        || message.Contains("0 lines extracted", StringComparison.OrdinalIgnoreCase);

    private static string CacheKey(Guid previewId) => $"discovery-preview:{previewId}";
}
