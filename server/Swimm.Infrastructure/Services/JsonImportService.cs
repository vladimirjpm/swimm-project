using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Импорт результатов из JSON (формат CommonModels / ResultWrap).
/// Заполняет справочники (Competition, Club, Swimmer, Style, Relay, Gallery) и таблицу Results.
/// </summary>
public class JsonImportService : IImportService
{
    private readonly SwimmDbContext _db;
    private readonly INoShowTwinMergeService? _twinMerge;
    private readonly ICompetitionRecalculationService? _recalc;
    private readonly ICacheService _cache;
    private readonly IDataCheckRunner? _checks;
    private readonly IStartListStitchService? _stitch;
    private readonly IHubGroupClubSubscriptionService? _clubSync;
    private readonly ISuspectResultService? _suspects;
    private readonly IRelayLegCleanupService? _legCleanup;
    private readonly ISeriesBinder? _seriesBinder;
    private readonly ISwimmerClubRefreshService? _clubRefresh;
    private readonly ILogligClient? _loglig;
    private readonly ISettingsService? _settings;
    private readonly IIndexNowNotifier? _indexNow;

    private static readonly string[] ClearableTables =
        ["Results", "GalleryItems", "Galleries", "Relays", "Swimmers", "Clubs", "Sys_ImportHistory", "Competitions", "CompetitionEvents", "Countries"];

    /// <param name="recalc">
    /// Пересчёт материализованных величин соревнования (объединённые места). Необязателен:
    /// null — пересчёт пропускается. Так тесты импорта, которым он не нужен, продолжают
    /// конструировать сервис двумя аргументами; в приложении его подставляет DI.
    /// </param>
    /// <param name="checks">
    /// Реестр проверок данных (Д5, решение Р13): гоняется в конце импорта, чтобы человеку не
    /// приходилось догадываться открыть /Admin/Health. Необязателен по той же причине, что и
    /// <paramref name="recalc"/> — тестам импорта он не нужен.
    /// </param>
    /// <param name="clubSync">
    /// Пересборка составов групп, подписанных на клубы этого импорта. Необязательна по той же
    /// причине, что и <paramref name="recalc"/>.
    /// </param>
    /// <param name="suspects">
    /// Скан качества («Качество», SuspectReason) по импортированным дням (Р70). Переимпорт
    /// сбрасывает автопометки, и без скана ошибка протокола проходила на витрину: у 1512 после
    /// переимпорта 19.09 отсечка 50 м вместо финиша дала 117 333 очка FINA и «лучший заплыв».
    /// Необязателен по той же причине, что и <paramref name="recalc"/>.
    /// </param>
    /// <param name="legCleanup">
    /// Сторож невозможных этапов эстафет (Р82): сборка мастерских эстафет кладёт этапы ног сама,
    /// в обход доклейки, и перезалив #1482 10.10.2026 вернул обнулённый этап 00:00.69.
    /// Необязателен по той же причине, что и <paramref name="recalc"/>.
    /// </param>
    /// <param name="clubRefresh">
    /// Пересчёт текущего клуба у затронутых пловцов (Р95). Необязателен по той же причине, что и
    /// <paramref name="recalc"/>.
    /// </param>
    /// <param name="loglig">
    /// Карточка loglig для узнавания перешедшего пловца с другим написанием (Р110): сеть только в редких
    /// запасных случаях и только с подтверждённым loglig-id. null — без этого доказательства.
    /// </param>
    public JsonImportService(SwimmDbContext db, ICacheService cache,
        ICompetitionRecalculationService? recalc = null,
        IDataCheckRunner? checks = null,
        IStartListStitchService? stitch = null,
        IHubGroupClubSubscriptionService? clubSync = null,
        ISuspectResultService? suspects = null,
        IRelayLegCleanupService? legCleanup = null,
        ISeriesBinder? seriesBinder = null,
        ISwimmerClubRefreshService? clubRefresh = null,
        ILogligClient? loglig = null,
        INoShowTwinMergeService? twinMerge = null,
        ISettingsService? settings = null,
        IIndexNowNotifier? indexNow = null)
    {
        _indexNow = indexNow;
        _settings = settings;
        _db    = db;
        _twinMerge = twinMerge;
        _cache = cache;
        _recalc = recalc;
        _checks = checks;
        _stitch = stitch;
        _clubSync = clubSync;
        _suspects = suspects;
        _legCleanup = legCleanup;
        _seriesBinder = seriesBinder;
        _clubRefresh = clubRefresh;
        _loglig = loglig;
    }

    public string[] GetClearableTables() => ClearableTables;

