using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories;
using Swimm.Infrastructure.Repositories.SwimCards;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.DataChecks;

namespace Swimm.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Least-privilege: разные DB-роли для разных путей.
        //   AdminConnection (swimm_rw) — рантайм-запись (auth, admin, импорт).
        //   ReadConnection  (swimm_ro) — публичный read-путь (browsing результатов).
        // Если выделенная строка не задана — graceful fallback на DefaultConnection
        // (одна роль, без изоляции): дев и не настроенные окружения продолжают работать.
        var defaultCs = configuration.GetConnectionString("DefaultConnection");
        var adminCs = configuration.GetConnectionString("AdminConnection") ?? defaultCs;
        var readCs = configuration.GetConnectionString("ReadConnection") ?? defaultCs;

        // Перехватчик ставит метки кэша сам: SQL, выполненный во время сборки записи кэша,
        // отмечает в ней таблицы, которых коснулся (К3, docs/plans/cache-tags-plan.md). Он
        // stateless — один экземпляр на оба контекста. Контекст, собранный в обход DI, меток
        // не ставит: такие есть только у миграций и dotnet ef, кэш там не строится.
        var cacheDependencies = new CacheDependencyInterceptor();

        // Сброс — тоже сам (К4): сохранение через EF сбрасывает метки изменённых таблиц, после
        // коммита. Только у контекста записи — контекст чтения ничего не сохраняет. Синглтон:
        // держит ICacheService, а состояние сохранения — по экземпляру контекста.
        services.AddSingleton<CacheInvalidationInterceptor>();

        services.AddDbContext<SwimmDbContext>((sp, options) => options
            .UseNpgsql(adminCs, npgsql => npgsql
                .EnableRetryOnFailure(maxRetryCount: 3)
                .ConfigureDataSource(ConfigureDataSource))
            .AddInterceptors(cacheDependencies, sp.GetRequiredService<CacheInvalidationInterceptor>()));

        services.AddDbContext<SwimmReadDbContext>(options => options
            .UseNpgsql(readCs, npgsql => npgsql
                .EnableRetryOnFailure(maxRetryCount: 3)
                .ConfigureDataSource(ConfigureDataSource))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .AddInterceptors(cacheDependencies));

        // Кэш — IMemoryCache для одного инстанса; для Redis заменить MemoryCacheService
        // на RedisCacheService (IDistributedCache + JSON) без изменений в потребителях.
        // Один экземпляр под двумя интерфейсами: диагностика (/Admin/Cache) смотрит в тот же кэш.
        services.AddMemoryCache();
        services.AddSingleton(sp => new MemoryCacheService(
            sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
            sp.GetRequiredService<ISettingsService>(),
            sp.GetService<ILogger<MemoryCacheService>>(),
            // Сторож меток (К5): запись без меток данных в Development роняет запрос — ошибку
            // видит тот, кто завёл эндпоинт; на проде и вне хоста — предупреждение в лог.
            untagged: sp.GetService<IHostEnvironment>()?.IsDevelopment() == true
                ? UntaggedEntryPolicy.Throw
                : UntaggedEntryPolicy.Warn));
        services.AddSingleton<ICacheDiagnostics>(sp => sp.GetRequiredService<MemoryCacheService>());

        // Мост сброса кэша между процессами (В17): сброс у себя → pg_notify → чужие процессы
        // сбрасывают у себя (Services/CacheBridge.cs). Включён по умолчанию — и в разработке:
        // CLI-команда, запущенная рядом с живым API, тоже должна сбрасывать его кэш.
        // Выключатель — CacheBridge:Enabled=false; тогда ICacheService — голый MemoryCacheService.
        var bridge = new CacheBridgeOptions(
            configuration.GetValue("CacheBridge:Enabled", true),
            configuration["CacheBridge:Channel"] is { Length: > 0 } ch ? ch : CacheBridgeOptions.DefaultChannel);
        if (!CacheBridgeOptions.IsValidChannel(bridge.Channel))
            throw new InvalidOperationException($"CacheBridge:Channel «{bridge.Channel}» — допустимы только [a-z0-9_].");
        services.AddSingleton(bridge);
        services.AddSingleton<CacheBridgeMonitor>();
        services.AddSingleton<ICacheBridgeStatus>(sp => sp.GetRequiredService<CacheBridgeMonitor>());
        if (bridge.Enabled)
        {
            // Отправка — от роли записи (её соединение и так есть у писателя), коротким таймаутом:
            // запись уже закоммичена, ждать недоступный канал долго незачем.
            services.AddSingleton<ICacheBridgeTransport>(_ =>
                new PgNotifyTransport(BridgeDataSource(adminCs, timeoutSeconds: 3), bridge.Channel));
            services.AddSingleton<ICacheService>(sp => new BridgingCacheService(
                sp.GetRequiredService<MemoryCacheService>(),
                sp.GetRequiredService<ICacheBridgeTransport>(),
                sp.GetRequiredService<CacheBridgeMonitor>(),
                sp.GetService<ILogger<BridgingCacheService>>()));
            // Слушатель — всегда, когда мост включён, и от BackgroundJobs:Enabled не зависит: на
            // проде это единственный способ узнать о записи локальной админки. В CLI хост не
            // стартует, и слушатель не запускается — CLI только отправляет.
            // Слушать может любая роль (LISTEN прав не требует) — берём наименее привилегированную.
            services.AddHostedService(sp => new CacheBridgeListener(
                BridgeDataSource(readCs, timeoutSeconds: 10),
                sp.GetRequiredService<MemoryCacheService>(),
                sp.GetRequiredService<CacheBridgeMonitor>(),
                sp.GetRequiredService<ISettingsService>(),
                sp.GetRequiredService<ILogger<CacheBridgeListener>>()));
        }
        else
            services.AddSingleton<ICacheService>(sp => sp.GetRequiredService<MemoryCacheService>());

        // Отстаёт ли локальная копия от прода (В17, §0-тер-бис). Включается строкой
        // ProdVersionConnection (роль swimm_sync) в gitignored-конфиге разработки; без неё — молчит.
        services.AddSingleton<IDataSyncStatus>(_ => new DataSyncStatusService(
            configuration.GetConnectionString("ProdVersionConnection"), adminCs));

        // Настройки /Admin/Settings: реестр и дефолты — в коде, изменённые значения — в БД (В7,
        // Sys_AdminSettings). Среда нужна дефолтам отладочного толка (доля сверки кэша); вне хоста
        // (тесты) IHostEnvironment нет — тогда дефолты как на проде.
        services.AddSingleton<IAdminSettingsStore, DbAdminSettingsStore>();
        // Суточный счёт лимитов чтения на адрес (З3г): пишет сайт, читает /Admin/ApiProtection.
        services.AddSingleton<IReadApiIpQuotaStore, ReadApiIpQuotaStore>();
        services.AddSingleton<ISettingsService>(sp => new AdminSettingsService(
            sp.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>(),
            development: sp.GetService<IHostEnvironment>()?.IsDevelopment() ?? false,
            store: sp.GetRequiredService<IAdminSettingsStore>(),
            logger: sp.GetService<ILogger<AdminSettingsService>>()));
        services.AddScoped<IDebugOptionsService, DebugOptionsService>();

        // DNS проверки поисковых роботов для ступеней защиты читающего API (З3а, ReadApiDegrade).
        services.AddSingleton<ISearchBotDns, SystemSearchBotDns>();

        // Scoped services
        services.AddScoped<IImportService, JsonImportService>();
        services.AddScoped<ISchemaService, DbSchemaService>();

        // Import job queue — singleton, разделяется между контроллером и BackgroundService
        services.AddSingleton<ImportJobQueue>();
        services.AddSingleton<IImportJobQueue>(sp => sp.GetRequiredService<ImportJobQueue>());

        // Прогон рекордов по странам (11.1.2): очередь — singleton, сам ход прогона — scoped
        // (дифф ходит в БД). Пауза между странами по умолчанию, тесты подставляют свою.
        services.AddSingleton<RecordCountryRunQueue>();
        services.AddSingleton<IRecordCountryRunQueue>(sp => sp.GetRequiredService<RecordCountryRunQueue>());
        // Очередь «Проверить в loglig» пар клубов-кандидатов (Р112): статусы в памяти процесса
        services.AddSingleton<ClubPairLogligCheckQueue>();
        services.AddSingleton<IClubPairLogligCheckQueue>(sp => sp.GetRequiredService<ClubPairLogligCheckQueue>());
        // Архив источников: боевой прогон сам кладёт выгрузку разобранных строк в
        // !records-sources/ (правило 11 pre-push). Путь из конфига, относительный считается от
        // ContentRoot; пустой — архив выключен. Вне Development относительный путь тоже
        // выключает архив — см. FileRecordRunArchive.ResolveDirectory.
        // ProdAdmin (В17) — тоже машина Влада с репозиторием: боевой прогон по странам идёт оттуда.
        services.AddSingleton<IRecordRunArchive>(sp =>
        {
            var env = sp.GetRequiredService<IHostEnvironment>();
            var dir = FileRecordRunArchive.ResolveDirectory(
                configuration["RecordsImport:SourceArchiveDir"], env.ContentRootPath, HostingEnvironments.IsLocalMachine(env));

            return new FileRecordRunArchive(
                dir, sp.GetRequiredService<ILogger<FileRecordRunArchive>>());
        });

        // Скачанное прогоном — по стране на диск, чтобы оборванный прогон продолжился (И-68).
        // Папка из RecordsImport:CountryRunProgressDir; пусто — во временной папке системы.
        services.AddSingleton<IRecordCountryRunProgress>(sp => new FileRecordCountryRunProgress(
            configuration["RecordsImport:CountryRunProgressDir"],
            sp.GetRequiredService<ILogger<FileRecordCountryRunProgress>>()));

        services.AddScoped(sp => new RecordCountryRunner(
            sp.GetRequiredService<IRecordCountriesProvider>(),
            sp.GetRequiredService<IRecordCountryFetcher>(),
            sp.GetRequiredService<IRecordDiffService>(),
            sp.GetRequiredService<IRecordRunArchive>(),
            progress: sp.GetRequiredService<IRecordCountryRunProgress>()));

        // Repositories
        services.AddScoped<IResultRepository, ResultRepository>();
        services.AddScoped<IRecordRepository, RecordRepository>();
        services.AddScoped<IRecordAdminRepository, RecordAdminRepository>();
        services.AddScoped<IRecordDiffService, RecordDiffService>();
        services.AddScoped<IRecordSourceCheckService, RecordSourceCheckService>();
        services.AddScoped<ICountryRecordsBehindWorldQuery, CountryRecordsBehindWorldQuery>();
        services.AddScoped<IRecordsWaitingProbe>(sp => new RecordsWaitingProbe(
            sp.GetRequiredService<ICountryRecordsBehindWorldQuery>(),
            sp.GetRequiredService<IRecordCountriesProvider>(),
            sp.GetRequiredService<IRecordCountryFetcher>(),
            sp.GetRequiredService<IRecordCountryRunQueue>(),
            sp.GetRequiredService<ISettingsService>()));
        services.AddScoped<IAdminRepository, AdminRepository>();
        services.AddScoped<ICompetitionAdminRepository, CompetitionAdminRepository>();
        services.AddScoped<ICategoryAdminRepository, CategoryAdminRepository>();
        services.AddScoped<IStyleAdminRepository, StyleAdminRepository>();
        // Справочник «место → длина бассейна» (П4): поиск для превью/results-auto + CRUD админки
        services.AddScoped<IVenuePoolService, VenuePoolService>();
        services.AddScoped<IVenuePoolAdminRepository, VenuePoolAdminRepository>();
        services.AddScoped<IPointRulesAdminRepository, PointRulesAdminRepository>();
        services.AddScoped<ISeriesAdminRepository, SeriesAdminRepository>();
        services.AddScoped<ISeriesBinder, SeriesBinder>();
        services.AddScoped<ISeriesEmblemReader, SeriesEmblemReader>();
        services.AddScoped<IResultAdminRepository, ResultAdminRepository>();
        services.AddScoped<IResultTransferService, ResultTransferService>();
        // Деление схлопнутой многодневки по дням без переимпорта (multiday-split-plan, М2).
        services.AddScoped<ICompetitionDaySplitService, CompetitionDaySplitService>();
        // Обзор: кто ещё схлопнут и чьи дни не собраны в событие (multiday-split-plan, М4).
        services.AddScoped<ICollapsedDaysReviewService, CollapsedDaysReviewService>();
        // «Проверить, чего не хватает» у Р115 — программа loglig ↔ дни в базе (Р123).
        services.AddScoped<IProgrammeCheckService, ProgrammeCheckService>();
        // Р124: «Затянуть этот день» — день старта, лежащий на loglig отдельным соревнованием.
        services.AddScoped<ISiblingDayPullService, SiblingDayPullService>();
        // Сбор отдельных соревнований в событие — «дни есть, события нет» (там же, М4).
        services.AddScoped<ICompetitionDayJoinService, CompetitionDayJoinService>();
        services.AddScoped<IClubAdminRepository, ClubAdminRepository>();
        services.AddScoped<IClubPublicRepository, ClubPublicRepository>();
        services.AddScoped<IStartListPublicRepository, StartListPublicRepository>();
        // Календарь сезона главной /competitions (competitions-home-plan, Б1).
        services.AddScoped<ICompetitionCalendarRepository, CompetitionCalendarRepository>();
        // API «что качать» для друга с ключом (docs/plans/azure-inbox-plan.md §7-бис).
        services.AddScoped<IInboxService, InboxService>();
        services.AddScoped<IInboxCardService, Swimm.Infrastructure.Services.Inbox.InboxCardService>();
        services.AddScoped<IInboxPagesService, Swimm.Infrastructure.Services.Inbox.InboxPagesService>();
        // Журнал папки Azure (И1): порт хранилища (только чтение) и обход. Адрес Inbox:BlobAccountUrl пуст — не настроено.
        services.AddSingleton<IInboxBlobStore, Swimm.Infrastructure.Services.Inbox.AzureInboxBlobStore>();
        services.AddScoped<IInboxScanService, Swimm.Infrastructure.Services.Inbox.InboxScanService>();
        // И2: стартовый лист из папки — сигнал (отчёт друга, запрос статуса) и занесение.
        services.AddSingleton<IInboxImportSignal, Swimm.Infrastructure.Services.Inbox.InboxImportSignal>();
        services.AddScoped<IInboxStartListImportService, Swimm.Infrastructure.Services.Inbox.InboxStartListImportService>();
        // Документы внешних источников (задача source-docs, data-sources-plan §5): клиент архива swim4you,
        // склад с записью (та же папка Azure или SourceDocs:LocalFolder) и сам прогон.
        services.AddHttpClient(Services.Sources.Swim4YouArchiveClient.HttpClientName, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(120);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; protocol-archiver)");
        });
        services.AddScoped<ISourceArchiveClient, Services.Sources.Swim4YouArchiveClient>();
        services.AddSingleton<ISourceDocumentStore, Services.Sources.SourceDocumentStore>();
        // Одна очередь запросов к источнику на обе его задачи — синглтон.
        services.AddSingleton(sp => new Services.Sources.SourceRequestGate(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddScoped<ISourceCalendarService, Services.Sources.SourceCalendarService>();
        services.AddScoped<ISourceDocsService, Services.Sources.SourceDocsService>();
        services.AddScoped<IBirthDateBackfillService, Services.Sources.BirthDateBackfillService>();
        services.AddScoped<ISourceDocsCardService, Services.Sources.SourceDocsCardService>();
        services.AddScoped<IClubOverviewRepository, ClubOverviewRepository>();
        services.AddScoped<ISeasonBestRepository, SeasonBestRepository>();
        // Витринный сезон — ОДИН на продукт (docs/season-boundary-rule.md): его спрашивают
        // и клуб, и страница пловца, и /season-best. Копия расчёта в любом из них снова
        // разъедется с правилом — так и появился баг 2026-09-01.
        services.AddScoped<IShowcaseSeasonProvider, ShowcaseSeasonProvider>();
        services.AddScoped<ISwimmerPageRepository, SwimmerPageRepository>();
        services.AddScoped<IUserFavoriteRepository, UserFavoriteRepository>();
        services.AddScoped<IAppUserNames, AppUserNames>();
        services.AddScoped<ICompetitionVisitCatalog, CompetitionVisitCatalog>();
        // Персональный план на соревнование в табе Start list (Т3)
        services.AddScoped<IStartListPlanRepository, StartListPlanRepository>();
        services.AddScoped<IUserMediaRepository, UserMediaRepository>();
        services.AddScoped<IMySwimsRepository, MySwimsRepository>();
        services.AddScoped<ISwimCardsRepository, SwimCardsRepository>();
        services.AddScoped<IReactionRepository, ReactionRepository>();
        services.AddScoped<IUserMediaPublicationService, UserMediaPublicationService>();
        services.AddScoped<IMediaReportService, MediaReportService>();
        services.AddScoped<HubGroupCrudCore>();
        services.AddScoped<IHubGroupAdminService, HubGroupAdminService>();
        services.AddScoped<IHubGroupPublicRepository, HubGroupPublicRepository>();
        services.AddScoped<IHubGroupPermissionService, HubGroupPermissionService>();
        services.AddScoped<IEntityDisplayRepository, EntityDisplayRepository>();
        services.AddScoped<IHubGroupUserService, HubGroupUserService>();
        // Права на контент отдельно от входа (docs/plans/content-permissions-plan.md).
        services.AddScoped<IContentPermissionService, ContentPermissionService>();
        // «Set up profile» (docs/plans/profile-setup-plan.md) — личное, без кэша.
        services.AddScoped<IProfileSetupService, ProfileSetupService>();
        // Удаление аккаунта (docs/plans/account-deletion-plan.md): кнопка на /setup-profile и /Admin/Users.
        services.AddScoped<IAccountDeletionService, AccountDeletionService>();
        services.AddScoped<IHubGroupClubRequestAdminService, HubGroupClubRequestAdminService>();
        // Подписка группы на клуб: зовут контроллер «My groups», импорт (после коммита) и
        // склейка клубов — оба последних через необязательный параметр конструктора.
        services.AddScoped<IHubGroupClubSubscriptionService, HubGroupClubSubscriptionService>();
        // Текущий клуб в карточке пловца (Р95): пересчёт после импорта, CLI, ручная правка.
        services.AddScoped<ISwimmerClubRefreshService, SwimmerClubRefreshService>();
        // Р98: пересчёт только заводит кандидата; применяет его сверка с loglig (фон, CLI, кнопка).
        // Сигнал «импорт завёл кандидатов» — синглтон процесса, его ждёт фоновая служба.
        services.AddScoped<ISwimmerClubLogligCheckService, SwimmerClubLogligCheckService>();
        services.AddSingleton<ISwimmerClubCheckSignal, SwimmerClubCheckSignal>();
        // Уровни пловцов группы (docs/plans/lane-plans-plan.md) — приватные, без кэша.
        services.AddScoped<IHubGroupLevelService, HubGroupLevelService>();
        services.AddScoped<ILanePlanService, LanePlanService>();
        services.AddScoped<IRaceTimesService, RaceTimesService>();
        services.AddScoped<ITrainingRsvpService, TrainingRsvpService>();
        services.AddScoped<ITrainingSessionService, TrainingSessionService>();
        services.AddScoped<IHubGroupBreakService, HubGroupBreakService>();
        services.AddScoped<IClubPointsRepository, ClubPointsRepository>();
        services.AddScoped<IClubStandingService, ClubStandingService>();
        services.AddScoped<ICompetitionRecalculationService, CompetitionRecalculationService>();
        services.AddScoped<IImportAuditService, ImportAuditService>();
        services.AddScoped<IImportRecordPreviewService, ImportRecordPreviewService>();

        // Реестр проверок данных (Д3, docs/data-integrity.md). Проверки регистрируются как
        // IDataCheck — добавить новую значит добавить строку сюда, ничего больше не трогая.
        services.AddScoped<IDataCheckRunner, DataCheckRunner>();
        services.AddScoped<IDataCheck, ExactDuplicateCheck>();
        services.AddScoped<IDataCheck, UpsertKeyCollisionCheck>();
        services.AddScoped<IDataCheck, RelayGenderFromLegCheck>();
        services.AddScoped<IDataCheck, DuplicateEventDayCheck>();
        services.AddScoped<IDataCheck, EmptyCompetitionCheck>();
        services.AddScoped<IDataCheck, CompetitionPoolTypeUnknownCheck>();
        services.AddScoped<IDataCheck, CompetitionWaterKindNameMismatchCheck>();
        services.AddScoped<IDataCheck, RelayDistanceWithoutRelayCheck>();
        services.AddScoped<IDataCheck, FkAnomalyCheck>();
        services.AddScoped<IDataCheck, ReconciliationMismatchCheck>();
        services.AddScoped<IDataCheck, NoGenderCheck>();
        services.AddScoped<IDataCheck, GenderVsCardCheck>();
        services.AddScoped<IDataCheck, GenderVsLogligCheck>();
        services.AddScoped<IDataCheck, GenderFromLogligReviewCheck>();
        services.AddScoped<IDataCheck, EmptyRelayCheck>();
        services.AddScoped<IDataCheck, MergedSessionsCheck>();
        services.AddScoped<IDataCheck, OfficialClubPointsMismatchCheck>();
        services.AddScoped<IDataCheck, NoShowUnmatchedCheck>();
        services.AddScoped<IDataCheck, PlaceWithoutTimeCheck>();
        services.AddScoped<ILogligEventPullService, LogligEventPullService>();
        services.AddScoped<ILogligRelayBandService, LogligRelayBandService>();
        services.AddScoped<ILogligPlaceRepairService, LogligPlaceRepairService>();
        services.AddScoped<IDataCheck, SwimmerDedupCheck>();
        services.AddScoped<IDataCheck, ClubDedupCheck>();
        services.AddScoped<IDataCheck, SwimmerOrphanCheck>();
        services.AddScoped<IDataCheck, EmptyClubCheck>();
        services.AddScoped<IDataCheck, MergedClubStillUsedCheck>();
        services.AddScoped<IDataCheck, SwimmerTwoClubsInCompetitionCheck>();
        services.AddScoped<IDataCheck, SwimmerTwoClubsInEventCheck>();
        services.AddScoped<IDataCheck, SwimmerEnglishNameCheck>();
        services.AddScoped<IDataCheck, SwimmerTwoLogligPlayersCheck>();
        services.AddScoped<IDataCheck, CompetitionWithoutClubPointRuleCheck>();
        services.AddScoped<IDataCheck, CountryDuplicateCheck>();
        services.AddScoped<IDataCheck, CountryRecordSlowerThanOwnWorldCheck>();
        services.AddScoped<IDataCheck, SeriesUnboundMatchCheck>();
        services.AddScoped<IDataCheck, SeriesPartMismatchCheck>();
        services.AddScoped<IDataCheck, SeriesRegulationUncheckedCheck>();
        // П6 (prod-auto-pull-plan §4.5): старт прошёл полтора суток назад, а результатов в базе нет.
        services.AddScoped<IDataCheck, FinishedNotPulledCheck>();
        services.AddScoped<ICategoryRepository, CategoryRepository>();

        // Открытие для поиска (A10): заголовки страниц, sitemap.xml, «скрыть пловца из поиска».
        services.AddScoped<ISeoRepository, SeoRepository>();
        services.AddScoped<ISearchVisibilityService, SearchVisibilityService>();

        // Локальный вход (email + пароль)
        services.AddSingleton<IPasswordHasher, Argon2PasswordHasher>();

        // Email: есть Email:Smtp:Host (обычно через env Email__Smtp__* или user-secrets) → реальный
        // SMTP; нет — дев-реализация, логирующая письмо со ссылкой в консоль.
        var smtpSection = configuration.GetSection(SmtpEmailOptions.SectionName);
        if (!string.IsNullOrWhiteSpace(smtpSection["Host"]))
        {
            // Ручная привязка: не тащим Options.ConfigurationExtensions ради одной секции.
            services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new SmtpEmailOptions
            {
                Host = smtpSection["Host"]!.Trim(),
                Port = int.TryParse(smtpSection["Port"], out var smtpPort) ? smtpPort : 587,
                EnableSsl = !bool.TryParse(smtpSection["EnableSsl"], out var smtpSsl) || smtpSsl,
                User = smtpSection["User"] ?? "",
                Password = smtpSection["Password"] ?? "",
                From = smtpSection["From"] ?? "",
                FromName = smtpSection["FromName"] ?? "SwimHub",
            }));
            services.AddSingleton<IEmailSender, SmtpEmailSender>();
        }
        else
        {
            // Тело письма (с одноразовым токеном) уходит в лог ТОЛЬКО в Development.
            // IHostEnvironment резолвим необязательно: AddInfrastructure должен оставаться
            // самодостаточным и вне хоста (в тестах его в контейнере нет — тогда false).
            services.AddSingleton<IEmailSender>(sp => new LoggingEmailSender(
                sp.GetRequiredService<ILogger<LoggingEmailSender>>(),
                logBody: sp.GetService<IHostEnvironment>()?.IsDevelopment() ?? false));
        }

        services.AddScoped<ILocalAuthService, LocalAuthService>();

        // Web Push (docs/plans/web-push-reminders-plan.md): ключи VAPID — секция WebPush; без них
        // отправитель «не настроен», и подписки, «Send test» и напоминания молчат.
        var pushSection = configuration.GetSection(WebPushOptions.SectionName);
        services.AddSingleton(new WebPushOptions
        {
            PublicKey = pushSection["PublicKey"]?.Trim() ?? "",
            PrivateKey = pushSection["PrivateKey"]?.Trim() ?? "",
            Subject = string.IsNullOrWhiteSpace(pushSection["Subject"]) ? "mailto:noreply@swimhub.co.il" : pushSection["Subject"]!.Trim(),
        });
        services.AddHttpClient<IPushSender, WebPushSender>(c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddScoped<IPushSubscriptionService, PushSubscriptionService>();
        services.AddScoped<ITrainingReminderService, TrainingReminderService>();
        services.AddScoped<ICoachRequestNotifier, CoachRequestNotifier>();
        services.AddScoped<ILanePlanNotifier, LanePlanNotifier>();

        // DB migrator
        services.AddScoped<IDbMigrator, DbMigrator>();

        // Одноразовый сид рекордов/нормативов из легаси JS (dotnet run -- --seed-records <dir>)
        services.AddScoped<IRecordsSeeder, RecordsSeeder>();

        // Одноразовый сид тренировок «Дельфин-мастерс» (dotnet run -- --seed-dolphin-training ...)
        services.AddScoped<IDolphinTrainingSeeder, DolphinTrainingSeeder>();
        services.AddScoped<IPersonaSeeder, PersonaSeeder>();

        // Склейка пловцов-дублей (dry-run по умолчанию; см. docs/tasks/dedup-report.md)
        services.AddScoped<ISwimmerMergeService, SwimmerMergeService>();
        services.AddScoped<IRelayMemberBackfillService, RelayMemberBackfillService>();
        services.AddScoped<ISplitAttachService, SplitAttachService>();
        // Та же доклейка сама после импорта + итог последней доклейки дня для чек-листа (23.11.2026).
        services.AddScoped<ISplitAutoAttachService, SplitAutoAttachService>();
        services.AddScoped<ISplitAttachJournal, SplitAttachJournal>();
        services.AddScoped<IRelayLegCleanupService, RelayLegCleanupService>();
        services.AddScoped<ISwimmerDedupService, SwimmerDedupService>();

        // Склейка клубов-дублей (docs/tasks/club-merge-plan.md, фаза B)
        services.AddScoped<IClubMergeService, ClubMergeService>();
        services.AddScoped<IClubDedupService, ClubDedupService>();
        // Что знает loglig про общих пловцов пары-кандидата (Р112)
        services.AddScoped<IClubPairLogligService, ClubPairLogligService>();

        // «Развязка» пар дедупа (пловцы/клубы): пара помечена «не дубли» — не всплывает
        services.AddScoped<IDedupIgnoreService, DedupIgnoreService>();

        // «Входящие» автозабора isr.org.il (фаза 6); провайдер живёт в Swimm.Parsing
        services.AddScoped<ICompetitionDiscoveryService, CompetitionDiscoveryService>();
        // Журнал запусков фоновых задач по расписанию (В12): «последний запуск» в базе, не в памяти
        services.AddScoped<IJobRunStore, JobRunStore>();
        // «Ждёт тебя» у results-auto — счётчик и «Требует внимания» мониторинга /Admin/Jobs
        services.AddScoped<IResultsAutoWaitingQuery, ResultsAutoWaitingQuery>();
        services.AddScoped<IStartListPullService, StartListPullService>();
        services.AddScoped<IStartListStitchService, StartListStitchService>();
        // Автосклейка надёжных двойников по неявкам (25.11.2026) — шаг импорта после сшивки.
        services.AddScoped<INoShowTwinMergeService, NoShowTwinMergeService>();
        services.AddScoped<IRowPlayerTwinMergeService, RowPlayerTwinMergeService>();
        services.AddScoped<IStartListScheduleService, StartListScheduleService>();
        // Справка о старте: разминка руками + переопределение флага «чемпионат» (Т1)
        services.AddScoped<IMeetInfoAdminService, MeetInfoAdminService>();

        // «Затянуть» одну строку входящих — общий путь одиночной кнопки и пакетного забора
        services.AddScoped<IDiscoveryPreviewService, DiscoveryPreviewService>();

        // Пакетное затягивание: пачка живёт дольше HTTP-запроса, поэтому синглтон
        services.AddSingleton<IBulkPullService, BulkPullService>();

        // results-auto (П5): тик фоновой задачи — тот же путь, что строка пачки, плюс гейты §4.4
        services.AddScoped<IResultsAutoService, ResultsAutoService>();
        // Прогноз обращений расписаний к loglig / :2053 на 24 ч — блок /Admin/Jobs (09.12.2026).
        services.AddScoped<ILogligForecastService, LogligForecastService>();
        // П6: письма results-auto Владу (сразу — «не сошлось», раз в сутки — сводка). Импортёр
        // (IResultsAutoImporter) регистрирует API: ему нужно имя фонового актора аудита.
        services.AddScoped<IResultsAutoMailer, ResultsAutoMailer>();

        // Ленивая сверка подозрительных заплывов превью с карточками loglig
        services.AddScoped<IPreviewRecordCheckService, PreviewRecordCheckService>();

        // Штамповка loglig-id пловцам по протоколу соревнования — кнопка «Loglig-id» и CLI
        // `--stamp-loglig-ids`; после импорта не идёт с 08.12.2026 (привязку делает Р132)
        services.AddScoped<ILogligStampService, LogligStampService>();

        // Игрок loglig у каждой личной строки (Р122) — после импорта results-auto, ночью и CLI `--stamp-row-players`
        services.AddScoped<ILogligRowPlayerService, LogligRowPlayerService>();

        // Ночная служба loglig-rows-night: кого обойти (дни без игроков loglig). Раннер — в API.
        services.AddScoped<ILogligRowsNightService, LogligRowsNightService>();
        // Ночная очередь :2053 (этап 2б): постановка, показ на /Admin/Jobs, «вернуть в очередь».
        services.AddScoped<ILogligNightQueue, Services.LogligNight.LogligNightQueueService>();
        // Шаги ночи :2053 (этап 2б): раннер берёт их все и идёт в порядке таблицы «вид × уровень».
        services.AddScoped<ILogligNightStep, Services.LogligNight.LogligNightClubNewStep>();
        services.AddScoped<ILogligNightStep, Services.LogligNight.LogligNightHeatPagesStep>();
        services.AddScoped<ILogligNightStep, Services.LogligNight.LogligNightGenderStep>();
        services.AddScoped<ILogligNightStep, Services.LogligNight.LogligNightVerifyStep>();
        services.AddScoped<ILogligNightStep, Services.LogligNight.LogligNightScaleStep>();
        services.AddScoped<ILogligNightStep, Services.LogligNight.LogligNightSplitsStep>();
        services.AddScoped<ILogligNightStep, Services.LogligNight.LogligNightClubRepeatStep>();

        // Пол пловца с карточки loglig, когда у нас он пуст (Р125) — после импорта и кнопкой в Health
        services.AddScoped<ILogligCardGenderService, LogligCardGenderService>();
        services.AddSingleton<LogligCardGenderGate>();
        services.AddScoped<LogligGenderReviewFinder>();
        // Р126: сухой расчёт последствий проставления пола — карточки Overview считает сам ResultRepository.
        services.AddScoped<IGenderImpactService, GenderImpactService>();
        services.AddScoped<IGenderOverviewPreview>(sp => (Swimm.Infrastructure.Repositories.ResultRepository)sp.GetRequiredService<IResultRepository>());

        // Привязка соревнования к его compID-источникам стартового протокола (админка).
        services.AddScoped<ICompetitionSourceAdminService, CompetitionSourceAdminService>();

        // «Синхронизация языков» из Discovery: EN/HE-имена пловцов из двуязычной пары PDF
        services.AddScoped<ISwimmerNameSyncService, SwimmerNameSyncService>();

        // Чтение приватных тренировок группы (вкладка «Тренировки»)
        services.AddScoped<IHubGroupTrainingRepository, HubGroupTrainingRepository>();

        // Медиа группы (галерея + медиа тренировок)
        services.AddScoped<IHubGroupMediaService, HubGroupMediaService>();

        // Темп запросов к loglig / isr.org.il: одна пауза на весь процесс и молчание после 429
        // (OutboundPaceRules). На ВСЕХ клиентах фабрики — обработчик сам смотрит адрес, чужие
        // пропускает; так под паузу попадают и клиенты Swimm.Parsing, и любой новый обход.
        services.AddSingleton<Services.OutboundPace.OutboundPaceGate>();
        services.AddSingleton<IOutboundPaceStatus>(sp => sp.GetRequiredService<Services.OutboundPace.OutboundPaceGate>());
        services.AddTransient<Services.OutboundPace.OutboundPaceHandler>();
        services.ConfigureHttpClientDefaults(b =>
            b.AddHttpMessageHandler<Services.OutboundPace.OutboundPaceHandler>());

        // Дневной потолок loglig.com:2053 и его счётчик (docs/plans/loglig-week-budget-plan.md §3, §4): обработчик выше
        // спрашивает потолок, отметки пишет фоновый писатель (без флагов: наружу не ходит). Процесс (prod / prodadmin /
        // local, идут ли заборы) регистрирует Program.cs; без него — локальный без заборов.
        services.TryAddSingleton(Swimm.Application.Mapping.Loglig2053Process.Default);
        // Резерв заборам — обязательные запросы, которые расписание ещё сделает сегодня (прогноз по дням §6, кэш 5 мин).
        services.AddScoped<ILogligDayForecastService, Services.LogligBudget.LogligDayForecastService>();
        services.AddScoped<ILogligSplitProbeService, Services.LogligBudget.LogligSplitProbeService>();
        services.AddSingleton<ILoglig2053Reserve, Services.LogligBudget.Loglig2053ForecastReserve>();
        // Карточка «loglig» дашборда /Admin (§7): счётчик по дням и процессам + прогноз.
        services.AddScoped<ILogligDayCardService, Services.LogligBudget.LogligDayCardService>();
        services.AddSingleton<Services.LogligBudget.ILoglig2053CountStore, Services.LogligBudget.Loglig2053CountStore>();
        services.AddSingleton<Services.LogligBudget.Loglig2053CountWriter>();
        services.AddHostedService(sp => sp.GetRequiredService<Services.LogligBudget.Loglig2053CountWriter>());
        services.AddSingleton<ILoglig2053Budget, Services.LogligBudget.Loglig2053DayBudget>();
        // П1: «:2053 закрыт до» по Retry-After — в базе по процессу, читается при старте (§5).
        services.AddSingleton<Services.LogligBudget.ILoglig2053BlockStore, Services.LogligBudget.Loglig2053BlockStore>();
        services.AddSingleton<Services.LogligBudget.Loglig2053BlockKeeper>();
        services.AddHostedService<Services.LogligBudget.Loglig2053BlockLoader>();
        // Проба темпа :2053 (задача loglig-2053-probe, 16.12.2026): один GET корня мимо выключателей и потолка. Свой клиент —
        // как «loglig» ниже, но без перехода по редиректу: проба — ровно один запрос.
        services.AddScoped<ILoglig2053ProbeService, Services.LogligBudget.Loglig2053ProbeService>();
        services.AddHttpClient(Services.LogligBudget.Loglig2053ProbeService.HttpClientName,
                c => c.MaxResponseContentBufferSize = Swimm.Application.Constants.OutboundLimits.MaxResponseBytes)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = false,
            });

        // Loglig ID (docs/loglig-id-plan.md, шаги 2-3): клиент карточки игрока + сверка результатов.
        // Карточка отдаётся после self-redirect с кукой DetailsPageVisited — нужны CookieContainer
        // и AllowAutoRedirect.
        // Предел ответа (§6 prod-auto-pull-plan): тот же клиент читает регламент и страницы
        // results-auto в публичном процессе. Таймаут — умолчание HttpClient (100 с).
        services.AddHttpClient("loglig", c => c.MaxResponseContentBufferSize = Swimm.Application.Constants.OutboundLimits.MaxResponseBytes)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                UseCookies = true,
                CookieContainer = new CookieContainer(),
                AllowAutoRedirect = true,
            });
        // Английские карточки: куку языка шлём заголовком, контейнера нет — иначе она
        // переключила бы язык и у общего «loglig» (LogligClient.GetPlayerEnglishNameAsync).
        services.AddHttpClient(LogligClient.EnglishClientName, c => c.MaxResponseContentBufferSize = Swimm.Application.Constants.OutboundLimits.MaxResponseBytes)
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                UseCookies = false,
                AllowAutoRedirect = true,
            });
        services.AddScoped<ILogligClient, LogligClient>();
        services.AddScoped<ILogligMatchService, LogligMatchService>();
        services.AddScoped<IOfficialClubStandingService, OfficialClubStandingService>();
        services.AddScoped<ICompetitionLoglig2053Marks, CompetitionLoglig2053Marks>();
        services.AddScoped<IRegulationStore, RegulationStore>();
        services.AddScoped<IRegulationFetchService, RegulationFetchService>();

        // Поиск кандидатов Loglig ID (шаг 4): serper.dev вместо закрытого Google CSE. Graceful —
        // пустой CandidateSearch:ApiKey отключает поиск (см. SerperCandidateSearchProvider).
        services.AddHttpClient("serper");
        services.AddScoped<ICandidateSearchProvider, SerperCandidateSearchProvider>();

        // Loglig ID (шаг 5): оркестрация привязки для админ-UI.
        services.AddScoped<ILogligLinkService, LogligLinkService>();

        // Loglig ID (шаг 6): краудсорс-предложения + ночная верификация.
        services.AddScoped<ILogligSuggestionService, LogligSuggestionService>();
        services.AddScoped<IEnglishNameRepairService, EnglishNameRepairService>();

        // Сводка «Статус данных» для дашборда /Admin (docs/plans/admin-dashboard-status-cards-plan.md)
        services.AddScoped<IRecordQualityService, RecordQualityService>();
        services.AddScoped<IDashboardStatusService, DashboardStatusService>();

        // Здоровье ссылок UserMedia (фаза 7.5): on-demand проверка живости по кнопке /Admin/Media.
        services.AddHttpClient("media-link-check", c =>
        {
            c.Timeout = TimeSpan.FromSeconds(10);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SwimmLinkCheck/1.0");
        });
        services.AddScoped<IUserMediaLinkChecker, UserMediaLinkChecker>();

        // IndexNow (25.12.2026): после импорта — адреса изменённых страниц поисковикам. Включён
        // только на проде и в ProdAdmin (IndexNow:Enabled); таймаут короткий — импорт его ждёт.
        services.AddHttpClient(IndexNowNotifier.HttpClientName, c =>
        {
            c.Timeout = TimeSpan.FromSeconds(10);
            c.DefaultRequestHeaders.UserAgent.ParseAdd("SwimHubIndexNow/1.0");
        });
        services.AddScoped<IIndexNowNotifier, IndexNowNotifier>();

        // Аудит ручных мутаций админки (фаза 7.4): запись «кто/что/когда» + чтение журнала.
        // Actor приходит через ICurrentActor (реализация в API-слое поверх HttpContext).
        services.AddScoped<IAdminAuditService, AdminAuditService>();
        services.AddScoped<IAdminAuditRepository, AdminAuditRepository>();

        // Deep-link выборки «здоровье данных» дашборда (T3b, docs/tasks/dashboard-deeplinks-lists-sonnet.md)
        services.AddScoped<IDataQualityService, DataQualityService>();
        services.AddScoped<ISuspectResultService, SuspectResultService>();

        return services;
    }

    /// <summary>
    /// Общие настройки источника соединений обоих контекстов EF: спаны телеметрии без лишнего события
    /// (<see cref="NpgsqlTracingDefaults"/>) и тёплый пул (<see cref="NpgsqlPoolDefaults"/>).
    /// </summary>
    private static void ConfigureDataSource(Npgsql.NpgsqlDataSourceBuilder dataSource)
    {
        NpgsqlTracingDefaults.Apply(dataSource);
        NpgsqlPoolDefaults.Apply(dataSource);
    }

    /// <summary>
    /// Источник соединений моста кэша — свой, мимо пула EF: слушающее соединение живёт часами, и
    /// держать его в общем пуле значило бы отнять слот у запросов. KeepAlive — чтобы обрыв
    /// (перезапуск сервера, балансировщик Azure) замечался, а не висел молча.
    /// </summary>
    private static Npgsql.NpgsqlDataSource BridgeDataSource(string? connectionString, int timeoutSeconds)
    {
        var b = new Npgsql.NpgsqlConnectionStringBuilder(connectionString)
        {
            Timeout = timeoutSeconds,
            CommandTimeout = timeoutSeconds,
            KeepAlive = 30,
            ApplicationName = "swimm-cache-bridge",
        };
        var ds = new Npgsql.NpgsqlDataSourceBuilder(b.ConnectionString);
        NpgsqlTracingDefaults.Apply(ds);
        return ds.Build();
    }
}