    /// <summary>
    /// Импортирует JSON-файл и возвращает статистику.
    /// Поддерживает два формата: ResultWrap { results: [...] } и простой массив Result[].
    /// </summary>
    /// <summary>
    /// Опции чтения results-JSON парсера: строковые "true"/"44" вместо bool/int и т.п.
    /// Используются также SwimmerNameSyncService — форматы должны читаться одинаково.
    /// </summary>
    internal static JsonSerializerOptions CreateLenientOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };
        options.Converters.Add(new LenientBoolConverter());
        options.Converters.Add(new LenientNullableBoolConverter());
        options.Converters.Add(new LenientNullableIntConverter());
        options.Converters.Add(new LenientStringConverter());
        return options;
    }

    /// <summary>
    /// Разбор того же JSON, что принимает <see cref="ImportAsync"/>, БЕЗ импорта — для
    /// проверок на превью (напр. «сколько рекордов побьёт файл», Б2). Читается тем же
    /// кодом и теми же опциями: иначе превью судило бы о других строках, чем те, что лягут
    /// в БД. Оба формата, как в импорте: ResultWrap { results: [...] } и голый массив.
    /// </summary>
    internal static List<ResultJsonItem> DeserializeResultItems(string json)
    {
        var options = CreateLenientOptions();
        try
        {
            var wrap = JsonSerializer.Deserialize<ResultWrap>(json, options);
            if (wrap?.Results is { Count: > 0 }) return wrap.Results;
        }
        catch (JsonException) { /* не ResultWrap — пробуем массивом */ }

        return JsonSerializer.Deserialize<List<ResultJsonItem>>(json, options) ?? [];
    }

    public async Task<ImportResult> ImportAsync(Stream jsonStream, string? fileName = null, IReadOnlyCollection<string>? categoryKeys = null, ImportEventOptions? eventOptions = null, int? orgCompId = null)
    {
        // Выключатель :2053 (09.12.2026): закрыт — карточки loglig на импорте не открываем (Р110 без
        // третьего доказательства), а затронутые соревнования помечаем «затянуто без :2053»: зачёт,
        // промежуточные, игроки и пол после импорта тоже не пойдут. Открыт — пометку снимаем.
        var open = Loglig2053Open;
        var result = await new ImportRun(this, jsonStream, fileName, categoryKeys, eventOptions, orgCompId).RunAsync();
        if (result.CompetitionIds.Count > 0)
        {
            await CompetitionLoglig2053Marks.StampAfterImportAsync(_db, result.CompetitionIds, open);
            if (!open)
                result.DiagnosticLog.Add($"{Swimm.Application.Mapping.OutboundPaceRules.Loglig2053SkippedText(_settings!)}: " +
                    "карточки loglig не открывались, соревнование помечено «затянуто без :2053» — перезатянуть, когда откроется");
        }
        // IndexNow: сообщить поисковикам об изменённых страницах. Только если импорт что-то записал;
        // сам шаг не бросает и включён лишь на проде и в ProdAdmin (IndexNow:Enabled).
        if (_indexNow is not null && Swimm.Application.Mapping.ImportPostStepRules.Succeeded(result)
            && await _indexNow.NotifyCompetitionsAsync(result.CompetitionIds) is { } indexNowLine)
            result.DiagnosticLog.Add(indexNowLine);
        return result;
    }

    private bool Loglig2053Open => _settings is null || Swimm.Application.Mapping.OutboundPaceRules.Loglig2053Allowed(_settings);

    /// <summary>
    /// Один импорт файла — бывшее тело <see cref="ImportAsync"/> (1100 строк одним методом).
    /// Состояние — поля, названные как бывшие локальные переменные, чтобы тела фаз переехали
    /// без правок (refactor-handoff, шаг 6). ⚠ Транзакцию execution strategy при сбое связи
    /// ПОВТОРЯЕТ (<see cref="RunAttemptAsync"/>): поля, объявленные раньше внутри её лямбды
    /// (<c>targetEvent</c>, счётчики upsert, итоги сверки и проверок), переприсваиваются на
    /// прежнем месте; объявленные до лямбды — общие для всех попыток, как и были.
    /// </summary>
    private sealed class ImportRun
    {
        private readonly JsonImportService _svc;
        private readonly SwimmDbContext _db;
        private readonly INoShowTwinMergeService? _twinMerge;
        private readonly ICompetitionRecalculationService? _recalc;
        private readonly ICacheService _cache;
        private readonly IDataCheckRunner? _checks;
        private readonly IStartListStitchService? _stitch;
        private readonly IHubGroupClubSubscriptionService? _clubSync;
        private readonly ISuspectResultService? _suspects;
        private readonly IRelayLegCleanupService? _legCleanup;
        private readonly ISeriesBinder? _seriesBinder;
        private readonly ISwimmerClubRefreshService? _clubRefresh;
        private readonly ILogligClient? _loglig;
        // Лимит карточек loglig на этот импорт (таблица «вид × уровень», строка import-card); null — прежние 20.
        private readonly int? _maxLogligCards;

        // Аргументы ImportAsync.
        private readonly Stream jsonStream;
        private readonly string? fileName;
        private readonly IReadOnlyCollection<string>? categoryKeys;
        private readonly ImportEventOptions? eventOptions;
        private readonly int? orgCompId;

        // Файл.
        private List<ResultJsonItem> items = [];
        private bool isMasters = false, isAward = false, showCombine = false;
        private List<string> wrapCategoryKeys = [];
        private readonly List<string> diagnosticLog = new();
        private readonly HashSet<string> unknownCourseWarned = new(StringComparer.OrdinalIgnoreCase);
        private List<string> effectiveCategoryKeys = [];

        // Справочники и индексы — заполняет LoadReferenceCachesAsync.
        private Dictionary<string, Style> styleCache = null!;
        private Dictionary<string, Country> countryCache = null!;
        private Dictionary<string, Country> countryByName = null!;
        private Dictionary<string, Competition> competitionCache = null!;
        private Dictionary<string, Competition> linkedDaysByDate = null!;
        // Событие, в котором уже лежат дни этого compID (одно на всех), — см. AttachToEventAsync.
        private int? linkedEventId;
        // Ключи, по которым уже предупредили «имя → X, compID → Y» (Р118): строк у дня тысячи.
        private readonly HashSet<string> divergenceWarned = [];
        private Dictionary<string, Club> clubCache = null!;
        // Прежнее название (ClubNames), под которым клуб узнан по ключу clubCache, — Results.ClubNameId (Н3/Н5).
        private Dictionary<string, int?> clubNameIdCache = null!;
        // Старые названия: прежние (ClubNames) и надгробий склеенных — строится при первом промахе.
        private ClubAliasIndex? clubAliases;
        // Кириллические имена без оформления (Р143) — по стране протокола, тоже при первом промахе.
        private Dictionary<int, CyrillicClubNameIndex> cyrillicClubs = null!;
        private bool fileCutsClubNames;
        private ImportSwimmerResolver swimmers = null!;
        private Dictionary<string, Category> categoryCache = null!;
        private Dictionary<int, int> categoryNextOrder = null!;
        private HashSet<int> verifiedNewCompetitions = null!;
        private List<string> touchedCompetitionKeys = null!;
        private HashSet<int> competitionsWithSplits = null!;
        private HashSet<int> flagsAppliedTo = null!;
        private HashSet<int> upsertCompetitionIds = null!;
        private bool overwriteExisting;
        private bool deleteMissing;
        private bool preserveRelays;
        private bool preserveIndividuals;
        private int created, skipped, errors;
        private int suspectFlagged;
        private Dictionary<(int CompetitionId, string EventKey), int> expectedByEvent = null!;
        // «Результаты неполные» (Р114): строки разбора по дням этого импорта — для CompetitionProgress.
        private Dictionary<int, List<ProgressRow>> progressRows = new();
        private List<string> errorMessages = null!;
        private List<ResultRecord> resultBatch = null!;

        // Текущая строка файла: шаги ImportRowAsync передают значения друг другу. Каждый шаг
        // присваивает своё поле до чтения — значения прошлой строки до следующей не доживают.
        // [NotNull]: внутри своего шага поле бывает null (промах кэша), к концу шага — всегда задано,
        // поэтому чтение в следующих шагах считается ненулевым.
        private string styleName = "";
        [System.Diagnostics.CodeAnalysis.NotNull] private Style? style = null!;
        private Country? country;
        [System.Diagnostics.CodeAnalysis.NotNull] private Competition? competition = null!;
        [System.Diagnostics.CodeAnalysis.NotNull] private Club? club = null!;
        private int? clubNameId;
        private Swimmer swimmer = null!;
        private string? swimmerKeyEn;
        private Relay? relay;
        private Gallery? gallery;

        // Попытка транзакции (переприсваиваются в каждой попытке).
        private Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx = null!;
        private CompetitionEvent? targetEvent;
        private int nextDayNumber;
        private int updatedCount, deletedCount, skippedWithMediaCount;
        private HashSet<int> orphanCandidateSwimmerIds = null!;
        private string reconciliationSummary = "";
        private int reconciliationMismatches;
        private string dataChecksSummary = "";
        private int dataCheckErrors;
        private int dataCheckWarnings;

        public ImportRun(JsonImportService svc, Stream jsonStream, string? fileName,
            IReadOnlyCollection<string>? categoryKeys, ImportEventOptions? eventOptions, int? orgCompId)
        {
            _svc = svc;
            _db = svc._db;
            _twinMerge = svc._twinMerge;
            _recalc = svc._recalc;
            _cache = svc._cache;
            _checks = svc._checks;
            _stitch = svc._stitch;
            _clubSync = svc._clubSync;
            _suspects = svc._suspects;
            _legCleanup = svc._legCleanup;
            _seriesBinder = svc._seriesBinder;
            _clubRefresh = svc._clubRefresh;
            _loglig = svc.Loglig2053Open ? svc._loglig : null;
            _maxLogligCards = svc._settings is null ? null : Swimm.Application.Mapping.Loglig2053BudgetRules.ImportCardsMax(svc._settings);
            this.jsonStream = jsonStream;
            this.fileName = fileName;
            this.categoryKeys = categoryKeys;
            this.eventOptions = eventOptions;
            this.orgCompId = orgCompId;
        }

        public async Task<ImportResult> RunAsync()
        {
            if (await ReadItemsAsync() is { } early) return early;
            await CorrectProtocolDateAsync();
            await LoadReferenceCachesAsync();
            if (await RefuseCollapsedProtocolAsync() is { } collapsed) return collapsed;

            // Весь импорт выполняется в одной транзакции — при любой ошибке откатываем целиком.
            // BeginTransactionAsync нельзя вызывать напрямую при включённом EnableRetryOnFailure —
            // ручной транзакцией должна управлять execution strategy, иначе EF бросает исключение
            // на каждой операции внутри транзакции.
            var strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(() => RunAttemptAsync());
        }

        /// <summary>Одна попытка транзакции — тело бывшей лямбды execution strategy.</summary>
        private async Task<ImportResult> RunAttemptAsync()
        {
            await using var transaction = await _db.Database.BeginTransactionAsync();
            tx = transaction;
            progressRows = new Dictionary<int, List<ProgressRow>>();
            try
            {
                await AttachToEventAsync();

                foreach (var (item, idx) in RowsInDayOrder())
                {
                    if (await ImportRowAsync(item, idx) is { } aborted) return aborted;
                }

                if (await RollBackOnRowErrorsAsync() is { } rolledBack) return rolledBack;

                await UpsertAsync();
                await SaveBatchAsync();
                await RemoveOrphanSwimmersAsync();
                await UpdateEventDatesAsync();
                await MarkSplitsAsync();
                await MarkPartialResultsAsync();
                await StampOrgCompIdAsync();
                await WriteImportHistoryAsync();

                await tx.CommitAsync();

                // После коммита — шаги-приборы: каждый в своём try/catch, уронить загруженное не вправе.
                await RecalcCombinedAsync();
                await StitchStartListAsync();
                await ScanQualityAsync();
                await ClearImplausibleLegsAsync();
                await BindSeriesAsync();
                await ReconcileWithFileAsync();
                await AlignGendersAsync();
                await RefreshSwimmerClubsAsync();
                await RerankOpenWaterAsync();
                await SyncClubGroupsAsync();
                await RunDataChecksAsync();

                return await FinishAsync();
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                // Разворачиваем цепочку inner-исключений: у EF/Npgsql реальная причина (нарушение
                // constraint, null в NOT NULL и т.п.) лежит во вложенном исключении, а не в ex.Message.
                var chain = new List<string>();
                for (var e = ex; e != null; e = e.InnerException)
                    chain.Add($"{e.GetType().Name}: {e.Message}");
                return new ImportResult
                {
                    TotalRows = items.Count,
                    Created = 0,
                    Errors = 1,
                    ErrorMessages = ["Unexpected error, import rolled back: " + string.Join(" → ", chain)],
                    DiagnosticLog = diagnosticLog,
                    Message = "Import failed and was rolled back"
                };
            }
        }

        /// <summary>
        /// Р141: у заплывов однодневного протокола напечатан не тот день, а календарь федерации и
        /// старт-лист сходятся на другом (<see cref="Swimm.Application.Validation.ProtocolDateRule"/>) —
        /// строки получают их дату. ДО кэшей и Р119: сопоставление дня по дате и ключ соревнования
        /// должны видеть уже исправленную дату, иначе перезабор не найдёт свой день.
        /// </summary>
        private async Task CorrectProtocolDateAsync()
        {
            if (orgCompId is not int oc) return;
            var finding = await ProtocolDateGuard.DetectAsync(_db, oc, items.Select(i => i.Date));
            if (finding is null) return;

            foreach (var item in items) item.Date = finding.WitnessDate;
            diagnosticLog.Add(finding.Message);
        }

        /// <summary>
        /// Р119: файл одной датой, а у этого compID в базе уже есть дни с другими датами, и файл
        /// покрывает их строки, — свёрнутый протокол (e62). Без явного
        /// <see cref="ImportEventOptions.AllowCollapsedProtocol"/> не импортируем, как «Дубль».
        /// Проверка ДО транзакции: базу она только читает. Без compID (файл на /Admin/Import, путь Б
        /// по дням) не срабатывает — там человек сам выбрал дату дня.
        /// С флагом (галочка в превью) импорт идёт, но в журнале остаётся строка об обходе.
        /// </summary>
        private async Task<ImportResult?> RefuseCollapsedProtocolAsync()
        {
            if (orgCompId is not int oc) return null;
            var finding = await CollapsedProtocolGuard.DetectAsync(_db, oc, items.Select(i => i.Date), items.Count);
            if (finding is null) return null;

            if (eventOptions?.AllowCollapsedProtocol == true)
            {
                diagnosticLog.Add($"{Swimm.Application.Validation.CollapsedProtocolRule.OverrideMarker}: импорт с обходом защиты — администратор отметил " +
                                  $"«Я проверил — импортировать всё равно». {finding.Message}");
                return null;
            }

            diagnosticLog.Add(finding.Message);
            return new ImportResult
            {
                TotalRows = items.Count,
                Message = finding.Message,
                ErrorMessages = [$"Collapsed protocol: compID {oc}, file date {finding.FileDate}, " +
                                 $"{finding.FileRows} rows vs {finding.OtherDaysRows} in other days"],
                DiagnosticLog = diagnosticLog
            };
        }

        private async Task<ImportResult?> ReadItemsAsync()
        {
            var options = CreateLenientOptions();

            // Читаем весь поток в память для возможности двойной десериализации
            using var ms = new MemoryStream();
            await jsonStream.CopyToAsync(ms);
            ms.Position = 0;


            // Пробуем ResultWrap { results: [...] }, затем простой массив
            try
            {
                var wrap = await JsonSerializer.DeserializeAsync<ResultWrap>(ms, options);
                if (wrap?.Results is { Count: > 0 })
                {
                    items = wrap.Results;
                    isMasters = wrap.IsMasters ?? false;
                    isAward = wrap.IsAward ?? false;
                    showCombine = wrap.ShowCombineAllResults ?? false;
                    wrapCategoryKeys = wrap.Categories ?? [];
                    diagnosticLog.Add("Format: ResultWrap");
                }
                else
                {
                    ms.Position = 0;
                    items = await JsonSerializer.DeserializeAsync<List<ResultJsonItem>>(ms, options) ?? [];
                    diagnosticLog.Add("Format: Array");
                }
            }
            catch (JsonException ex1)
            {
                diagnosticLog.Add($"ResultWrap attempt failed: {ex1.Message}");
                ms.Position = 0;
                try
                {
                    items = await JsonSerializer.DeserializeAsync<List<ResultJsonItem>>(ms, options) ?? [];
                    diagnosticLog.Add("Format: Array (fallback)");
                }
                catch (JsonException ex2)
                {
                    diagnosticLog.Add($"Array attempt failed: {ex2.Message}");
                    ms.Position = 0;
                    diagnosticLog.AddRange(await DiagnoseJsonFieldsAsync(ms));
                    return new ImportResult
                    {
                        Message = "JSON deserialization failed",
                        ErrorMessages = [$"{ex2.Message}"],
                        DiagnosticLog = diagnosticLog
                    };
                }
            }

            // Категории из UI имеют приоритет над JSON-обёрткой; применяются ко всем соревнованиям файла.
            effectiveCategoryKeys = categoryKeys is { Count: > 0 } ? categoryKeys.ToList() : wrapCategoryKeys;

            // Флаг Masters производен от категории: выбрана категория Masters ⇒ соревнование мастерское.
            isMasters = isMasters || effectiveCategoryKeys.Contains(Category.MastersKey);

            diagnosticLog.Add($"Items: {items.Count}, IsMasters(wrap): {isMasters}, IsAward(wrap): {isAward}, Categories: [{string.Join(", ", effectiveCategoryKeys)}]");

            if (items.Count == 0)
                return new ImportResult { Message = "JSON contains no results", DiagnosticLog = diagnosticLog };
            return null;
        }

        // === Pre-load all reference caches to avoid per-row DB queries ===
        // Styles: tracked (seed data, rarely new)
        private async Task LoadReferenceCachesAsync()
        {
            styleCache = await _db.Styles.ToDictionaryAsync(s => s.Name);

            // Countries: AsNoTracking — we only read their IDs, don't modify them.
            // Второй индекс по имени — распознавание псевдоклубов (страна в графе клуба).
            countryCache = new Dictionary<string, Country>(StringComparer.OrdinalIgnoreCase);
            countryByName = new Dictionary<string, Country>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in await _db.Countries.AsNoTracking().ToListAsync())
            {
                countryCache.TryAdd(c.CountryCode, c);
                countryByName.TryAdd(c.CountryName, c);
            }

            // Competitions: AsNoTracking — we read IDs and check for duplicates. Индекс строится тем же
            // правилом (Name-или-SubName+Date+PoolType), что и превью (ImportCompetitionMatcher) —
            // раньше здесь был строгий Name-only ключ, из-за чего импорт промахивался мимо дней,
            // переименованных при привязке к CompetitionEvent (Name=имя события, SubName=заголовок
            // файла), и создавал дубль там, где превью репортило совпадение (инцидент Maccabiah).
            competitionCache = ImportCompetitionMatcher.BuildIndex(
                await _db.Competitions.AsNoTracking().ToListAsync(),
                c => c.Name, c => c.SubName, c => c.Date, c => WaterKinds.Course(c.WaterKind, c.PoolType));

            // Идентичность по штампу сайта (Д2, docs/data-integrity.md). Если импорт знает compID,
            // день, не найденный по имени, ищется по дате среди СВОИХ дней связанного
            // соревнования/события (ImportCompetitionMatcher.MatchDay, Р118). Штамп живёт либо на
            // одиночном соревновании (Competition.OrgCompId — альтернативный ключ), либо на событии
            // (CompetitionEvent.OrgCompId). Дни с чужим штампом и неоднозначные даты — не берутся.
            linkedDaysByDate = new Dictionary<string, Competition>();
            linkedEventId = null;
            if (orgCompId is int linkOrgCompId)
            {
                var linkedDays = await CompetitionIdentity.ResolveDaysAsync(_db, linkOrgCompId);
                var linkedEvents = linkedDays.Select(d => d.EventId).Distinct().ToList();
                if (linkedEvents is [int onlyEvent]) linkedEventId = onlyEvent;
                linkedDaysByDate = ImportCompetitionMatcher.BuildLinkedDayIndex(linkedDays, linkOrgCompId,
                    items.Select(i => (i.Competition ?? string.Empty, i.Date ?? string.Empty)), out var ambiguous);
                foreach (var date in ambiguous)
                    diagnosticLog.Add(ImportCompetitionMatcher.AmbiguousDateWarning(date, linkOrgCompId));
                if (linkedDaysByDate.Count > 0)
                    diagnosticLog.Add($"Идентичность: compID {linkOrgCompId} → {linkedDaysByDate.Count} день(дней) в БД, матчинг по дате");
            }

            // Clubs: AsNoTracking — we only read their IDs.
            // Склеенные (MergedIntoId) в кэш НЕ попадают: иначе импорт нашёл бы дубль по имени
            // и повесил новые результаты на клуб, которого уже нет, — merge молча откатился бы.
            clubCache = new Dictionary<string, Club>();
            foreach (var c in await _db.Clubs.AsNoTracking().Where(c => c.MergedIntoId == null).ToListAsync())
                clubCache.TryAdd($"{c.Name}|{c.NameEn}", c);
            clubNameIdCache = new Dictionary<string, int?>();
            clubAliases = null;
            cyrillicClubs = new Dictionary<int, CyrillicClubNameIndex>();
            fileCutsClubNames = CyrillicClubNameIndex.FileCutsNames(items.Select(i => i.Club));

            // Swimmers: tracked — EnrichSwimmerFromResult modifies them, changes saved in batch.
            // Пловцы: строка протокола → карточка (точный ключ, фоллбеки, страж тёзок И-11) —
            // ImportSwimmerResolver, один на импорт.
            // loglig — третье доказательство «того же клуба» на запасных путях (Р110), сеть только там.
            swimmers = await ImportSwimmerResolver.LoadAsync(_db, diagnosticLog, _loglig,
                maxLogligCards: _maxLogligCards);
            // Имена всего файла — заранее: два разных имени с одним скелетом в одном протоколе —
            // два человека, «другое написание» между ними не применяется при любом порядке строк (Р121).
            swimmers.NoteFileNames(items.SelectMany(i =>
                (i.RelaySwimmers ?? []).Select(l => (l.LastName, l.FirstName, l.BirthYear))
                    .Prepend((i.LastName, i.FirstName, i.BirthYear))));
            swimmers.NoteFileDates(items.Select(i => i.Date));

            // Categories: Key → Category (для привязки соревнований к категориям на импорте).
            categoryCache = new Dictionary<string, Category>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in await _db.Categories.AsNoTracking().ToListAsync())
                categoryCache.TryAdd(c.Key, c);

            // Следующий DisplayOrder в каждой категории (новые членства дописываем в конец).
            categoryNextOrder = await _db.CategoryCompetitions
                .GroupBy(cc => cc.CategoryId)
                .Select(g => new { CategoryId = g.Key, Max = g.Max(x => x.DisplayOrder) })
                .ToDictionaryAsync(x => x.CategoryId, x => x.Max + 1);

            // Competition IDs we've verified as having no existing results in this session
            verifiedNewCompetitions = new HashSet<int>();
            // Ordered list of competition keys touched in this import (for ImportHistory)
            touchedCompetitionKeys = new List<string>();
            // Соревнования, где у ног эстафет пришли промежуточные (флаг HasSplits). Отдельным
            // набором, а не правкой сущности по месту: индекс соревнований AsNoTracking.
            competitionsWithSplits = new HashSet<int>();
            // Соревнования, которым уже применили флаги из превью (по одному разу на соревнование,
            // а не на каждую строку файла).
            flagsAppliedTo = new HashSet<int>();
            // Соревнования, у которых уже были результаты в БД и импорт продолжен в upsert-режиме
            // (ImportEventOptions.OverwriteExisting=true) — по ним после основного цикла запускаем
            // матчинг/UPDATE/DELETE-с-защитой (import-upsert-plan.md, шаг 2).
            upsertCompetitionIds = new HashSet<int>();
            overwriteExisting = eventOptions?.OverwriteExisting ?? false;
            // Удаление исчезнувших результатов — опт-ин поверх overwriteExisting (см. ImportModels.cs,
            // DeleteMissing). Без него upsert только обновляет/вставляет и НИКОГДА не удаляет.
            deleteMissing = overwriteExisting && (eventOptions?.DeleteMissing ?? false);
            preserveRelays = eventOptions?.PreserveRelays ?? false;
            preserveIndividuals = eventOptions?.PreserveIndividuals ?? false;

            created = 0; skipped = 0; errors = 0;
            // Строк, легших сразу с ручной пометкой «недостоверно» (галочка в превью).
            suspectFlagged = 0;

            // Сверка Д1: что обещал файл. Копим в цикле, а не пересобираем потом из items —
            // иначе пришлось бы повторить логику резолва соревнования и стиля второй копией
            // (правило 1 в docs/data-integrity.md: предикат живёт в одном месте).
            expectedByEvent = new Dictionary<(int CompetitionId, string EventKey), int>();
            errorMessages = new List<string>();
            // Batch of ResultRecords to insert at once at the end
            resultBatch = new List<ResultRecord>(items.Count);
        }

        // === Привязка к многодневному событию (создать новое / дописать к существующему) ===
        // targetEvent != null → все дни-соревнования этого импорта цепляются к событию:
        // Competition.Name = event.Name (общее имя), SubName = заголовок файла, DayNumber растёт.
        private async Task AttachToEventAsync()
        {
            targetEvent = null;
            nextDayNumber = 1;
            if (eventOptions?.EventId is int existingEventId)
            {
                targetEvent = await _db.CompetitionEvents.FindAsync(existingEventId)
                    ?? throw new InvalidOperationException($"Событие {existingEventId} не найдено");
                await ContinueDayNumbersAsync();
                diagnosticLog.Add($"Event: attach to #{targetEvent.Id} \"{targetEvent.Name}\", starting day {nextDayNumber}");
            }
            else if (!string.IsNullOrWhiteSpace(eventOptions?.NewEventName)
                     && linkedEventId is int linked
                     && await _db.CompetitionEvents.FindAsync(linked) is { } linkedEvent)
            {
                // «Перезатянуть» многодневки: превью по умолчанию предлагает «новое событие», а дни
                // этого compID уже лежат в событии. Дни из файла находятся по дате и остаются в своём
                // событии, а день, которого в базе нет, лёг бы в НОВОЕ пустое событие отдельной
                // карточкой (16862, 27.11.2026: убранный до проплыва день 3). Новое событие для
                // compID, у которого событие уже есть, не нужно никогда — дописываем в него.
                targetEvent = linkedEvent;
                await ContinueDayNumbersAsync();
                diagnosticLog.Add($"Event: дни compID {orgCompId} уже в событии #{targetEvent.Id} \"{targetEvent.Name}\" — " +
                                  $"новое событие «{eventOptions.NewEventName!.Trim()}» не заводим, новые дни с {nextDayNumber}");
            }
            else if (!string.IsNullOrWhiteSpace(eventOptions?.NewEventName))
            {
                targetEvent = new CompetitionEvent { Name = eventOptions.NewEventName.Trim() };
                _db.CompetitionEvents.Add(targetEvent);
                await _db.SaveChangesAsync(); // нужен Id для привязки дней
                diagnosticLog.Add($"Event: created new #{targetEvent.Id} \"{targetEvent.Name}\"");
            }
        }

        /// <summary>Новые дни события нумеруются после уже имеющихся.</summary>
        private async Task ContinueDayNumbersAsync()
        {
            var maxDay = await _db.Competitions
                .Where(c => c.EventId == targetEvent!.Id)
                .MaxAsync(c => (int?)c.DayNumber) ?? 0;
            nextDayNumber = maxDay + 1;
        }

        /// <summary>
        /// Строки в порядке дней события: номер дня (и Id дня) выдаётся по первой встрече даты, а файл
        /// бывает не по порядку — протокол Рузы 2025 начинается со второго дня, и 7 декабря стало днём 1.
        /// Внутри дня порядок файла сохраняется, номер строки в сообщениях — исходный. Вне события — как в файле.
        /// </summary>
        private IEnumerable<(ResultJsonItem Item, int Idx)> RowsInDayOrder()
        {
            var rows = items.Select((r, i) => (Item: r, Idx: i));
            return targetEvent is null
                ? rows
                : rows.OrderBy(r => DateOnly.TryParseExact(r.Item.Date, "dd/MM/yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day) ? day : DateOnly.MaxValue);
        }

        private async Task<ImportResult?> ImportRowAsync(ResultJsonItem item, int idx)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(item.EventStyleName))
                    throw new InvalidOperationException("Обязательное поле event_style_name отсутствует или пустое");
                if (string.IsNullOrWhiteSpace(item.EventStyleLen))
                    throw new InvalidOperationException("Обязательное поле event_style_len отсутствует или пустое");

                await ResolveStyleAsync(item);
                await ResolveCountryAsync(item);
                if (await ResolveCompetitionAsync(item) is { } duplicate) return duplicate;
                CountExpectedRow(item);
                await ResolveClubAsync(item);
                await ResolveSwimmerAsync(item);
                await BuildRelayAsync(item);
                BuildGallery(item);
                AddRecord(item);
            }
            catch (Exception ex)
            {
                errors++;
                if (errorMessages.Count < 20)
                {
                    var ctx = $"competition='{item.Competition}', swimmer='{item.LastName} {item.FirstName}', date='{item.Date}', style='{item.EventStyleName}'";
                    errorMessages.Add($"Row {idx} ({ctx}): {ex.Message}");
                    if (ex.InnerException != null)
                        errorMessages.Add($"  Inner: {ex.InnerException.Message}");
                }
            }
            return null;
        }

        // 1. Style
        private async Task ResolveStyleAsync(ResultJsonItem item)
        {
            styleName = NormalizeStyleName(item.EventStyleName);
            if (!styleCache.TryGetValue(styleName, out style))
            {
                // Новый ключ вне канона — почти всегда мусор из шапки протокола
                // («מטר_חופשי» от «3000 МЕТРОВ вольным»). Такой стиль не покажет ни одна
                // витрина, а импорт раньше молчал, и соревнование пропадало незаметно.
                // Данные не подменяем — говорим вслух (docs/data-integrity.md §9).
                if (!Strokes.IsCanonical(styleName))
                    diagnosticLog.Add(
                        $"⚠ Style: новый неканонический ключ '{styleName}' (из '{item.EventStyleName}') — " +
                        "витрины показывают только канонические стили, проверь заголовок протокола");

                style = new Style { Name = styleName };
                _db.Styles.Add(style);
                await _db.SaveChangesAsync(); // need ID immediately for ResultRecord.StyleId
                styleCache[styleName] = style;
            }
        }

        // 2. Country
        // Код нормализуем ДО поиска (CountryCodes.Normalize): alpha-2 «IL» из старых
        // JSON заводил вторую запись Израиля рядом с «ISR», и рекорды 791 пловцу не
        // находились вовсе (docs/data-integrity.md §14). Правило — alpha-3 в данных.
        private async Task ResolveCountryAsync(ResultJsonItem item)
        {
            country = null;
            var countryCode = CountryCodes.Normalize(item.Country);
            if (!string.IsNullOrEmpty(countryCode))
            {
                if (!countryCache.TryGetValue(countryCode, out country))
                {
                    country = await _db.Countries.FirstOrDefaultAsync(c => c.CountryCode == countryCode);
                    if (country == null)
                    {
                        // Новую страну заводим, но не молча: незнакомый код — либо новый
                        // синоним в CountryCodes.Aliases, либо опечатка в протоколе.
                        // Данные не подменяем — говорим вслух (docs/data-integrity.md §9).
                        if (!CountryCodes.LooksAlpha3(countryCode))
                            diagnosticLog.Add(
                                $"⚠ Country: код '{countryCode}' не alpha-3 (из '{item.Country}') — " +
                                "заводится новая страна; если это второе имя уже известной, " +
                                "добавь синоним в CountryCodes.Aliases и склей записи");

                        country = new Country { CountryCode = countryCode, CountryName = countryCode };
                        _db.Countries.Add(country);
                        await _db.SaveChangesAsync();
                    }
                    countryCache[countryCode] = country;
                }
            }
        }

        // 3. Competition
        // При привязке к событию дедуп и хранимое имя идут по ИМЕНИ СОБЫТИЯ (общее имя),
        // чтобы дни одного события не плодили дубликаты и совпадали с unique-индексом
        // (Name, Date, PoolType). Оригинальный заголовок файла уходит в SubName.
        /// <summary>
        /// Курс дня файла: явный выбор человека (превью, форма импорта) главнее догадки; догадка
        /// по названию — от заголовка ДНЯ и от имени события; иначе бассейн из файла. Парсер
        /// «немой» — у открытой воды он пишет условные «25m», поэтому название проверяется раньше.
        /// Нераспознанное значение не подменяется умолчанием: оно пишется в диагностику один раз.
        /// </summary>
        private string ResolveCourse(ResultJsonItem item, string displayName)
        {
            var chosen = eventOptions?.PoolType;
            if (string.IsNullOrWhiteSpace(chosen)
                && (WaterKinds.IsOpenWaterName(item.Competition) || WaterKinds.IsOpenWaterName(displayName)))
                return WaterKinds.OpenWater;

            var raw = string.IsNullOrWhiteSpace(chosen) ? item.PoolType : chosen;
            var course = NormalizeCourse(raw, out var unknown);
            if (unknown && unknownCourseWarned.Add(raw!.Trim()))
                diagnosticLog.Add($"⚠ Бассейн «{raw!.Trim()}» не распознан (ждём 25m / 50m / openwater) — умолчание не подставляем");
            return course;
        }

        private async Task<ImportResult?> ResolveCompetitionAsync(ResultJsonItem item)
        {
            var displayName = targetEvent != null ? targetEvent.Name : (item.Competition ?? string.Empty);
            // NormalizePoolType — как и в FindExistingCompetitionsAsync/ImportCompetitionMatcher:
            // индекс построен по уже нормализованному Competition.PoolType из БД, а item.PoolType
            // приходит из файла в сыром виде ("25"/"25m") — сравнивать нужно нормализованное с
            // нормализованным, иначе тот же промах мимо кэша, что и с Name/SubName.
            // Длина бассейна: решение из превью главнее распознанного парсером. Подменяем
            // ДО ключа — бассейн входит в уникальный ключ соревнования, и правка «потом»
            // означала бы второй Competition с тем же именем и датой.
            //
            // В ключе — КУРС (25m | 50m | openwater), а не длина бассейна: площадка входит в
            // идентичность соревнования (WaterKinds.Course). Порядок: решение человека из превью →
            // догадка по названию («מים פתוחים» / «open water») → бассейн из файла.
            var course = ResolveCourse(item, displayName);
            var compKey = ImportCompetitionMatcher.Key(displayName, item.Date ?? string.Empty, course);

            // Д2/Р118: ключ (имя+дата+бассейн), при промахе — день того же compID ПО ДАТЕ, даже если
            // название или бассейн разошлись; правило общее с превью (ImportCompetitionMatcher.MatchDay).
            // Кладём находку в кэш под именным ключом (TryAdd: совпадение по ключу уже там и
            // остаётся), чтобы весь дальнейший цикл (upsert-пометка, категории, touched) работал как обычно.
            if (ImportCompetitionMatcher.MatchDay(linkedDaysByDate, competitionCache, item.Date, compKey, out var divergent) is { } matched)
                competitionCache.TryAdd(compKey, matched);
            if (divergent != null && divergenceWarned.Add(compKey))
                diagnosticLog.Add(ImportCompetitionMatcher.DivergenceWarning(item.Date, competitionCache[compKey], divergent, orgCompId));

            // Соревнование уже есть (перезатягивание, дописывание дня): флаги из превью —
            // свежее решение человека, применяем и к нему. Не заданные (null) не трогаем.
            //
            // ⚠ Индекс соревнований построен AsNoTracking (он для поиска дублей), и правка
            // его сущностей НЕ сохранится. Поэтому берём отслеживаемую копию — по одному
            // запросу на соревнование, а не на каждую из тысяч строк файла.
            if (eventOptions != null
                && competitionCache.TryGetValue(compKey, out var existingComp)
                && existingComp.Id != 0
                && flagsAppliedTo.Add(existingComp.Id))
            {
                var tracked = await _db.Competitions.FirstOrDefaultAsync(c => c.Id == existingComp.Id);
                if (tracked != null) ApplyCompetitionFlags(tracked, eventOptions);
            }

            if (!competitionCache.TryGetValue(compKey, out competition))
            {
                // Новое соревнование без курса не заводим: пара (WaterKind, PoolType) обязана
                // пройти CHECK WK1, а «бассейн не задан» — вопрос к человеку, не умолчание.
                if (course.Length == 0)
                {
                    await tx.RollbackAsync();
                    return new ImportResult
                    {
                        Message = $"Не задан бассейн (или площадка) у соревнования «{displayName}» ({item.Date}): " +
                                  "в файле его нет или он не распознан. Выберите 25m / 50m / «Открытая вода» и импортируйте снова.",
                        ErrorMessages = [$"Course is empty for competition '{displayName}' ({item.Date})"],
                        DiagnosticLog = diagnosticLog
                    };
                }
                var (waterKind, poolLength) = WaterKinds.Split(course);
                competition = new Competition
                {
                    Name = displayName,
                    CountryId = country?.Id,
                    // Дисциплина по названию: протоколов артистического мы не грузим,
                    // но если такой файл однажды заедет — он не притворится плаванием.
                    Discipline = Disciplines.GuessFromName(displayName),
                    Date = item.Date ?? string.Empty,
                    PoolType = poolLength,
                    WaterKind = waterKind,
                    IsMasters = eventOptions?.IsMasters ?? (isMasters || (item.IsMasters ?? false)),
                    IsAward = eventOptions?.IsAward ?? (isAward || (item.IsAward ?? false)),
                    IsChampionship = eventOptions?.IsChampionship ?? false,
                    ClubPointsDisabled = eventOptions?.ClubPointsDisabled ?? false,
                    ShowCombineAllResults = showCombine,
                    EventId = targetEvent?.Id,
                    SubName = targetEvent != null ? (item.Competition ?? string.Empty) : null,
                    DayNumber = targetEvent != null ? nextDayNumber++ : null,
                    // Э5: правила очков из формы импорта. null = «Авто» (подбор по дате
                    // и типу). Ставится каждому дню — правило живёт у соревнования, не у события.
                    PointRuleClubsId = eventOptions?.PointRuleClubsId,
                    PointRuleSwimmersId = eventOptions?.PointRuleSwimmersId,
                    // Внешний источник (И3): пара ключей журнала Sys_SourceCompetitions — по ней
                    // задача источника узнаёт, что протокол уже внесён. У loglig полей нет — null.
                    SourceKey = string.IsNullOrWhiteSpace(item.SourceKey) ? null : Truncate(item.SourceKey.Trim(), 32),
                    SourceExternalKey = string.IsNullOrWhiteSpace(item.SourceExternalKey)
                        ? null
                        : Truncate(item.SourceExternalKey.Trim(), 200)
                };
                _db.Competitions.Add(competition);
                await _db.SaveChangesAsync();
                competitionCache[compKey] = competition;
                // Индексируем и по SubName (тем же правилом, что ImportCompetitionMatcher.BuildIndex),
                // чтобы последующие строки этого же импорта и повторный импорт того же файла
                // находили соревнование по обоим ключам.
                if (!string.IsNullOrWhiteSpace(competition.SubName))
                    competitionCache.TryAdd(
                        ImportCompetitionMatcher.Key(competition.SubName, competition.Date, course),
                        competition);
                verifiedNewCompetitions.Add(competition.Id);
                touchedCompetitionKeys.Add(compKey);

                // Привязка нового соревнования к категориям (membership) из файла.
                // Дубли ключей игнорируем; неизвестные ключи пропускаем с заметкой в лог.
                foreach (var key in effectiveCategoryKeys.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!categoryCache.TryGetValue(key, out var cat))
                    {
                        diagnosticLog.Add($"Category key not found, skipped: {key}");
                        continue;
                    }
                    var order = categoryNextOrder.TryGetValue(cat.Id, out var o) ? o : 0;
                    _db.CategoryCompetitions.Add(new CategoryCompetition
                    {
                        CategoryId = cat.Id,
                        CompetitionId = competition.Id,
                        DisplayOrder = order
                    });
                    categoryNextOrder[cat.Id] = order + 1;
                }
            }
            else
            {
                if (!touchedCompetitionKeys.Contains(compKey))
                    touchedCompetitionKeys.Add(compKey);

                if (!verifiedNewCompetitions.Contains(competition.Id))
                {
                    var hasResults = await _db.Results.AnyAsync(r => r.CompetitionId == competition.Id);
                    if (hasResults)
                    {
                        if (!overwriteExisting)
                        {
                            await tx.RollbackAsync();
                            return new ImportResult
                            {
                                Message = $"Дубль: соревнование «{competition.Name}» ({competition.Date}) уже содержит результаты в БД. Удалите его через Admin → История импортов, затем импортируйте снова.",
                                ErrorMessages = [$"Competition ID {competition.Id} already has results"],
                                DiagnosticLog = diagnosticLog
                            };
                        }

                        // Upsert-режим: не отбиваем, помечаем соревнование на пост-обработку
                        // (матчинг старых/новых результатов) после основного цикла.
                        upsertCompetitionIds.Add(competition.Id);
                        diagnosticLog.Add($"Overwrite: competition ID {competition.Id} «{competition.Name}» already has results — will upsert");
                    }
                    verifiedNewCompetitions.Add(competition.Id);
                }
            }
            return null;
        }

        // Сверка Д1: строка файла учтена как ожидаемая. Считаем ДО остальных шагов —
        // если строка дальше упадёт с ошибкой, расхождение это и покажет.
        private void CountExpectedRow(ResultJsonItem item)
        {
            (int CompetitionId, string EventKey) reconKey = (competition.Id, ImportReconciler.EventKey(
                styleName, item.EventStyleLen, item.IsRelay == true, item.EventCategory));
            expectedByEvent[reconKey] = expectedByEvent.GetValueOrDefault(reconKey) + 1;

            // Та же проекция, что у results-auto (CompetitionProgress.EvaluateJson): событие
            // протокола, эстафета, заплыв, время как напечатано, time_fail. Без заголовка события
            // (не loglig-файл) — ключ дисциплины, как у сверки Д1.
            var eventName = string.IsNullOrWhiteSpace(item.Event) ? reconKey.EventKey : item.Event;
            if (!progressRows.TryGetValue(competition.Id, out var dayRows))
                progressRows[competition.Id] = dayRows = [];
            dayRows.Add(new ProgressRow(eventName, item.IsRelay == true, item.Heat ?? 0, item.Time, item.TimeFail, item.TimeFailNote));
        }

        // 4. Club
        private async Task ResolveClubAsync(ResultJsonItem item)
        {
            var clubName = (item.Club ?? string.Empty).Trim();
            var clubNameEn = (item.ClubEn ?? string.Empty).Trim();
            // Пустая графа клуба в протоколе → единый псевдоклуб «No club»
            // (клуб у Results NOT NULL; пловцам он, как и сборные, не проставляется).
            if (clubName.Length == 0 && clubNameEn.Length == 0)
            {
                clubName = NoClubName;
                clubNameEn = NoClubName;
            }
            var clubKey = $"{clubName}|{clubNameEn}";
            clubNameId = clubNameIdCache.GetValueOrDefault(clubKey);
            if (!clubCache.TryGetValue(clubKey, out club))
            {
                // Склеенные исключены и ЗДЕСЬ, а не только в фоллбеке ниже: у надгробия
                // NameEn обычно пустой, ивритский протокол его тоже не приносит — точная
                // пара «Name|''» попадала прямо в склеенный клуб, и merge молча
                // откатывался (инцидент И-13: 61 надгробие снова с результатами).
                club = await _db.Clubs.FirstOrDefaultAsync(
                    c => c.MergedIntoId == null && c.Name == clubName && c.NameEn == clubNameEn);

                // Фоллбек по ОДНОМУ имени. Ивритский протокол не приносит NameEn, а у
                // канонического клуба он заполнен (следствие двуязычного импорта), — по паре
                // Name|NameEn матч промахивается и рождается клуб-дубль. 2026-08-03 так
                // появилось 59 клубов на 5141 результат при переимпорте пяти протоколов.
                // Совпадение имени = «уверенный» дубль и в дедупе клубов (эвристика same-name),
                // так что матчить по имени безопаснее, чем плодить двойников.
                // Склеенные исключены: иначе результаты уедут на клуб, которого уже нет.
                club ??= await _db.Clubs
                    .Where(c => c.MergedIntoId == null && c.Name == clubName)
                    .OrderBy(c => c.Id)
                    .FirstOrDefaultAsync();

                // Нашли по имени и у нас есть английское название, которого в БД нет —
                // дозаполняем (тот же приём, что «Синхр. языки»).
                if (club != null && clubNameEn.Length > 0 && string.IsNullOrWhiteSpace(club.NameEn))
                {
                    var tracked = await _db.Clubs.FirstAsync(c => c.Id == club.Id);
                    tracked.NameEn = clubNameEn;
                    await _db.SaveChangesAsync();
                    club = tracked;
                }

                // Старое название (план swimmer-club-change §5, Н5): прежнее название живого
                // клуба или название склеенного дубля → итоговый канон. Без этого перезалив
                // протокола со старым названием заводил клуб заново, и склейка молча откатывалась.
                // Живые клубы выше важнее: тёзка-живой клуб выигрывает у старого названия.
                if (club == null)
                {
                    clubAliases ??= await LoadClubAliasesAsync();
                    if (clubAliases.Find(clubName, clubNameEn) is { } alias)
                    {
                        club = await _db.Clubs.AsNoTracking().FirstAsync(c => c.Id == alias.ClubId);
                        clubNameId = alias.ClubNameId;
                        clubNameIdCache[clubKey] = alias.ClubNameId;
                        diagnosticLog.Add($"Club by former name: '{clubName}' → #{club.Id} '{club.Name}'");
                    }
                }

                // То же имя кириллицей, но оформленное иначе («г. Тула» / «г.Тула» / «Тула»), — тот же клуб (Р143).
                CyrillicClubNameIndex? cyrillic = null;
                if (club == null && country is { } clubCountry && CyrillicClubNameIndex.KeyOf(clubName) != null)
                {
                    if (!cyrillicClubs.TryGetValue(clubCountry.Id, out cyrillic))
                        cyrillicClubs[clubCountry.Id] = cyrillic = await LoadCyrillicClubsAsync(clubCountry.Id);
                    if (cyrillic.Find(clubName) is int sameClubId)
                    {
                        club = await _db.Clubs.AsNoTracking().FirstAsync(c => c.Id == sameClubId);
                        diagnosticLog.Add($"Club by spelling: '{clubName}' → #{club.Id} '{club.Name}'");
                    }
                    // Протокол обрезал имя на 30-м знаке (Р145).
                    else if (fileCutsClubNames && cyrillic.FindTruncated(clubName) is int cutClubId)
                    {
                        club = await _db.Clubs.AsNoTracking().FirstAsync(c => c.Id == cutClubId);
                        diagnosticLog.Add($"Club by truncated name: '{clubName}' → #{club.Id} '{club.Name}'");
                    }
                }

                if (club == null)
                {
                    club = new Club { Name = clubName, NameEn = clubNameEn, CountryId = country?.Id };

                    // Псевдоклуб: в графе клуба страна/сборная (Maccabiah: "USA",
                    // "Israel", "M25"). Метим флагом и привязываем страну по
                    // справочнику Countries (имя или alpha-3 код). «Лично» — пловец без клуба,
                    // тоже не клуб.
                    var pseudoCountry =
                        countryByName.GetValueOrDefault(clubName.Trim())
                        ?? countryByName.GetValueOrDefault(clubNameEn.Trim())
                        ?? countryCache.GetValueOrDefault(clubName.Trim());
                    if (pseudoCountry != null || PseudoTeamNames.Contains(clubName.Trim()) || clubName == NoClubName
                        || UnattachedClubName.Matches(clubName))
                    {
                        club.IsPseudo = true;
                        club.CountryId ??= pseudoCountry?.Id;
                        diagnosticLog.Add($"Pseudo club (country/team/unattached in club column): '{clubName}'");
                    }

                    _db.Clubs.Add(club);
                    await _db.SaveChangesAsync();
                    if (!club.IsPseudo) cyrillic?.Add(clubName, club.Id);
                }
                clubCache[clubKey] = club;
            }
        }

        // Индекс старых названий клубов (Н5): прежние названия из ClubNames + названия надгробий,
        // цепочки склеек — до живого клуба. Справочник клубов — сотни строк, названий — единицы.
        private async Task<ClubAliasIndex> LoadClubAliasesAsync()
        {
            var clubs = await _db.Clubs.AsNoTracking()
                .Select(c => new ClubAliasClub(c.Id, c.Name, c.NameEn, c.MergedIntoId, c.IsPseudo))
                .ToListAsync();
            var names = await _db.ClubNames.AsNoTracking()
                .Select(n => new ClubAliasName(n.Id, n.ClubId, n.Name, n.NameEn, n.Kind))
                .ToListAsync();
            return new ClubAliasIndex(clubs, names);
        }

        private async Task<CyrillicClubNameIndex> LoadCyrillicClubsAsync(int countryId) =>
            new(await _db.Clubs.AsNoTracking()
                .Where(c => c.CountryId == countryId)
                .Select(c => new ClubAliasClub(c.Id, c.Name, c.NameEn, c.MergedIntoId, c.IsPseudo))
                .ToListAsync());

        // 5. Swimmer — ImportSwimmerResolver: поиск карточки, новая карточка, страж тёзок.
        private async Task ResolveSwimmerAsync(ResultJsonItem item)
        {
            (swimmer, swimmerKeyEn) = await swimmers.ResolveAsync(item, club, competition.Id, competition.EventId);

            // Дополнение данных спортсмена из результата (Gender, ClubId, CountryId)
            EnrichSwimmerFromResult(swimmer, item.EventStyleGender, club, country);

            // Дозаполнение пустых EN-имён у существующего пловца (двуязычный импорт)
            swimmers.FillEnglishName(swimmer, item, swimmerKeyEn);
        }

        // 6. Relay — created but NOT saved yet; will be inserted via ResultRecord.Relay navigation.
        // Структурный состав ног (RelayMembers) резолвим по именам легов из парсера —
        // тем же матчингом, что и обычных пловцов, — чтобы эстафета была видна каждому
        // участнику, а не только «владельцу» строки (первой ноге).
        private async Task BuildRelayAsync(ResultJsonItem item)
        {
            relay = null;
            if (item.IsRelay == true)
            {
                relay = new Relay
                {
                    TeamName = item.RelayTeamName,
                    SwimmersName = item.RelaySwimmersName
                };
                relay.Members = await swimmers.ResolveRelayMembersAsync(item.RelaySwimmers, club);
                if (item.RelaySwimmers?.Any(l => !string.IsNullOrWhiteSpace(l.SplitTime)) == true)
                    competitionsWithSplits.Add(competition.Id);
            }
            else if (!string.IsNullOrWhiteSpace(item.TimeSplit))
            {
                competitionsWithSplits.Add(competition.Id);
            }
        }

        // 7. Gallery — created but NOT saved yet; will be inserted via ResultRecord.Gallery navigation
        private void BuildGallery(ResultJsonItem item)
        {
            gallery = null;
            if (item.Gallery != null && item.Gallery.Count > 0)
            {
                gallery = new Gallery();
                foreach (var gi in item.Gallery)
                {
                    gallery.Items.Add(new GalleryItem
                    {
                        Type = gi.Type ?? "image",
                        SourceType = gi.SourceType,
                        Url = gi.Url,
                        Code = gi.Code
                    });
                }
            }
        }

        // 8. ResultRecord — added to batch; Relay and Gallery inserted via navigation on batch save
        private void AddRecord(ResultJsonItem item)
        {
            var placedWithoutTime = item.TimeFail && SuspectReasons.IsPlacedWithoutTime(
                item.IsRelay == true, ParseTimeToMs(item.Time), item.TimeFailNote, item.Position);
            var record = new ResultRecord
            {
                CompetitionId = competition.Id,
                SwimmerId = swimmer.Id,
                ClubId = club.Id,
                ClubNameId = clubNameId,
                StyleId = style.Id,
                // Страна результата: явная из протокола, иначе — от псевдоклуба-сборной.
                CountryId = country?.Id ?? (club.IsPseudo ? club.CountryId : null),
                Relay = relay,      // EF Core inserts Relay and sets RelayId
                Gallery = gallery,  // EF Core inserts Gallery + GalleryItems and sets GalleryId
                CompetitionDate = ParseDate(item.Date),
                Distance = item.EventStyleLen ?? string.Empty,
                // Эстафета с неизвестным полом и смешанным составом — mixed (Э4); ключ
                // upsert это не ломает: ResultMatcher.KeyGender считает none и mixed одним.
                Gender = relay != null
                    ? RelayGender.Resolve(item.EventStyleGender, relay.Members.Select(m =>
                        swimmers.GenderOf(m.SwimmerId)))
                    : ResolveResultGender(item.EventStyleGender, swimmer, false),
                AgeGroup = item.AgeGroup ?? string.Empty,
                EventStyleAge = item.EventStyleAge ?? string.Empty,
                EventCategory = string.IsNullOrWhiteSpace(item.EventCategory) ? null : item.EventCategory,
                HeatType = string.IsNullOrWhiteSpace(item.HeatType) ? null : item.HeatType,
                Round = string.IsNullOrWhiteSpace(item.Round) ? null : item.Round,
                OfficialClubPoints = item.OfficialClubPoints,
                EntryRank = string.IsNullOrWhiteSpace(item.EntryRank) ? null : Truncate(item.EntryRank.Trim(), 20),
                AchievedRank = string.IsNullOrWhiteSpace(item.AchievedRank) ? null : Truncate(item.AchievedRank.Trim(), 20),
                SeriesPoints = item.SeriesPoints,
                // Место есть только у ДОПЛЫВШЕГО. У DQ / NS / DNS число в первой
                // колонке протокола местом не является — в одном заплыве оно
                // повторяется у разных снятых, — и, попав в базу, оно доезжает до
                // витрины как «#2 🥈» рядом со словом DSQ (инцидент И-18,
                // docs/data-integrity.md). Режем на ЗАПИСИ: иначе про это правило
                // обязан помнить каждый читающий репозиторий, а их полдюжины.
                // Исключение — Р90: место без времени и без статуса (время не записали) остаётся,
                // как напечатано; строка считается проплытой, её пометит проверка качества.
                Position = item.TimeFail && !placedWithoutTime ? null : item.Position,
                PositionAgeGroup = item.TimeFail && !placedWithoutTime ? null : item.PositionAgeGroup,
                Heat = item.Heat ?? 0,
                Lane = item.Lane ?? 0,
                TimeMillisecond = ParseTimeToMs(item.Time),
                TimeOriginal = item.Time ?? string.Empty,
                TimeSplit = item.TimeSplit ?? string.Empty,
                TimeFail = item.TimeFail && !placedWithoutTime,
                TimeFailNote = item.TimeFailNote,
                InternationalPoints = item.InternationalPoints ?? 0,
                Note = item.Note,
                // Пометка из превью — сразу РУЧНАЯ: её поставил человек, и переживать
                // она должна и скан, и переимпорт (см. ApplyPayloadUpdate).
                SuspectIsManual = !string.IsNullOrWhiteSpace(item.SuspectNote),
                SuspectReason = string.IsNullOrWhiteSpace(item.SuspectNote) ? null : SuspectReasons.Manual,
                SuspectNote = string.IsNullOrWhiteSpace(item.SuspectNote)
                    ? null
                    : Truncate(item.SuspectNote.Trim(), 300)
            };

            if (record.SuspectIsManual) suspectFlagged++;

            resultBatch.Add(record);
            created++;
        }

        // При наличии ошибок — откатываем всё соревнование целиком.
        private async Task<ImportResult?> RollBackOnRowErrorsAsync()
        {
            if (errors > 0)
            {
                await tx.RollbackAsync();
                return new ImportResult
                {
                    TotalRows = items.Count,
                    Created = 0,
                    Skipped = skipped,
                    Errors = errors,
                    ErrorMessages = errorMessages,
                    DiagnosticLog = diagnosticLog,
                    Message = $"Import rolled back: {errors} errors out of {items.Count} rows — no data was saved"
                };
            }
            return null;
        }

        // === Upsert: матчинг старых/новых результатов по соревнованиям, помеченным выше ===
        // (import-upsert-plan.md, шаг 2). Для каждого upsert-соревнования: сматченные строки
        // обновляются на месте (Id сохранён — UserMedia/HubGroupMedia не рвутся), новые
        // добавляются как обычно, исчезнувшие удаляются, если на них не навешано медиа.
        private async Task UpsertAsync()
        {
            updatedCount = 0; deletedCount = 0; skippedWithMediaCount = 0;
            orphanCandidateSwimmerIds = new HashSet<int>();

            foreach (var competitionId in upsertCompetitionIds)
            {
                var newRowsForComp = resultBatch.Where(r => r.CompetitionId == competitionId).ToList();

                var oldRows = await _db.Results
                    .Where(r => r.CompetitionId == competitionId)
                    .Include(r => r.Relay)
                        .ThenInclude(rl => rl!.Members)
                    .Include(r => r.Gallery)
                        .ThenInclude(g => g!.Items)
                    .ToListAsync();

                var match = ResultMatcher.Match(
                    oldRows, newRowsForComp,
                    ResultMatcher.KeyOfPersisted, ResultMatcher.KeyOfTransient,
                    ResultMatcher.DiscriminatorOfPersisted, ResultMatcher.DiscriminatorOfTransient);

                // Тот же пловец под другим полом (И-63): пол в базе выровнял человек — не откатываем.
                var crossGender = match.CrossGender.Select(p => p.Old).ToHashSet();

                foreach (var (old, incoming) in match.Matched)
                {
                    if (old.SwimmerId != incoming.SwimmerId)
                        orphanCandidateSwimmerIds.Add(old.SwimmerId); // может осиротеть анонимная заглушка (Р5, Маккабиада-кейс)

                    var storedGender = old.Gender;
                    ApplyPayloadUpdate(old, incoming);
                    if (crossGender.Contains(old))
                    {
                        old.Gender = storedGender;
                        diagnosticLog.Add($"Upsert: result {old.Id} — пол в файле {incoming.Gender}, в базе {storedGender}; оставлен хранимый (И-63)");
                    }
                    ApplyRelayUpdate(_db, old, incoming);
                    ApplyGalleryUpdate(_db, old, incoming);

                    // Не вставляем строку-«двойник» отдельным INSERT — она смёржена в old.
                    resultBatch.Remove(incoming);
                    updatedCount++;
                }

                if (!deleteMissing)
                {
                    // DeleteMissing=false (default, ImportModels.cs): исчезнувшие из файла результаты
                    // остаются нетронутыми — никакого удаления и, соответственно, никакой чистки
                    // Relay/Gallery/пловцов-заглушек по ним (инцидент 2026-07-20: partial-переимпорт
                    // с OverwriteExisting без явного согласия на удаление снёс 661 из 915 результатов).
                    if (match.Deleted.Count > 0)
                        diagnosticLog.Add($"Upsert: {match.Deleted.Count} результат(ов) в comp {competitionId} отсутствуют в файле, но DeleteMissing=false — оставлены как есть");
                }
                else
                {
                    foreach (var old in match.Deleted)
                    {
                        // Источник без эстафет (пособытийные страницы loglig) не вправе объявлять
                        // эстафеты исчезнувшими — они живут от PDF-импорта.
                        if (preserveRelays && old.RelayId != null)
                        {
                            diagnosticLog.Add($"Upsert: эстафета {old.Id} (comp {competitionId}) сохранена — источник эстафет не несёт (PreserveRelays)");
                            continue;
                        }
                        // Файл одних эстафет (Р107) не вправе объявлять исчезнувшими личные строки.
                        if (preserveIndividuals && old.RelayId == null)
                            continue;

                        var hasMedia = await _db.UserMedia.AnyAsync(m => m.ResultId == old.Id)
                            || await _db.HubGroupMedia.AnyAsync(m => m.ResultId == old.Id);
                        if (hasMedia)
                        {
                            skippedWithMediaCount++;
                            diagnosticLog.Add($"Upsert: result {old.Id} (comp {competitionId}) исчез из файла, но на нём есть UserMedia/HubGroupMedia — не удалён, разберитесь руками");
                            continue;
                        }

                        orphanCandidateSwimmerIds.Add(old.SwimmerId);

                        // Relay/Gallery — приватные 1:1-довески результата (Р4): при удалении результата
                        // становятся сиротами, подчищаем вместе с ним.
                        if (old.Relay != null)
                            _db.Relays.Remove(old.Relay);
                        if (old.Gallery != null)
                        {
                            if (old.Gallery.Items.Count > 0)
                                _db.GalleryItems.RemoveRange(old.Gallery.Items);
                            _db.Galleries.Remove(old.Gallery);
                        }

                        _db.Results.Remove(old);
                        deletedCount++;
                    }
                }
            }
        }

        // Batch insert: saves modified Swimmers + Relays + Galleries + GalleryItems + Results in one round trip
        private async Task SaveBatchAsync()
        {
            if (resultBatch.Count > 0)
                _db.Results.AddRange(resultBatch);

            await _db.SaveChangesAsync();
        }

        // Чистка сиротевших пловцов-заглушек после upsert (Р5) — тот же фильтр сиротства,
        // что и при удалении соревнования целиком (DeleteCompetitionCoreAsync). ExecuteDeleteAsync
        // здесь не годится (InMemory-провайдер тестов его не поддерживает, а сирот в один
        // upsert-запуск обычно единицы) — грузим и удаляем через tracked Remove.
        private async Task RemoveOrphanSwimmersAsync()
        {
            if (orphanCandidateSwimmerIds.Count > 0)
            {
                var orphanSwimmers = await _db.Swimmers
                    .Where(s => orphanCandidateSwimmerIds.Contains(s.Id))
                    .Where(s => !_db.Results.Any(r => r.SwimmerId == s.Id)
                        && !_db.RelayMembers.Any(m => m.SwimmerId == s.Id)  // нога эстафеты (FK Restrict) — не сирота
                        && !_db.HubGroupMembers.Any(m => m.SwimmerId == s.Id)
                        && !_db.HubGroupUserMembers.Any(m => m.SwimmerId == s.Id)
                        && !_db.UserFavorites.Any(f => f.SwimmerId == s.Id)
                        && !_db.UserMedia.Any(m => m.SwimmerId == s.Id)
                        && !_db.HubGroupMedia.Any(m => m.SwimmerId == s.Id)
                        && !_db.TrainingResults.Any(t => t.SwimmerId == s.Id)
                        && !_db.AppUsers.Any(u => u.SwimmerId == s.Id))
                    .ToListAsync();
                if (orphanSwimmers.Count > 0)
                {
                    _db.Swimmers.RemoveRange(orphanSwimmers);
                    await _db.SaveChangesAsync();
                }
            }
        }

        // Пересчёт диапазона дат события по всем его дням (min/max distinct дат).
        private async Task UpdateEventDatesAsync()
        {
            if (targetEvent != null)
            {
                var dayDates = await _db.Competitions
                    .Where(c => c.EventId == targetEvent.Id)
                    .Select(c => c.Date)
                    .ToListAsync();

                var parsed = dayDates
                    .Select(ParseDate)
                    .Where(d => d != DateTime.MinValue)
                    .Select(DateOnly.FromDateTime)
                    .ToList();

                if (parsed.Count > 0)
                {
                    targetEvent.StartDate = parsed.Min();
                    targetEvent.EndDate = parsed.Max();
                    await _db.SaveChangesAsync();
                }
            }
        }

        // Промежуточные: только ставим, не снимаем (см. Competition.HasSplits).
        private async Task MarkSplitsAsync()
        {
            if (competitionsWithSplits.Count > 0)
            {
                foreach (var c in await _db.Competitions
                             .Where(c => competitionsWithSplits.Contains(c.Id) && !c.HasSplits).ToListAsync())
                    c.HasSplits = true;
                await _db.SaveChangesAsync();
                diagnosticLog.Add($"Промежуточные эстафет есть — HasSplits у соревнований: {string.Join(", ", competitionsWithSplits)}");
            }
        }

        // «Результаты неполные» (Р114, PartialResultsRule): по строкам КАЖДОГО дня этого файла —
        // проплыты ли все события. Ставит, обновляет или снимает отметку у дня; «принято как
        // есть» переживает повторный импорт того же неполного протокола. Импорт только личных
        // или только эстафет (пособытийный забор loglig, PreserveRelays/PreserveIndividuals) —
        // не весь протокол, судить о полноте по нему нельзя: отметку не трогаем.
        private async Task MarkPartialResultsAsync()
        {
            if (preserveRelays || preserveIndividuals || progressRows.Count == 0) return;
            var now = DateTime.UtcNow;
            var ids = progressRows.Keys.ToList();
            var changed = false;
            foreach (var c in await _db.Competitions.Where(c => ids.Contains(c.Id)).ToListAsync())
            {
                var before = PartialResultsState.Of(c);
                var after = PartialResultsRule.Apply(before, CompetitionProgress.Evaluate(progressRows[c.Id]), now);
                if (after == before) continue;
                after.WriteTo(c);
                changed = true;
                diagnosticLog.Add(after.Note is null
                    ? $"Результаты полные — отметка «неполные» снята у соревнования #{c.Id}"
                    : $"Результаты неполные у соревнования #{c.Id}{(after.AcceptedAt is null ? "" : " (принято как есть)")}: {after.Note}");
            }
            if (changed) await _db.SaveChangesAsync();
        }

        // Штамп OrgCompId (compID сайта) на «первичное» соревнование этого импорта — приходит
        // только из Discovery-импорта. OrgCompId уникален (partial UNIQUE), поэтому держит его
        // один ряд (для многодневных — первый затронутый; кросс-линк резолвит его к событию).
        private async Task StampOrgCompIdAsync()
        {
            if (orgCompId is int oc && touchedCompetitionKeys.Count > 0)
            {
                var primary = competitionCache[touchedCompetitionKeys[0]];
                if (primary.OrgCompId != oc)
                {
                    var takenByOther = await _db.Competitions.AnyAsync(c => c.OrgCompId == oc && c.Id != primary.Id);
                    if (takenByOther)
                        diagnosticLog.Add($"OrgCompId {oc} уже занят другим соревнованием — штамп пропущен");
                    else
                    {
                        primary.OrgCompId = oc;
                        await _db.SaveChangesAsync();
                    }
                }

                // Д2: штамп ещё и на СОБЫТИИ — иначе у многодневки идентичность есть только у
                // первого дня (AK на Competition.OrgCompId уникален, трём дням его не раздать),
                // и переимпорт снова искал бы дни 2–3 по названию.
                var stampEventId = primary.EventId ?? competitionCache[touchedCompetitionKeys[0]].EventId;
                if (stampEventId is int evId)
                {
                    var ev = await _db.CompetitionEvents.FirstOrDefaultAsync(e => e.Id == evId);
                    if (ev != null && ev.OrgCompId != oc)
                    {
                        ev.OrgCompId = oc;
                        await _db.SaveChangesAsync();
                        diagnosticLog.Add($"Идентичность: событие {evId} помечено compID {oc}");
                    }
                }

                // Источник стартового протокола (CompetitionSources). Отдельная от штампа связь:
                // штамп на соревновании ОДИН (AK уникален), а источников у старта бывает несколько
                // — окружные протоколы одного чемпионата лежат под разными compID. Заводим здесь,
                // чтобы у нового соревнования таб Start list появлялся сам, без похода в админку.
                var linked = await _db.CompetitionSources
                    .AnyAsync(cs => cs.CompetitionId == primary.Id && cs.OrgCompId == oc);
                if (!linked)
                {
                    var disc = await _db.DiscoveredCompetitions.AsNoTracking()
                        .Where(d => d.OrgCompId == oc)
                        .Select(d => new { d.Name, d.DateStart })
                        .FirstOrDefaultAsync();
                    _db.CompetitionSources.Add(new CompetitionSource
                    {
                        CompetitionId = primary.Id,
                        OrgCompId = oc,
                        // Дата — календарная, поэтому из «Входящих» берём её как Unspecified:
                        // колонка timestamp without time zone, а DateStart там timestamptz.
                        SourceDate = disc != null
                            ? DateTime.SpecifyKind(disc.DateStart, DateTimeKind.Unspecified)
                            : NullableDate(primary.Date),
                        SourceName = disc?.Name ?? primary.SubName ?? primary.Name,
                        SortOrder = 0
                    });
                    await _db.SaveChangesAsync();
                    diagnosticLog.Add($"Стартовый протокол: соревнование {primary.Id} ← источник compID {oc}");
                }
            }
        }

        // Запись в историю импортов — одна запись на весь импорт файла
        private async Task WriteImportHistoryAsync()
        {
            if (created > 0 && touchedCompetitionKeys.Count > 0)
            {
                var firstComp = competitionCache[touchedCompetitionKeys[0]];
                _db.ImportHistory.Add(new ImportHistory
                {
                    CompetitionId = firstComp.Id,
                    ImportFileName = fileName ?? "unknown.json",
                    ImportDate = DateTime.UtcNow,
                    Approved = false
                });
                await _db.SaveChangesAsync();
            }
        }

        // Объединённые места материализованы в строках результатов, а импорт их меняет:
        // без пересчёта тоггл «Combine All Results» показал бы пустоту у свежих соревнований
        // (docs/points-rules-per-competition-plan.md §3.4 — главный риск материализации).
        // Считается по СОБЫТИЮ целиком, поэтому одного дня многодневки достаточно.
        private async Task RecalcCombinedAsync()
        {
            var recalculatedRows = 0;
            if (_recalc is not null && touchedCompetitionKeys.Count > 0)
            {
                var touchedIds = touchedCompetitionKeys
                    .Select(k => competitionCache[k].Id)
                    .Distinct()
                    .ToList();

                // Импорт уже закоммичен — упасть на пересчёте нельзя, иначе загруженные результаты
                // откатятся из-за производной величины. Ошибку показываем в логе импорта:
                // починить можно прогоном `dotnet run -- --recalc-combined`.
                try
                {
                    foreach (var compId in touchedIds)
                        recalculatedRows += await _recalc.RecalculateCompetitionAsync(compId);

                    if (recalculatedRows > 0)
                        diagnosticLog.Add($"Combine All Results: пересчитано строк — {recalculatedRows}");
                }
                catch (Exception ex)
                {
                    diagnosticLog.Add(
                        $"Combine All Results: пересчёт не удался ({ex.GetType().Name}: {ex.Message}). " +
                        "Импорт сохранён; выполните `dotnet run -- --recalc-combined`.");
                }
            }
        }

        // Скан качества по импортированным дням (Р70) — ПОСЛЕ коммита и в try/catch, как пересчёт:
        // прибор не имеет права уронить загруженное. Ручные пометки скан не трогает.
        private async Task ScanQualityAsync()
        {
            if (_suspects is not null && touchedCompetitionKeys.Count > 0)
            {
                // Область — как у кнопки «Качество»: событие целиком, если оно есть (правила сравнивают
                // дни между собой, и скан одного дня снял бы пометки, которые держатся на соседних).
                var scopes = touchedCompetitionKeys
                    .Select(k => competitionCache[k])
                    .Select(c => c.EventId is int eid ? (EventId: (int?)eid, CompetitionId: (int?)null) : (null, c.Id))
                    .Distinct()
                    .ToList();
                try
                {
                    int flagged = 0, cleared = 0, manualKept = 0;
                    foreach (var (eventId, competitionId) in scopes)
                    {
                        var scan = await _suspects.ScanAsync(eventId, competitionId);
                        flagged += scan.Flagged;
                        cleared += scan.Cleared;
                        manualKept += scan.ManualKept;
                    }
                    diagnosticLog.Add($"Качество: помечено {flagged}, снято {cleared}, ручных сохранено {manualKept}");
                }
                catch (Exception ex)
                {
                    diagnosticLog.Add(
                        $"Качество: скан не удался ({ex.GetType().Name}: {ex.Message}). " +
                        "Импорт сохранён; выполните `dotnet run -- --quality-scan <eventId>`.");
                }
            }
        }

        // Выпуск серии турнира (docs/plans/official-awards-plan.md §5.8): серия — по ключевой фразе в
        // названии, часть — по возрастам пловцов дня. Привязывает только однозначное и только
        // непривязанные дни; почему не привязал — в лог. После коммита и в try/catch, как скан качества:
        // ДО проверок Health, чтобы series.* видели привязку.
        private async Task BindSeriesAsync()
        {
            if (_seriesBinder is null || touchedCompetitionKeys.Count == 0) return;
            try
            {
                var ids = touchedCompetitionKeys.Select(k => competitionCache[k].Id).Distinct().ToList();
                foreach (var b in await _seriesBinder.BindAsync(ids))
                {
                    if (b.BoundNow)
                        diagnosticLog.Add($"Серия: #{b.CompetitionId} → «{b.SeriesName}» · {b.CurrentPartName} ({b.Reason}). " +
                                          "Сверьте регламент выпуска на /Admin/Series");
                    else if (b.CurrentPartId is null)
                        diagnosticLog.Add($"Серия: #{b.CompetitionId} подходит под «{b.SeriesName ?? "?"}», не привязан — {b.Reason}. " +
                                          "Привяжите на /Admin/Series");
                }
            }
            catch (Exception ex)
            {
                diagnosticLog.Add($"Серия: привязка не удалась ({ex.GetType().Name}: {ex.Message}). " +
                                  "Импорт сохранён; привяжите день на /Admin/Series");
            }
        }

        // Невозможные этапы эстафет (Р82) по импортированным дням — тем же правилом, что доклейка и
        // чистка. Сборка мастерских эстафет кладёт этапы ног в обход доклейки, так что без этого шага
        // каждый перезалив возвращал сбои касания. После коммита и в try/catch, как скан качества.
        private async Task ClearImplausibleLegsAsync()
        {
            if (_legCleanup is null || touchedCompetitionKeys.Count == 0) return;
            try
            {
                var ids = touchedCompetitionKeys.Select(k => competitionCache[k].Id).Distinct().ToList();
                var report = await _legCleanup.RunAsync(apply: true, ids);
                if (report.Rows.Count > 0)
                    diagnosticLog.Add($"Этапы эстафет: невозможный этап у {report.Rows.Count} команд — " +
                                      $"обнулено {report.LegsCleared} ног (Р82, аудит relay.splits-clear)");
            }
            catch (Exception ex)
            {
                diagnosticLog.Add($"Этапы эстафет: проверка не удалась ({ex.GetType().Name}: {ex.Message}). " +
                                  "Импорт сохранён; выполните `dotnet run -- --clear-implausible-legs --apply`.");
            }
        }

        // Сверка с файлом (Д1, docs/data-integrity.md). Как и пересчёт выше — ПОСЛЕ коммита
        // и в try/catch: прибор не имеет права уронить уже загруженные результаты.
        private async Task ReconcileWithFileAsync()
        {
            reconciliationSummary = "";
            reconciliationMismatches = 0;
            try
            {
                var competitionIds = expectedByEvent.Keys.Select(k => k.CompetitionId).Distinct().ToList();
                if (competitionIds.Count > 0)
                {
                    // Сверка сравнивает файл с тем, что этот файл ВПРАВЕ был принести. Источник
                    // без эстафет (пособытийные страницы loglig, PreserveRelays) их не несёт и
                    // не удаляет — считать их «лишними строками в БД» значит объявлять
                    // расхождение там, где всё сделано намеренно (1581: файл 3466, БД 3561).
                    var actualRaw = await _db.Results.AsNoTracking()
                        .Where(r => competitionIds.Contains(r.CompetitionId))
                        .Where(r => !preserveRelays || r.RelayId == null)
                        .Where(r => !preserveIndividuals || r.RelayId != null)
                        .Select(r => new
                        {
                            r.CompetitionId,
                            StyleName = r.Style != null ? r.Style.Name : "",
                            r.Distance,
                            IsRelay = r.RelayId != null,
                            r.EventCategory
                        })
                        .ToListAsync();

                    var actualByEvent = actualRaw
                        .GroupBy(r => (r.CompetitionId, Key: ImportReconciler.EventKey(
                            r.StyleName, r.Distance, r.IsRelay, r.EventCategory)))
                        .ToDictionary(g => (g.Key.CompetitionId, g.Key.Key), g => g.Count());

                    var rows = ImportReconciler.Build(expectedByEvent, actualByEvent);
                    var stamp = DateTime.UtcNow;

                    // Добавка к уже загруженному дню (вечер, эстафеты — затягивание по частям):
                    // сравниваем с предыдущей сверкой дня, ImportReconciler.IsAddition.
                    var previousTotals = await _db.ImportReconciliations.AsNoTracking()
                        .Where(r => competitionIds.Contains(r.CompetitionId) && r.EventKey == "")
                        .GroupBy(r => r.CompetitionId)
                        .Select(g => new
                        {
                            CompetitionId = g.Key,
                            Actual = g.OrderByDescending(x => x.ImportedAt).ThenByDescending(x => x.Id)
                                .Select(x => x.ActualRows).First()
                        })
                        .ToDictionaryAsync(x => x.CompetitionId, x => x.Actual);
                    var additions = rows
                        .Where(r => r.EventKey.Length == 0)
                        .Where(t => ImportReconciler.IsAddition(
                            previousTotals.TryGetValue(t.CompetitionId, out var prev) ? prev : (int?)null,
                            t, rows.Where(r => r.CompetitionId == t.CompetitionId)))
                        .Select(t => t.CompetitionId)
                        .ToHashSet();

                    _db.ImportReconciliations.AddRange(rows.Select(r => new ImportReconciliation
                    {
                        CompetitionId = r.CompetitionId,
                        ImportedAt = stamp,
                        ImportFileName = fileName ?? "unknown.json",
                        EventKey = r.EventKey,
                        ExpectedRows = r.Expected,
                        ActualRows = r.Actual,
                        Status = r.Status
                    }));
                    await _db.SaveChangesAsync();

                    reconciliationMismatches = rows.Count(r => r.EventKey.Length > 0 && r.IsMismatch
                                                              && !additions.Contains(r.CompetitionId));
                    reconciliationSummary = ImportReconciler.Describe(rows, additions);
                    diagnosticLog.Add(reconciliationSummary);
                }
            }
            catch (Exception ex)
            {
                diagnosticLog.Add($"Сверка с файлом не выполнена ({ex.GetType().Name}: {ex.Message}). Импорт сохранён.");
            }
        }

        // Согласование пола карточек (решение 2026-08-23): пол человека живёт в ОДНОМ месте —
        // в карточке пловца, и её надо держать в согласии с протоколами. Идёт до прогона
        // проверок, чтобы results.gender-vs-card увидел уже поправленное.
        private async Task AlignGendersAsync()
        {
            try
            {
                _db.ChangeTracker.Clear();
                var genderSummary = await _svc.AlignSwimmerGendersAsync();
                if (genderSummary.Length > 0) diagnosticLog.Add(genderSummary);
            }
            catch (Exception ex)
            {
                diagnosticLog.Add($"Согласование пола пловцов не выполнено ({ex.GetType().Name}: {ex.Message}). Импорт сохранён.");
            }
        }

        // Текущий клуб в карточке пловца (Р95): клуб последнего соревнования, у ЗАТРОНУТЫХ импортом
        // пловцов — со строками в днях импорта и с удалёнными строками (переимпорт с deleteMissing
        // мог снять последний старт). Раньше клуб писался только в пустое поле и не менялся
        // никогда: 538 карточек на проде 18.11.2026 держали старый клуб. С Р98 карточку здесь НЕ
        // меняем: пишем кандидата (Sys_SwimmerClubCandidates), а сверку с loglig делает фоновая
        // служба — сеть не внутри импорта. Закреплённых (ClubLocked) не трогает. Как и соседи —
        // после коммита и в try/catch.
        private async Task RefreshSwimmerClubsAsync()
        {
            if (_clubRefresh is null || touchedCompetitionKeys.Count == 0) return;
            try
            {
                _db.ChangeTracker.Clear();
                var touchedIds = touchedCompetitionKeys
                    .Select(k => competitionCache[k].Id).Distinct().ToList();
                var swimmerIds = await _db.Results.AsNoTracking()
                    .Where(r => touchedIds.Contains(r.CompetitionId) && r.RelayId == null)
                    .Select(r => r.SwimmerId)
                    .Distinct()
                    .ToListAsync();
                swimmerIds.AddRange(orphanCandidateSwimmerIds);

                var report = await _clubRefresh.RefreshAsync(swimmerIds, SwimmerClubChangeSources.Import, apply: true);
                if (report.Changes.Count > 0)
                    diagnosticLog.Add(
                        $"Кандидатов на смену клуба: {report.Changes.Count} (ждут сверки с loglig): "
                        + string.Join(", ", report.Changes.Take(10).Select(c =>
                            $"#{c.SwimmerId} «{c.FromClubName ?? "—"}» → «{c.ToClubName}»"))
                        + (report.Changes.Count > 10 ? " …" : ""));
                if (report.Withdrawn > 0)
                    diagnosticLog.Add($"Снято ждущих кандидатов на смену клуба: {report.Withdrawn} (клуб снова как в карточке).");
                if (report.MastersFlagged > 0)
                    diagnosticLog.Add(
                        $"Клуб по мастерс-стартам (Р109): флаг поставлен {report.MastersFlagged} пловцам — их клуб карточки "
                        + "теперь следует только мастерс-соревнованиям.");
            }
            catch (Exception ex)
            {
                diagnosticLog.Add(
                    $"Пересчёт клуба пловцов не выполнен ({ex.GetType().Name}: {ex.Message}). " +
                    "Импорт сохранён; догнать — `dotnet run -- --refresh-swimmer-clubs`.");
            }
        }

        // Общая категория открытой воды — места внутри пола (Р78). Строго ПОСЛЕ согласования
        // пола: пола в блоке «כללי» протокол не печатает, его только что дописал шаг выше.
        private async Task RerankOpenWaterAsync()
        {
            if (touchedCompetitionKeys.Count > 0)
            {
                try
                {
                    _db.ChangeTracker.Clear();
                    var touchedIds = touchedCompetitionKeys
                        .Select(k => competitionCache[k].Id).Distinct().ToList();
                    var reranked = await _svc.RerankOpenWaterOpenSectionsAsync(touchedIds);
                    if (reranked > 0)
                        diagnosticLog.Add($"Открытая вода: места общей категории пересчитаны по полу — строк {reranked}");
                }
                catch (Exception ex)
                {
                    diagnosticLog.Add(
                        $"Пересчёт мест общей категории открытой воды не выполнен ({ex.GetType().Name}: {ex.Message}). Импорт сохранён.");
                }
            }
        }

        // Сшивка стартового протокола с результатами (шаг С9, docs/plans/start-list-plan.md):
        // заявка получает свой результат либо становится неявкой. Идёт ДО скана качества — правилу
        // seed_time_jump (И-55) нужен уже проставленный ResultId — и ДО прогона проверок, чтобы
        // entries.no-show-unmatched увидел проставленные статусы. Сшивка смотрит только на день,
        // дисциплину, заплыв, дорожку и пловца, и шаги между ней и сканом её входа не меняют. Как и соседи —
        // после коммита и в try/catch: сшивка не имеет права уронить импорт.
        private async Task StitchStartListAsync()
        {
            if (_stitch is not null && touchedCompetitionKeys.Count > 0)
            {
                try
                {
                    _db.ChangeTracker.Clear();
                    var touchedIds = touchedCompetitionKeys
                        .Select(k => competitionCache[k].Id).Distinct().ToList();
                    var stitched = await _stitch.StitchCompetitionsAsync(touchedIds);

                    // Надёжные двойники неявок (решение Влада 25.11.2026): заявка на карточке с
                    // loglig-id, а результат «его же» — на свежей карточке. Склеили — сшиваем заново,
                    // чтобы неявка стала «проплыл». Свой try/catch: сбой склейки не отменяет сшивку.
                    if (_twinMerge is not null && stitched.Any(s => s.NoShow > 0))
                    {
                        try
                        {
                            _db.ChangeTracker.Clear();
                            var twins = await _twinMerge.MergeAsync(touchedIds);
                            if (twins.Merged.Count > 0)
                            {
                                diagnosticLog.Add($"Склеены двойники по неявкам ({twins.Merged.Count}): {string.Join(", ", twins.Merged)}");
                                _db.ChangeTracker.Clear();
                                stitched = await _stitch.StitchCompetitionsAsync(touchedIds);
                            }
                            if (twins.Skipped.Count > 0)
                                diagnosticLog.Add($"Двойники по неявкам не склеены ({twins.Skipped.Count}): {string.Join("; ", twins.Skipped)}");
                        }
                        catch (Exception ex)
                        {
                            diagnosticLog.Add($"Автосклейка двойников по неявкам не выполнена ({ex.GetType().Name}: {ex.Message}). Импорт сохранён.");
                        }
                    }

                    foreach (var s in stitched.Where(s => s.Entries > 0))
                        diagnosticLog.Add(
                            $"Стартовый протокол {s.OrgCompId}: заявок {s.Entries}, проплыли {s.Swum}, " +
                            $"без результата {s.NoShow}" +
                            (s.MatchedByDiscipline > 0 ? $" (по дисциплине, не по дорожке: {s.MatchedByDiscipline})" : "")
                            + (s.Unlinked > 0 ? $", не привязано к дню {s.Unlinked}" : ""));
                }
                catch (Exception ex)
                {
                    diagnosticLog.Add(
                        $"Сшивка стартового протокола не выполнена ({ex.GetType().Name}: {ex.Message}). Импорт сохранён.");
                }
            }
        }

        // Пересборка составов групп, подписанных на клубы этого импорта (docs/plans/
        // hubgroup-club-subscription-plan.md П2): пловец, впервые выступивший за клуб, попадает в
        // состав, выпавший из окна активности — уходит. Только клубы этого импорта: чужие составы
        // от него не меняются. Как и соседи — после коммита и в try/catch.
        private async Task SyncClubGroupsAsync()
        {
            if (_clubSync is not null && touchedCompetitionKeys.Count > 0)
            {
                try
                {
                    _db.ChangeTracker.Clear();
                    var touchedIds = touchedCompetitionKeys
                        .Select(k => competitionCache[k].Id).Distinct().ToList();
                    var clubIds = await _db.Results.AsNoTracking()
                        .Where(r => touchedIds.Contains(r.CompetitionId))
                        .Select(r => r.ClubId)
                        .Distinct()
                        .ToListAsync();

                    var sync = await _clubSync.SyncClubsAsync(clubIds);
                    if (sync.Groups > 0)
                        diagnosticLog.Add(
                            $"Группы с подпиской на клуб: пересобрано {sync.Groups}, пловцов добавлено {sync.Added}, убрано {sync.Removed}");
                }
                catch (Exception ex)
                {
                    diagnosticLog.Add(
                        $"Пересборка групп по подписке на клуб не выполнена ({ex.GetType().Name}: {ex.Message}). " +
                        "Импорт сохранён; догнать — `dotnet run -- --hubgroup-club-sync`.");
                }
            }
        }

        // Прогон всех проверок данных (Д5, решение Р13). После коммита и в try/catch — прибор
        // не имеет права уронить уже загруженные результаты. Гоняем ВСЕ, а не только связанные
        // с этим соревнованием: импорт трогает и справочники (клубы, пловцы), а на 30к строк
        // это секунды. Запускается последним — чтобы ReconciliationMismatchCheck увидел строки
        // сверки, записанные выше.
        private async Task RunDataChecksAsync()
        {
            dataChecksSummary = "";
            dataCheckErrors = 0;
            dataCheckWarnings = 0;
            if (_checks is not null)
            {
                try
                {
                    // Импорт натащил в трекер десятки тысяч сущностей; всё уже сохранено и
                    // закоммичено, а DetectChanges на них стоил бы дороже самих проверок.
                    _db.ChangeTracker.Clear();

                    await _checks.RunAllAsync("import");

                    // Счётчики прогона включают и ПРИНЯТЫЕ находки: «31 предупреждение» читалось
                    // как «импорт что-то нашёл», хотя все 31 разобраны раньше. Открытые и принятые
                    // берём из состояния реестра — те же числа, что у дашборда и /Admin/Health.
                    var (_, states) = await _checks.GetStateAsync();
                    dataCheckErrors = states.Where(s => s.Severity == DataCheckSeverity.Error).Sum(s => s.Open);
                    dataCheckWarnings = states.Where(s => s.Severity == DataCheckSeverity.Warning).Sum(s => s.Open);
                    var accepted = states.Sum(s => s.Accepted);
                    var acceptedNote = accepted > 0 ? $"принятых раньше — {accepted}" : "";
                    dataChecksSummary = (dataCheckErrors, dataCheckWarnings, accepted) switch
                    {
                        (0, 0, 0) => "Проверки данных: чисто.",
                        (0, 0, _) => $"Проверки данных: открытых нет ({acceptedNote}).",
                        _ => $"Проверки данных: открытых ошибок — {dataCheckErrors}, предупреждений — {dataCheckWarnings}" +
                             (accepted > 0 ? $"; {acceptedNote}." : ".")
                    };
                    diagnosticLog.Add(dataChecksSummary);
                }
                catch (Exception ex)
                {
                    diagnosticLog.Add(
                        $"Проверки данных не выполнены ({ex.GetType().Name}: {ex.Message}). " +
                        "Импорт сохранён; прогнать вручную — /Admin/Health или `dotnet run -- --check-data`.");
                }
            }
        }

        private async Task<ImportResult> FinishAsync()
        {
            await _cache.InvalidateAllAsync(fileName is null ? "импорт протокола" : $"импорт протокола {fileName}");

            // insertedCount — реально вставленные строки resultBatch (после того как сматченные
            // upsert-строки были из него удалены выше); created включает и их (полный успешный проход).
            var insertedCount = resultBatch.Count;
            var message = upsertCompetitionIds.Count > 0
                ? $"Import complete (upsert): {updatedCount} updated, {insertedCount} inserted"
                    + (deleteMissing
                        ? $", {deletedCount} deleted" + (skippedWithMediaCount > 0 ? $", {skippedWithMediaCount} skipped (медиа)" : "")
                        : " (DeleteMissing off — исчезнувшие из файла результаты не удалялись)")
                : $"Import complete: {created} created, {skipped} skipped, {errors} errors";

            return new ImportResult
            {
                TotalRows = items.Count,
                Created = created,
                Skipped = skipped,
                Errors = errors,
                ErrorMessages = errorMessages,
                DiagnosticLog = diagnosticLog,
                Updated = updatedCount,
                Inserted = insertedCount,
                Deleted = deletedCount,
                SkippedWithMedia = skippedWithMediaCount,
                Reconciliation = reconciliationSummary,
                ReconciliationMismatches = reconciliationMismatches,
                DataChecks = dataChecksSummary,
                DataCheckErrors = dataCheckErrors,
                DataCheckWarnings = dataCheckWarnings,
                SuspectFlagged = suspectFlagged,
                CompetitionIds = touchedCompetitionKeys.Select(k => competitionCache[k].Id).Where(id => id != 0).Distinct().ToList(),
                Message = message
            };
        }
    }

    /// <summary>
    /// Upsert (Р3): копирует payload-поля новой (несохранённой) строки результата в старую
    /// (уже в БД, tracked). Identity-поля ключа матчинга (CompetitionId/StyleId/Distance/Gender/
    /// Heat/Lane) не трогаем — они и так совпали. SwimmerId/ClubId/CountryId — тоже payload:
    /// переимпорт может заменить анонимную заглушку именованным пловцом (Р5).
    /// Исключение — Gender: у эстафет ключ склеивает none и mixed (<c>ResultMatcher.KeyGender</c>),
    /// так что «совпал» не значит «равен», и без присваивания старое none переживало любой
    /// переимпорт (5 строк Маккабии мастерс, 22.09.2026). Ключ совпал — присваивать безопасно.
    /// </summary>
    private static void ApplyPayloadUpdate(ResultRecord old, ResultRecord incoming)
    {
        old.Gender = incoming.Gender;
        old.SwimmerId = incoming.SwimmerId;
        old.ClubId = incoming.ClubId;
        old.ClubNameId = incoming.ClubNameId;
        old.CountryId = incoming.CountryId;
        old.CompetitionDate = incoming.CompetitionDate;
        old.AgeGroup = incoming.AgeGroup;
        old.EventStyleAge = incoming.EventStyleAge;
        old.EventCategory = incoming.EventCategory;
        old.HeatType = incoming.HeatType;
        old.Round = incoming.Round;
        old.OfficialClubPoints = incoming.OfficialClubPoints;
        old.EntryRank = incoming.EntryRank;
        old.AchievedRank = incoming.AchievedRank;
        old.SeriesPoints = incoming.SeriesPoints;
        old.Position = incoming.Position;
        old.PositionAgeGroup = incoming.PositionAgeGroup;
        // Игрок loglig у строки (Р122) доказан заплывом, дорожкой и ВРЕМЕНЕМ: изменилось время или
        // статус — доказательство устарело, id снимаем (его вернёт шаг после этого же импорта).
        // Смена пловца — не повод: строка на странице loglig та же, и именно разницу «id прежний,
        // карточка другая» ловит проверка swimmers.two-loglig-players.
        if (old.TimeMillisecond != incoming.TimeMillisecond || old.TimeFail != incoming.TimeFail
            || (old.TimeFailNote ?? "") != (incoming.TimeFailNote ?? ""))
            old.LogligPlayerId = null;
        old.TimeMillisecond = incoming.TimeMillisecond;
        old.TimeOriginal = incoming.TimeOriginal;
        // Промежуточные приходят не из каждого источника (личные — только из пособытийных PDF
        // loglig у чемпионатов, docs/relays.md): переимпорт без них не должен стирать уже
        // сохранённые — например, когда loglig в этот раз не ответил.
        if (!string.IsNullOrWhiteSpace(incoming.TimeSplit)) old.TimeSplit = incoming.TimeSplit;
        old.TimeFail = incoming.TimeFail;
        old.TimeFailNote = incoming.TimeFailNote;
        old.InternationalPoints = incoming.InternationalPoints;
        old.Note = incoming.Note;

        // Пометки качества: АВТОМАТИЧЕСКУЮ сбрасываем — данные строки только что
        // перезаписаны из файла, и прежний вердикт мог устареть; её вернёт следующий
        // прогон «Проверить качество». РУЧНУЮ сохраняем: решение человека «эта строка
        // врёт» — факт о данных, иначе после каждого переимпорта пришлось бы
        // перепроверять всё заново (см. ISuspectResultService).
        if (!old.SuspectIsManual)
        {
            old.SuspectReason = null;
            old.SuspectNote = null;
        }

        // Галочка «пометить сомнительным» в превью — это НОВОЕ решение человека, принятое
        // прямо сейчас; оно перекрывает и отсутствие пометки, и старую ручную заметку.
        if (incoming.SuspectIsManual)
        {
            old.SuspectIsManual = true;
            old.SuspectReason = incoming.SuspectReason;
            old.SuspectNote = incoming.SuspectNote;
        }
    }

    /// <summary>
    /// Upsert (Р4): обновляет Relay существующего результата на месте (сохраняя Relay.Id), либо
    /// привязывает новую Relay-навигацию, если у старого результата её ещё не было.
    /// </summary>
    private static void ApplyRelayUpdate(SwimmDbContext db, ResultRecord old, ResultRecord incoming)
    {
        if (incoming.Relay == null) return;

        if (old.Relay != null)
        {
            old.Relay.TeamName = incoming.Relay.TeamName;
            old.Relay.SwimmersName = incoming.Relay.SwimmersName;
            // Состав ног обновляем ДИФФОМ по SwimmerId, а не «снести+добавить». Иначе для
            // пловца, оставшегося в составе, в одном SaveChanges попадают DELETE и INSERT
            // одного (RelayId, SwimmerId) — а на нём уникальный индекс, и EF не гарантирует
            // порядок → нарушение уникальности (проявляется только на реальном PG, InMemory
            // индекс игнорирует). Дифф: убрать ушедших, добавить новых, общих обновить на месте.
            if (old.Relay.Members.Count > 0)
                db.RelayMembers.RemoveRange(old.Relay.Members);
            old.Relay.Members.Clear();
            foreach (var m in incoming.Relay.Members)
                old.Relay.Members.Add(m);
        }
        else
        {
            old.Relay = incoming.Relay; // EF вставит новую Relay + Members и проставит RelayId при SaveChanges
        }
    }

    /// <summary>
    /// Upsert (Р4): обновляет состав Gallery существующего результата (Gallery.Id сохраняется,
    /// старые GalleryItems удаляются явно и заменяются новыми), либо привязывает новую Gallery,
    /// если у старого результата её ещё не было.
    /// </summary>
    private static void ApplyGalleryUpdate(SwimmDbContext db, ResultRecord old, ResultRecord incoming)
    {
        if (incoming.Gallery == null) return;

        if (old.Gallery != null)
        {
            if (old.Gallery.Items.Count > 0)
                db.GalleryItems.RemoveRange(old.Gallery.Items);
            old.Gallery.Items.Clear();
            foreach (var item in incoming.Gallery.Items)
                old.Gallery.Items.Add(item);
        }
        else
        {
            old.Gallery = incoming.Gallery; // EF вставит новую Gallery + GalleryItems и проставит GalleryId
        }
    }

    /// <summary>
    /// Для превью перед импортом (import-upsert-plan.md, шаг 3): по каждому дню файла ищет
    /// существующее соревнование по ключу (Name|SubName)|Date|PoolType — тому же, что использует
    /// ImportAsync при дедупе, плюс матч по SubName. Дни, привязанные к CompetitionEvent, получают
    /// Name = имя события, а исходно распарсенный заголовок уходит в SubName — поэтому матчим и по
    /// нему тоже, иначе превью не находит уже существующие дни переименованного события (см. кейс
    /// "Maccabiah 2025 -" в SubName при Name="Maccabiah 2026"). Пустой/неизвестный PoolType дня
    /// пропускает поиск по имени (ключ неполон — матч ненадёжен). С compID (Р118) при промахе ключа — дни этого
    /// compID по дате, тем же <see cref="ImportCompetitionMatcher.MatchDay"/>, что и импорт.
    /// </summary>
    public async Task<List<ExistingCompetitionMatch>> FindExistingCompetitionsAsync(
        IReadOnlyList<ParsedCompetitionSummary> competitions, int? orgCompId = null, string? chosenCourse = null)
    {
        var result = new List<ExistingCompetitionMatch>();
        if (competitions.Count == 0) return result;

        // Р141: превью сопоставляет день той же датой, какой его запишет импорт. Наружу уходит дата
        // файла (вызывающие узнают по ней свой день), исправленная — только в поиск и в предупреждение.
        var dateFix = orgCompId is int fixOc
            ? await ProtocolDateGuard.DetectAsync(_db, fixOc, competitions.Select(d => d.Date))
            : null;
        var fileDays = competitions;
        if (dateFix != null)
            competitions = competitions.Select(d => d with { Date = dateFix.WitnessDate }).ToList();

        // Проекция в Competition (а не анонимный тип): индекс по compID строится из тех же
        // сущностей, что у импорта, и обе половины правила MatchDay — одного типа.
        var existing = await _db.Competitions.AsNoTracking()
            .Select(c => new Competition { Id = c.Id, Name = c.Name, SubName = c.SubName, Date = c.Date, PoolType = c.PoolType, WaterKind = c.WaterKind })
            .ToListAsync();
        var resultCounts = await _db.Results.AsNoTracking()
            .GroupBy(r => r.CompetitionId)
            .Select(g => new { CompetitionId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.CompetitionId, x => x.Count);

        // Общее правило матчинга «эта строка уже импортирована» (Name-или-SubName+Date+PoolType) —
        // см. ImportCompetitionMatcher. То же самое правило использует competitionCache в
        // ImportAsync ниже: раньше это были два разных правила, и импорт создавал дубль там, где
        // превью репортило совпадение (инцидент Maccabiah, docs/plans/import-upsert-plan.md).
        var byKey = ImportCompetitionMatcher.BuildIndex(
            existing, c => c.Name, c => c.SubName, c => c.Date, c => WaterKinds.Course(c.WaterKind, c.PoolType));

        // Д2/Р118: при промахе ключа — день того же compID по дате, как в импорте (LoadReferenceCachesAsync).
        var ambiguousDates = new HashSet<string>();
        var linkedDaysByDate = orgCompId is int oc
            ? ImportCompetitionMatcher.BuildLinkedDayIndex(
                await CompetitionIdentity.ResolveDaysAsync(_db, oc), oc,
                competitions.Select(d => (d.Competition, d.Date)), out ambiguousDates)
            : new Dictionary<string, Competition>();

        foreach (var day in competitions)
        {
            // Курс дня — тем же правилом, что у импорта без явного выбора: название говорит
            // «открытая вода» → openwater, иначе бассейн из файла. Раньше день открытой воды шёл
            // с условным «25m» парсера и после смены площадки в базе вечно выглядел «новым».
            // Курс не распознан совсем — ключ по имени неполон (матч ненадёжен), но compID по дате работает.
            var course = !string.IsNullOrWhiteSpace(chosenCourse)
                ? NormalizeCourse(chosenCourse, out _)
                : WaterKinds.IsOpenWaterName(day.Competition)
                    ? WaterKinds.OpenWater
                    : NormalizeCourse(day.PoolType, out _);
            var key = course.Length == 0
                ? null
                : ImportCompetitionMatcher.Key(day.Competition, day.Date, course);
            var found = ImportCompetitionMatcher.MatchDay(linkedDaysByDate, byKey, day.Date, key, out var divergent);
            int? existingResultCount = found != null
                ? resultCounts.GetValueOrDefault(found.Id, 0)
                : null;
            var warning = found != null && divergent != null
                ? ImportCompetitionMatcher.DivergenceWarning(day.Date, found, divergent, orgCompId)
                : orgCompId is int aoc && ambiguousDates.Contains(day.Date)
                    ? ImportCompetitionMatcher.AmbiguousDateWarning(day.Date, aoc)
                    : null;
            result.Add(new ExistingCompetitionMatch(day.Competition, fileDays[result.Count].Date, found?.Id, found?.Name,
                existingResultCount, warning ?? dateFix?.Message));
        }

        return result;
    }

    /// <summary>
    /// Пол заплыва, у которого его нет в шапке протокола («none» — смешанные заплывы вроде
    /// «שומרי שבת»), берём с самого пловца: его пол известен по другим заплывам. Если и там
    /// пусто — оставляем пустым, такие строки видны в «дырах данных» (Admin/Results).
    ///
    /// ⚠ ЭСТАФЕТЫ ИСКЛЮЧЕНЫ. У команды нет одного пола (в миксе плывут и мальчики, и
    /// девочки), а «владелец» строки — просто первая нога. Плюс <c>Gender</c> входит в ключ
    /// upsert (<see cref="ResultMatcher.KeyOfPersisted"/>): подменив его, переимпорт перестал
    /// бы узнавать свои же строки и на каждом прогоне плодил бы дубликаты эстафет.
    /// </summary>
    private static string ResolveResultGender(string? eventGender, Swimmer swimmer, bool isRelay)
    {
        if (isRelay) return eventGender ?? string.Empty; // mixed по составу — RelayGender.Resolve выше по потоку
        if (!string.IsNullOrWhiteSpace(eventGender) && !IsUnknownGender(eventGender))
            return eventGender;
        return swimmer.Gender ?? string.Empty;
    }

    private static bool IsUnknownGender(string? gender) =>
        string.IsNullOrWhiteSpace(gender)
        || gender.Equals("none", StringComparison.OrdinalIgnoreCase)
        || gender.Equals("mix", StringComparison.OrdinalIgnoreCase)
        || gender.Equals("mixed", StringComparison.OrdinalIgnoreCase); // смешанная эстафета — не пол пловца (Э4)

    /// <summary>
    /// Дополняет данные спортсмена полями из результатов:
    /// Gender (из event_style_gender), ClubId (FK на клуб) и CountryId (FK на страну).
    /// Обновляет только пустые поля — не перезаписывает уже заполненные.
    /// Клуб здесь — лишь первое заполнение новой карточки: смену клуба предлагает шаг импорта
    /// <c>RefreshSwimmerClubsAsync</c> после коммита (правило <c>SwimmerCurrentClubRule</c>, Р95),
    /// а применяет только сверка с loglig (Р98).
    /// </summary>
    private static void EnrichSwimmerFromResult(Swimmer swimmer, string? gender, Club? club, Country? country)
    {
        // «none»/«mix» — это отсутствие пола в шапке, а не пол пловца: записав его в Swimmer,
        // мы бы навсегда испортили карточку человека из-за одного смешанного заплыва.
        // В карточку — только male/female (CK_Swimmers_Gender): «M»/«F» и прочие написания
        // из протокола сводим, неизвестное не пишем.
        if (string.IsNullOrEmpty(swimmer.Gender) && RelayGender.Normalize(gender) is { } personGender)
            swimmer.Gender = personGender;

        // Псевдоклуб (страна/сборная) — не «клуб пловца»; страна уходит в CountryId ниже.
        if (swimmer.ClubId == null && club != null && !club.IsPseudo)
            swimmer.ClubId = club.Id;

        if (swimmer.CountryId == null && country != null)
            swimmer.CountryId = country.Id;

        if (swimmer.CountryId == null && club is { IsPseudo: true, CountryId: not null })
            swimmer.CountryId = club.CountryId;
    }

    /// <summary>Псевдо-«клубы»-сборные Maccabiah, не являющиеся странами.</summary>
    private static readonly HashSet<string> PseudoTeamNames =
        new(StringComparer.OrdinalIgnoreCase) { "M25", "Maccabiah MIX" };

    /// <summary>Единый псевдоклуб для результатов с пустой графой клуба (Results.ClubId NOT NULL).</summary>
    private const string NoClubName = "No club";

    /// <summary>
    /// Пакетное дополнение спортсменов данными из таблицы Results.
    /// Заполняет Gender, ClubId и CountryId для записей, где эти поля ещё пусты,
    /// на основе самого свежего результата каждого спортсмена.
    /// </summary>
    /// <summary>
    /// Приводит пол в карточке пловца к ЯВНОМУ большинству его личных заплывов.
    ///
    /// Зачем: пол человека — один, и место ему в карточке. Импорт заполняет её ПЕРВЫМ
    /// непустым полом из шапки заплыва (<see cref="EnrichSwimmerFromResult"/>) и больше не
    /// возвращается к вопросу — значит одна ошибка в первом же протоколе делает карточку
    /// неверной навсегда. На 2026-08-23 таких набралось 46: женские имена с полом male и
    /// ни одного мужского заплыва.
    ///
    /// Спорные случаи не трогаем: при раскладе 2:2 правды в данных нет, а гадать за
    /// человека нельзя — их показывает проверка `results.gender-vs-card`, где пол выбирает
    /// админ. Эстафеты в счёт не идут: там пол команды, а не пловца.
    /// </summary>
    private async Task<string> AlignSwimmerGendersAsync()
    {
        // Доля строк за один пол, при которой большинство считается явным. 0.8 покрывает
        // «одна ошибочная строка из пяти», но оставляет 2:2 и 3:2 проверке.
        const double clearMajority = 0.8;
        const int minRows = 3;

        var stats = await _db.Results
            .Where(r => r.RelayId == null && (r.Gender == "male" || r.Gender == "female"))
            .GroupBy(r => new { r.SwimmerId, r.Gender })
            .Select(g => new { g.Key.SwimmerId, g.Key.Gender, Count = g.Count() })
            .ToListAsync();

        var wanted = stats
            .GroupBy(x => x.SwimmerId)
            .Select(g =>
            {
                var total = g.Sum(x => x.Count);
                var top = g.OrderByDescending(x => x.Count).First();
                return new { SwimmerId = g.Key, top.Gender, total, top.Count };
            })
            // Либо явное большинство при трёх и более строках, либо ЕДИНОГЛАСИЕ: если все
            // имеющиеся заплывы одного пола, карточка противоречит всему, что мы знаем, —
            // и неважно, что заплывов пока один (в базе есть такие: женское имя, один
            // женский заплыв и male в карточке).
            .Where(x => (x.total >= minRows && x.Count >= x.total * clearMajority)
                        || x.Count == x.total)
            .ToDictionary(x => x.SwimmerId, x => x.Gender);

        if (wanted.Count == 0) return "";

        var ids = wanted.Keys.ToList();
        var swimmers = await _db.Swimmers.Where(s => ids.Contains(s.Id)).ToListAsync();

        var filled = 0;
        var corrected = 0;
        foreach (var swimmer in swimmers)
        {
            var want = wanted[swimmer.Id];
            var current = NormalizeGender(swimmer.Gender);
            if (current == want) continue;

            if (current is null) filled++; else corrected++;
            swimmer.Gender = want;
        }

        // Обратный ход: у личной строки пол мог не попасть в протокол («mix» в шапке), а у
        // пловца он известен — тогда строке его дописываем. Иначе находка `results.no-gender`
        // висит до тех пор, пока кто-нибудь не нажмёт кнопку руками, хотя ответ уже в базе.
        // Пустые строки, а НЕ противоречащие: перезапись напечатанного в протоколе пола —
        // осознанное решение человека (кнопка «выровнять» в реестре), а не побочный эффект импорта.
        var knownGenders = await _db.Swimmers
            .Where(s => s.Gender == "male" || s.Gender == "female")
            .Select(s => new { s.Id, s.Gender })
            .ToDictionaryAsync(s => s.Id, s => s.Gender!);

        var genderless = await _db.Results
            .Where(r => r.RelayId == null && (r.Gender == null || r.Gender == "" || r.Gender == "none"))
            .ToListAsync();

        var rowsFilled = 0;
        foreach (var row in genderless)
        {
            if (!knownGenders.TryGetValue(row.SwimmerId, out var gender)) continue;
            row.Gender = gender;
            rowsFilled++;
        }

        if (filled == 0 && corrected == 0 && rowsFilled == 0) return "";

        await _db.SaveChangesAsync();
        return $"Пол согласован с протоколами: карточек заполнено {filled}, исправлено {corrected}, "
             + $"строк без пола дописано {rowsFilled}.";
    }

    /// <summary>
    /// Места общей категории («כללי») открытой воды — внутри пола (Р78, правило — в
    /// <see cref="OpenWaterOpenSectionRanker"/>). Блок общей категории узнаётся по программе
    /// «mix-…»: парсер ставит её секции «כללי» без пола. Только соревнования этого импорта и
    /// только с <c>WaterKind = openwater</c> — смешанные блоки бассейна не трогаем.
    /// </summary>
    private async Task<int> RerankOpenWaterOpenSectionsAsync(IReadOnlyCollection<int> competitionIds)
    {
        var rows = await _db.Results
            .Where(r => competitionIds.Contains(r.CompetitionId)
                        && r.Competition.WaterKind == WaterKinds.OpenWater
                        && r.RelayId == null
                        && r.EventCategory != null && r.EventCategory.StartsWith("mix"))
            .ToListAsync();
        if (rows.Count == 0) return 0;

        var changes = OpenWaterOpenSectionRanker.Rerank(rows.Select(r => new OpenSectionRow(
            r.Id, $"{r.CompetitionId}|{r.StyleId}|{r.Distance}|{r.EventCategory}", r.Gender, r.Position)));
        if (changes.Count == 0) return 0;

        foreach (var row in rows)
            if (changes.TryGetValue(row.Id, out var place)) row.Position = place;

        await _db.SaveChangesAsync();
        return changes.Count;
    }

    /// <summary>Пол в БД живёт как male/female и как M/F — сводим к одному написанию.</summary>
    private static string? NormalizeGender(string? gender) => gender?.Trim().ToLowerInvariant() switch
    {
        "male" or "m" => "male",
        "female" or "f" => "female",
        _ => null,
    };

    public async Task<int> EnrichSwimmersFromResultsAsync()
    {
        var updated = 0;

        var swimmers = await _db.Swimmers
            .Where(s => s.Gender == null || s.ClubId == null || s.CountryId == null)
            .ToListAsync();

        if (swimmers.Count == 0)
            return 0;

        var swimmerIds = swimmers.Select(s => s.Id).ToHashSet();

        // Псевдоклубы (сборные) не считаются клубом пловца — исключаем их результаты
        // из выбора «самого свежего» источника ClubId.
        var latestResults = await _db.Results
            .Where(r => swimmerIds.Contains(r.SwimmerId) && !r.Club.IsPseudo)
            .GroupBy(r => r.SwimmerId)
            .Select(g => g.OrderByDescending(r => r.CompetitionDate).First())
            .Select(r => new { r.SwimmerId, r.Gender, r.ClubId, r.CountryId })
            .ToListAsync();

        var resultMap = latestResults.ToDictionary(r => r.SwimmerId);

        foreach (var swimmer in swimmers)
        {
            if (!resultMap.TryGetValue(swimmer.Id, out var latest))
                continue;

            var changed = false;

            // Только настоящий пол: «none» (неизвестен) и «mixed» (смешанная эстафета) — пол
            // дисциплины, а не человека; в карточку пловца они не идут (Э4, records-relays-plan).
            if (string.IsNullOrEmpty(swimmer.Gender) && latest.Gender is "male" or "female")
            {
                swimmer.Gender = latest.Gender;
                changed = true;
            }

            if (swimmer.ClubId == null && latest.ClubId > 0)
            {
                swimmer.ClubId = latest.ClubId;
                changed = true;
            }

            if (swimmer.CountryId == null && latest.CountryId != null)
            {
                swimmer.CountryId = latest.CountryId;
                changed = true;
            }

            if (changed)
                updated++;
        }

        if (updated > 0)
            await _db.SaveChangesAsync();

        return updated;
    }

    /// <summary>
    /// Очищает все таблицы с импортированными данными.
    /// Сохраняет справочник Styles (seed-данные), AppUsers, AppRoles и пр.
    /// </summary>
    public async Task<ClearResult> ClearDataAsync()
    {
        var result = new ClearResult();

        // Порядок удаления — учитываем FK-зависимости: сначала дочерние таблицы
        result.Results = await _db.Results.ExecuteDeleteAsync();
        result.GalleryItems = await _db.GalleryItems.ExecuteDeleteAsync();
        result.Galleries = await _db.Galleries.ExecuteDeleteAsync();
        await _db.RelayMembers.ExecuteDeleteAsync(); // до Relays (FK Cascade подстрахует, но чистим явно)
        result.Relays = await _db.Relays.ExecuteDeleteAsync();
        result.Swimmers = await _db.Swimmers.ExecuteDeleteAsync();
        result.Clubs = await _db.Clubs.ExecuteDeleteAsync();
        result.ImportHistory = await _db.ImportHistory.ExecuteDeleteAsync();
        result.Competitions = await _db.Competitions.ExecuteDeleteAsync();
        result.CompetitionEvents = await _db.CompetitionEvents.ExecuteDeleteAsync();
        result.Countries = await _db.Countries.ExecuteDeleteAsync();

        result.Total = result.Results + result.GalleryItems + result.Galleries
            + result.Relays + result.Swimmers + result.Clubs + result.ImportHistory
            + result.Competitions + result.CompetitionEvents + result.Countries;

        // Сброс identity-счётчиков (только метаданные, на FK не влияет).
        //
        // TRUNCATE ... RESTART IDENTITY CASCADE здесь применять нельзя: Swimmers связана с
        // Sys_AppUsers (FK SwimmerId, ON DELETE SET NULL), CASCADE прошёл бы до AppUsers.
        var clearedTables = new[]
        {
            "Results", "GalleryItems", "Galleries", "RelayMembers", "Relays",
            "Swimmers", "Clubs", "Sys_ImportHistory", "Competitions", "CompetitionEvents", "Countries"
        };

        foreach (var table in clearedTables)
            await _db.Database.ExecuteSqlRawAsync(
                $"ALTER TABLE \"{table}\" ALTER COLUMN \"Id\" RESTART WITH 1;");

        await _cache.InvalidateAllAsync("очистка всех данных");
        return result;
    }

    /// <summary>
    /// Удаляет одно соревнование и все связанные с ним Results, Relays, Galleries, GalleryItems, ImportHistory.
    /// Swimmers, Clubs, Countries не трогает — они общие для всех соревнований.
    /// Порядок удаления учитывает FK Restrict на Results → Competition.
    /// </summary>
    public async Task<DeleteCompetitionResult?> DeleteCompetitionAsync(int competitionId)
    {
        var competition = await _db.Competitions.FindAsync(competitionId);
        if (competition == null) return null;

        // Атомарность: несколько ExecuteDeleteAsync (каждый авто-коммитит свой statement) + финальный
        // SaveChanges иначе не откатываются вместе — сбой в середине оставил бы полу-удалённые данные.
        // Retrying-стратегия Npgsql не допускает «голый» BeginTransaction, поэтому всю пачку
        // оборачиваем в execution strategy (при ретрае делегат целиком повторяется в новой транзакции).
        var strategy = _db.Database.CreateExecutionStrategy();
        var result = await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await _db.Database.BeginTransactionAsync();
            var r = await DeleteCompetitionCoreAsync(competition);

            // Удалили последний день события — само событие больше не нужно (пустые
            // события не отдаются селекторам и только мусорят; см. GetCompetitionEventsAsync).
            // В DeleteCompetitionEventAsync этой ветки нет: там событие удаляется явно.
            if (competition.EventId is int evId
                && !await _db.Competitions.AnyAsync(c => c.EventId == evId))
            {
                var emptyEvent = await _db.CompetitionEvents.FindAsync(evId);
                if (emptyEvent != null)
                {
                    _db.CompetitionEvents.Remove(emptyEvent);
                    await _db.SaveChangesAsync();
                }
            }

            await tx.CommitAsync();
            return r;
        });

        await _cache.InvalidateAllAsync($"удаление соревнования #{competitionId}");
        return result;
    }

    /// <summary>
    /// Удалить многодневное событие целиком: каскадно все дни (результаты, эстафеты, галереи,
    /// URL, история импорта) + сам <see cref="CompetitionEvent"/>. FK Competition→Event = SetNull,
    /// поэтому дни удаляем явно. Возвращает агрегированные счётчики; null — событие не найдено.
    /// </summary>
    public async Task<DeleteCompetitionResult?> DeleteCompetitionEventAsync(int eventId)
    {
        var ev = await _db.CompetitionEvents
            .Include(e => e.Days)
            .FirstOrDefaultAsync(e => e.Id == eventId);
        if (ev == null) return null;

        var days = ev.Days.ToList();

        var strategy = _db.Database.CreateExecutionStrategy();
        var result = await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await _db.Database.BeginTransactionAsync();

            var agg = new DeleteCompetitionResult
            {
                CompetitionId = eventId,
                CompetitionName = ev.Name
            };

            foreach (var day in days)
            {
                var r = await DeleteCompetitionCoreAsync(day);
                agg.Results += r.Results;
                agg.Relays += r.Relays;
                agg.GalleryItems += r.GalleryItems;
                agg.Galleries += r.Galleries;
                agg.ImportHistory += r.ImportHistory;
                agg.ResultUrls += r.ResultUrls;
                agg.Swimmers += r.Swimmers;
            }

            _db.CompetitionEvents.Remove(ev);
            await _db.SaveChangesAsync();
            await tx.CommitAsync();

            return agg;
        });

        await _cache.InvalidateAllAsync($"удаление события #{eventId}");
        return result;
    }

    /// <summary>
    /// Каскадное удаление ОДНОГО соревнования (дня) БЕЗ собственной транзакции и сброса кэша —
    /// вызывается внутри транзакции из <see cref="DeleteCompetitionAsync"/> и
    /// <see cref="DeleteCompetitionEventAsync"/>. Сущность <paramref name="competition"/> должна
    /// отслеживаться контекстом (Find/Include).
    /// </summary>
    private async Task<DeleteCompetitionResult> DeleteCompetitionCoreAsync(Domain.Entities.Competition competition)
    {
        int competitionId = competition.Id;

        // Собираем ID связанных Relays и Galleries до удаления Results
        var relayIds = await _db.Results
            .Where(r => r.CompetitionId == competitionId && r.RelayId != null)
            .Select(r => r.RelayId!.Value)
            .Distinct()
            .ToListAsync();

        var galleryIds = await _db.Results
            .Where(r => r.CompetitionId == competitionId && r.GalleryId != null)
            .Select(r => r.GalleryId!.Value)
            .Distinct()
            .ToListAsync();

        // Пловцы этого соревнования — после удаления результатов проверим их на сиротство
        // (дедуп A4: раньше удаление соревнования оставляло Swimmer-ов без единого результата).
        var swimmerIds = await _db.Results
            .Where(r => r.CompetitionId == competitionId)
            .Select(r => r.SwimmerId)
            .Distinct()
            .ToListAsync();

        var deletedGalleryItems = galleryIds.Count > 0
            ? await _db.GalleryItems.Where(gi => galleryIds.Contains(gi.GalleryId)).ExecuteDeleteAsync()
            : 0;

        // Results: FK Restrict → Competition, поэтому удаляем до Competition
        var deletedResults = await _db.Results
            .Where(r => r.CompetitionId == competitionId)
            .ExecuteDeleteAsync();

        // Ноги эстафет — до Relays (FK Cascade подстраховал бы, но чистим явно, как GalleryItems)
        if (relayIds.Count > 0)
            await _db.RelayMembers.Where(m => relayIds.Contains(m.RelayId)).ExecuteDeleteAsync();

        var deletedRelays = relayIds.Count > 0
            ? await _db.Relays.Where(r => relayIds.Contains(r.Id)).ExecuteDeleteAsync()
            : 0;

        var deletedGalleries = galleryIds.Count > 0
            ? await _db.Galleries.Where(g => galleryIds.Contains(g.Id)).ExecuteDeleteAsync()
            : 0;

        // ImportHistory → Competition: Cascade — удалится вместе с Competition, считаем заранее
        var deletedImportHistory = await _db.ImportHistory.CountAsync(h => h.CompetitionId == competitionId);

        // CompetitionResultUrls связаны по OrgCompId (не по Id). FK имеет ON DELETE CASCADE, поэтому
        // при удалении Competition они удалились бы сами — удаляем явно только ради точного счётчика.
        // OrgCompId уникален (AK_Competitions_OrgCompId), так что эти URL заведомо ничьи больше.
        var deletedResultUrls = 0;
        if (competition.OrgCompId is int orgCompId)
        {
            deletedResultUrls = await _db.CompetitionResultUrls
                .Where(u => u.OrgCompId == orgCompId)
                .ExecuteDeleteAsync();
        }

        _db.Competitions.Remove(competition);
        await _db.SaveChangesAsync();

        // Чистка сирот: пловец удаляется, только если после этого соревнования у него не
        // осталось НИЧЕГО — ни результатов, ни членств/избранного/медиа/тренировок/аккаунта.
        var deletedSwimmers = 0;
        if (swimmerIds.Count > 0)
        {
            deletedSwimmers = await _db.Swimmers
                .Where(s => swimmerIds.Contains(s.Id))
                .Where(s => !_db.Results.Any(r => r.SwimmerId == s.Id)
                    && !_db.RelayMembers.Any(m => m.SwimmerId == s.Id)  // нога эстафеты др. соревнования (FK Restrict)
                    && !_db.HubGroupMembers.Any(m => m.SwimmerId == s.Id)
                    && !_db.HubGroupUserMembers.Any(m => m.SwimmerId == s.Id)
                    && !_db.UserFavorites.Any(f => f.SwimmerId == s.Id)
                    && !_db.UserMedia.Any(m => m.SwimmerId == s.Id)
                    && !_db.HubGroupMedia.Any(m => m.SwimmerId == s.Id)
                    && !_db.TrainingResults.Any(t => t.SwimmerId == s.Id)
                    && !_db.AppUsers.Any(u => u.SwimmerId == s.Id))
                .ExecuteDeleteAsync();
        }

        return new DeleteCompetitionResult
        {
            CompetitionId = competitionId,
            CompetitionName = competition.Name,
            Results = deletedResults,
            Relays = deletedRelays,
            GalleryItems = deletedGalleryItems,
            Galleries = deletedGalleries,
            ImportHistory = deletedImportHistory,
            ResultUrls = deletedResultUrls,
            Swimmers = deletedSwimmers
        };
    }

    private static async Task<List<string>> DiagnoseJsonFieldsAsync(Stream stream)
    {
        var log = new List<string>();
        try
        {
            using var doc = await JsonDocument.ParseAsync(stream);
            var root = doc.RootElement;

            if (root.ValueKind == JsonValueKind.Array)
            {
                log.Add($"JSON root: Array, length={root.GetArrayLength()}");
                if (root.GetArrayLength() > 0)
                {
                    log.Add("Fields of first element:");
                    foreach (var prop in root[0].EnumerateObject())
                        log.Add($"  {prop.Name}: {prop.Value.ValueKind} = {Truncate(prop.Value.GetRawText(), 120)}");
                }
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                log.Add("JSON root: Object");
                foreach (var prop in root.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.Array)
                    {
                        log.Add($"  {prop.Name}: Array[{prop.Value.GetArrayLength()}]");
                        if (prop.Value.GetArrayLength() > 0)
                        {
                            log.Add($"  Fields of {prop.Name}[0]:");
                            foreach (var p in prop.Value[0].EnumerateObject())
                                log.Add($"    {p.Name}: {p.Value.ValueKind} = {Truncate(p.Value.GetRawText(), 120)}");
                        }
                    }
                    else
                    {
                        log.Add($"  {prop.Name}: {prop.Value.ValueKind} = {Truncate(prop.Value.GetRawText(), 120)}");
                    }
                }
            }
            else
            {
                log.Add($"JSON root: {root.ValueKind}");
            }
        }
        catch (Exception ex)
        {
            log.Add($"Diagnostic parse failed: {ex.Message}");
        }
        return log;
    }

    private static string Truncate(string s, int maxLen)
        => s.Length <= maxLen ? s : s[..maxLen] + "...";

    /// <summary>
    /// Флаги соревнования из превью на существующую запись. null = «не трогать»: превью не
    /// обязано знать про поля, которых в нём нет, и не должно их обнулять.
    /// </summary>
    private static void ApplyCompetitionFlags(Competition competition, ImportEventOptions options)
    {
        if (options.IsAward is bool award) competition.IsAward = award;
        if (options.IsChampionship is bool championship) competition.IsChampionship = championship;
        if (options.IsMasters is bool masters) competition.IsMasters = masters;
        if (options.ClubPointsDisabled is bool clubOff) competition.ClubPointsDisabled = clubOff;
    }

    /// <summary>
    /// Сырое значение бассейна/курса (из файла или из превью) → курс <c>25m</c> | <c>50m</c> |
    /// <c>openwater</c>. Пустое остаётся пустым. Неизвестное тоже даёт пустую строку и взводит
    /// <paramref name="unknown"/>: раньше фоллбек дописывал «m» к чему угодно, и <c>open</c>
    /// превращался в <c>openm</c> — мусор, который молча ложился в ключ соревнования.
    /// </summary>
    internal static string NormalizeCourse(string? raw, out bool unknown)
    {
        unknown = false;
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var value = raw.Trim().ToLowerInvariant();
        if (WaterKinds.IsOpenWaterCourse(value)) return WaterKinds.OpenWater;
        switch (value.EndsWith('m') ? value[..^1].Trim() : value)
        {
            case "25": return PoolTypes.Short;
            case "50": return PoolTypes.Long;
            default:
                unknown = true;
                return "";
        }
    }

    internal static string NormalizeStyleName(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "unknown";
        var norm = name.Trim().ToLowerInvariant().Replace(" ", "_");

        // Синонимы → канонический стиль (чтобы не плодить дубли в справочнике Styles).
        // Комплекс: источники иногда пишут просто "medley" — это individual_medley.
        return norm switch
        {
            "medley" or "im" or "individual" => "individual_medley",
            _ => norm
        };
    }

    /// <summary>Дата дня для привязки источника; непарсимая — null (подтаб подпишется днём).</summary>
    private static DateTime? NullableDate(string? date)
    {
        var d = ParseDate(date);
        return d == DateTime.MinValue ? null : DateTime.SpecifyKind(d, DateTimeKind.Unspecified);
    }

    private static DateTime ParseDate(string? date)
    {
        if (string.IsNullOrEmpty(date)) return DateTime.MinValue;

        string[] formats = [
            ParserConstants.DateFormat,
            "yyyy-MM-dd",
            "dd.MM.yyyy",
            "MM/dd/yyyy",
            "dd-MM-yyyy"
        ];

        if (DateTime.TryParseExact(date, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;

        if (DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            return dt;

        return DateTime.MinValue;
    }

    /// <summary>
    /// Парсит строку времени вида "1:23.45" / "59.12" / "29.3" / "00:40:29.16" в миллисекунды.
    /// Часовая форма приходит с длинных дистанций (3 км) — без неё такие результаты легли бы
    /// в БД с пустым TimeMillisecond и выпали из рекордов, PB и сортировок.
    /// </summary>
    internal static int? ParseTimeToMs(string? time)
    {
        if (string.IsNullOrWhiteSpace(time)) return null;

        time = time.Trim().Replace(',', '.');

        var match = Regex.Match(time, @"^(?:(?:(\d+):)?(\d+):)?(\d+)\.(\d+)$");
        if (!match.Success) return null;

        int hours = match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 0;
        int minutes = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 0;
        minutes += hours * 60;
        int seconds = int.Parse(match.Groups[3].Value);
        string frac = match.Groups[4].Value;

        frac = frac.Length switch
        {
            1 => frac + "00",
            2 => frac + "0",
            3 => frac,
            _ => frac[..3]
        };
        int ms = int.Parse(frac);

        return (minutes * 60 + seconds) * 1000 + ms;
    }

    private class LenientBoolConverter : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.True => true,
                JsonTokenType.False => false,
                JsonTokenType.Null => false,
                JsonTokenType.Number => reader.TryGetInt64(out var n) ? n != 0 : reader.GetDouble() != 0,
                JsonTokenType.String => reader.GetString()?.Trim().ToLowerInvariant() is "true" or "1" or "yes",
                _ => throw new JsonException($"Cannot convert {reader.TokenType} to bool")
            };
        }

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
            => writer.WriteBooleanValue(value);
    }

    private class LenientNullableBoolConverter : JsonConverter<bool?>
    {
        public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.True => true,
                JsonTokenType.False => false,
                JsonTokenType.Null => null,
                JsonTokenType.Number => reader.TryGetInt64(out var n) ? n != 0 : reader.GetDouble() != 0,
                JsonTokenType.String => reader.GetString()?.Trim().ToLowerInvariant() is "true" or "1" or "yes",
                _ => throw new JsonException($"Cannot convert {reader.TokenType} to bool?")
            };
        }

        public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
        {
            if (value.HasValue) writer.WriteBooleanValue(value.Value);
            else writer.WriteNullValue();
        }
    }

    private class LenientNullableIntConverter : JsonConverter<int?>
    {
        public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.Null => null,
                JsonTokenType.Number => reader.TryGetInt32(out var n) ? n : (int)reader.GetDouble(),
                JsonTokenType.String => int.TryParse(reader.GetString(), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var s) ? s : null,
                _ => throw new JsonException($"Cannot convert {reader.TokenType} to int?")
            };
        }

        public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
        {
            if (value.HasValue) writer.WriteNumberValue(value.Value);
            else writer.WriteNullValue();
        }
    }

    /// <summary>
    /// Терпимый конвертер строк: входные данные неоднородны — числовые поля
    /// (event_style_age, age_group, position_age_group, event_style_len) приходят то строкой
    /// ("44"), то числом (44). Приводим число/bool к строке, чтобы импорт не падал.
    /// </summary>
    private class LenientStringConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString(),
                JsonTokenType.Null => null,
                JsonTokenType.True => "true",
                JsonTokenType.False => "false",
                JsonTokenType.Number => reader.TryGetInt64(out var n)
                    ? n.ToString(CultureInfo.InvariantCulture)
                    : reader.GetDecimal().ToString(CultureInfo.InvariantCulture),
                _ => throw new JsonException($"Cannot convert {reader.TokenType} to string")
            };
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
            => writer.WriteStringValue(value);
    }
}

/// <summary>
/// Константы формата дат, общие для парсера и импорта.
/// </summary>
public static class ParserConstants
{
    public const string DateFormat = "dd/MM/yyyy";
}

// ─── Internal JSON DTOs (десериализация входных данных) ───────────────────────

public class ResultWrap
{
    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("results")]
    public List<ResultJsonItem>? Results { get; set; }

    [JsonPropertyName("is_masters")]
    public bool? IsMasters { get; set; }

    [JsonPropertyName("is_award")]
    public bool? IsAward { get; set; }

    [JsonPropertyName("show_combine_all_results")]
    public bool? ShowCombineAllResults { get; set; }

    /// <summary>
    /// Ключи категорий, к которым относится соревнование(я) этого файла
    /// (напр. ["results-main", "results-youth-team"]). Membership пишется на импорте;
    /// потом правится вручную через админку.
    /// </summary>
    [JsonPropertyName("categories")]
    public List<string>? Categories { get; set; }
}

public class ResultJsonItem
{
    [JsonPropertyName("country")]
    public string? Country { get; set; }

    [JsonPropertyName("competition")]
    public string? Competition { get; set; }

    [JsonPropertyName("is_masters")]
    public bool? IsMasters { get; set; }

    [JsonPropertyName("is_award")]
    public bool? IsAward { get; set; }

    [JsonPropertyName("age_group")]
    public string? AgeGroup { get; set; }

    [JsonPropertyName("date")]
    public string? Date { get; set; }

    [JsonPropertyName("event")]
    public string? Event { get; set; }

    [JsonPropertyName("event_style_name")]
    public string? EventStyleName { get; set; }

    [JsonPropertyName("event_style_len")]
    public string? EventStyleLen { get; set; }

    [JsonPropertyName("event_style_gender")]
    public string? EventStyleGender { get; set; }

    [JsonPropertyName("event_style_age")]
    public string? EventStyleAge { get; set; }

    /// <summary>Категория заплыва из заголовка протокола: open / para / mix / "17" / "25-29".
    /// В отличие от age_group и event_style_age НЕ производна от года рождения пловца.</summary>
    [JsonPropertyName("event_category")]
    public string? EventCategory { get; set; }

    /// <summary>prelim / final; null — единственный заплыв дисциплины за день (timed final).
    /// Выводится парсером из порядка сессий (AssignHeatTypes) — в протоколе слова нет.</summary>
    [JsonPropertyName("heat_type")]
    public string? HeatType { get; set; }

    /// <summary>timed-final / final / prelim — раунд зачёта из секции источника; null —
    /// источник раундов не различает (так у всех PDF-экспортов). Входит в ключ upsert.</summary>
    [JsonPropertyName("round")]
    public string? Round { get; set; }

    /// <summary>Клубные очки самого организатора за этот заплыв (эталон для сверки);
    /// null — источник их не даёт.</summary>
    [JsonPropertyName("official_club_points")]
    public int? OfficialClubPoints { get; set; }

    /// <summary>Разряд на входе и выполненный норматив, как напечатаны (протоколы Splash).</summary>
    [JsonPropertyName("entry_rank")]
    public string? EntryRank { get; set; }

    [JsonPropertyName("achieved_rank")]
    public string? AchievedRank { get; set; }

    /// <summary>Очки серии организатора (колонка «Очки» / «МВЧ»).</summary>
    [JsonPropertyName("series_points")]
    public decimal? SeriesPoints { get; set; }

    /// <summary>Ключ внешнего источника и ключ соревнования в нём — штамп на новый день (И3).</summary>
    [JsonPropertyName("source_key")]
    public string? SourceKey { get; set; }

    [JsonPropertyName("source_external_key")]
    public string? SourceExternalKey { get; set; }

    [JsonPropertyName("pool_type")]
    public string? PoolType { get; set; }

    [JsonPropertyName("position")]
    public int? Position { get; set; }

    [JsonPropertyName("position_age_group")]
    public int? PositionAgeGroup { get; set; }

    [JsonPropertyName("heat")]
    public int? Heat { get; set; }

    [JsonPropertyName("lane")]
    public int? Lane { get; set; }

    [JsonPropertyName("last_name")]
    public string? LastName { get; set; }

    [JsonPropertyName("first_name")]
    public string? FirstName { get; set; }

    [JsonPropertyName("last_name_en")]
    public string? LastNameEn { get; set; }

    [JsonPropertyName("first_name_en")]
    public string? FirstNameEn { get; set; }

    [JsonPropertyName("birth_year")]
    public int? BirthYear { get; set; }

    /// <summary>Полная дата рождения из протокола — только чтобы различать тёзок (Р147); наружу не отдаём.</summary>
    [JsonPropertyName("birth_date")]
    public DateOnly? BirthDate { get; set; }

    [JsonPropertyName("club")]
    public string? Club { get; set; }

    [JsonPropertyName("club_en")]
    public string? ClubEn { get; set; }

    [JsonPropertyName("time")]
    public string? Time { get; set; }

    [JsonPropertyName("time_split")]
    public string? TimeSplit { get; set; }

    [JsonPropertyName("time_fail")]
    public bool TimeFail { get; set; }

    [JsonPropertyName("time_fail_note")]
    public string? TimeFailNote { get; set; }

    [JsonPropertyName("international_points")]
    public int? InternationalPoints { get; set; }

    [JsonPropertyName("note")]
    public string? Note { get; set; }

    /// <summary>
    /// Пометка «заплыв недостоверен», проставленная человеком ДО импорта — галочкой в превью
    /// у строки, которая бьёт рекорд (docs/admin-pages/competitions.md). Строка ложится в БД
    /// сразу с ручной пометкой: иначе между импортом и «Проверить качество» она успевает
    /// побыть национальным рекордом на витрине, а автоматика ловит такое не всегда.
    /// Заполняется сервером из выбора в превью, в протоколах федерации этого поля нет.
    /// </summary>
    [JsonPropertyName("suspect_note")]
    public string? SuspectNote { get; set; }

    [JsonPropertyName("is_relay")]
    public bool? IsRelay { get; set; }

    [JsonPropertyName("relay_team_name")]
    public string? RelayTeamName { get; set; }

    [JsonPropertyName("relay_swimmers_name")]
    public string? RelaySwimmersName { get; set; }

    [JsonPropertyName("relay_swimmers")]
    public List<RelaySwimmerJson>? RelaySwimmers { get; set; }

    [JsonPropertyName("gallery")]
    public List<GalleryItemJson>? Gallery { get; set; }
}

public class RelaySwimmerJson
{
    [JsonPropertyName("order")]
    public int? Order { get; set; }

    [JsonPropertyName("last_name")]
    public string? LastName { get; set; }

    [JsonPropertyName("first_name")]
    public string? FirstName { get; set; }

    [JsonPropertyName("birth_year")]
    public int? BirthYear { get; set; }

    [JsonPropertyName("club")]
    public string? Club { get; set; }

    [JsonPropertyName("split_time")]
    public string? SplitTime { get; set; }
}

public class GalleryItemJson
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("sourceType")]
    public string? SourceType { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("code")]
    public string? Code { get; set; }
}
