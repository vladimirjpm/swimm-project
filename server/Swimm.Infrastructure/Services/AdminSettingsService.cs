using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Настройки /Admin/Settings (thread-safe). Реестр ключей, тип, описание и дефолты — в коде
/// (<see cref="SeedDefaults"/>); ИЗМЕНЁННЫЕ значения — в БД, таблица <see cref="TableName"/>
/// (решение В7, docs/plans/azure-deploy-plan.md §10). Читается всё из памяти: база — только
/// источник при загрузке и место записи при правке.
///
/// Зачем БД. С В17 админка работает в другом процессе (локально, ProdAdmin): режим обслуживания,
/// включённый ею, прод видит только через общую базу. Перечитать велит мост кэша
/// (<see cref="CacheBridgeListener"/>: правка пишет строку → сброс метки таблицы уходит в канал);
/// на случай потерянного сообщения слушатель перечитывает и сам, раз в 5 минут.
///
/// Без хранилища (тесты, <c>new AdminSettingsService(cache)</c>) — чисто в памяти, как раньше.
/// </summary>
public class AdminSettingsService : ISettingsService, IReloadableSettings
{
    /// <summary>Таблица изменённых значений — её метку кэша слушает мост, чтобы перечитать.</summary>
    public const string TableName = "Sys_AdminSettings";

    /// <summary>База лежит — не долбим её на каждом GetValue: следующая попытка не раньше чем через…</summary>
    private static readonly TimeSpan LoadRetry = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, AdminSetting> _settings = new();
    private readonly Dictionary<string, AdminSetting> _defaults = new(StringComparer.Ordinal);
    private readonly IMemoryCache _cache;
    private readonly IAdminSettingsStore? _store;
    private readonly ILogger? _logger;

    private readonly object _loadGate = new();
    private volatile bool _loaded;
    private bool _loading;
    private DateTime _retryAfterUtc;

    /// <param name="development">
    /// Среда Development: от неё зависят дефолты отладочного толка (доля сверки кэша на
    /// попадании — там ощутимая, на проде 0).
    /// </param>
    /// <param name="store">Где лежат изменённые значения; null — только память (тесты).</param>
    public AdminSettingsService(IMemoryCache cache, bool development = false,
        IAdminSettingsStore? store = null, ILogger<AdminSettingsService>? logger = null)
    {
        _cache = cache;
        _store = store;
        _logger = logger;
        SeedDefaults(development);
        foreach (var (key, setting) in _settings) _defaults[key] = setting;
    }

    private void SeedDefaults(bool development)
    {
        var defaults = new AdminSetting[]
        {
            new("MaintenanceMode", "false", "bool", "livesite",
                "Режим обслуживания: true — сайт закрыт для всех кроме админов, показывается заглушка"),
            new("SchemaCacheTTL", "10", "int", "admin",
                "Время жизни кеша схемы БД в минутах. После истечения — схема перечитывается из PostgreSQL"),
            new("ForceRefresh", "false", "bool", "admin",
                "Если true — кеш схемы сбрасывается при каждом запросе (отключает кеширование)"),
            new("ShowSystemTables", "false", "bool", "admin",
                "Показывать системные объекты PostgreSQL (схемы pg_catalog/information_schema) в схеме БД"),
            new("DefaultSchema", "public", "string", "both",
                "SQL-схема для фильтрации таблиц. Используется в admin (db.html) и может использоваться в публичных запросах"),
            new("ResultsLoadMode", "client", "string", "livesite",
                "Режим загрузки результатов клиентом: full — всё соревнование целиком (как сейчас); " +
                "paged — постранично с фильтрами на сервере (включится в фазе 3); " +
                "client — клиент выбирает сам через ?loadMode= (по умолчанию full). " +
                "full/paged принудительны — URL-параметр клиента игнорируется"),
            // Дефолты групп = рабочий режим (решение 10.09.2026): значения живут в памяти и после
            // рестарта возвращаются сюда. Исключения по конкретным людям — в /Admin/Users (в БД).
            new("HubGroupCreationPolicy", "any", "string", "livesite",
                "Кто создаёт группы (SwimHub): admin — только админ; coach — админ и тренеры; " +
                "any — любой вошедший пользователь (в пределах лимита)"),
            new("HubGroupMaxPerUser", "3", "int", "livesite",
                "Сколько групп может ВЛАДЕТЬ обычный пользователь (официальные тоже в счёт). " +
                "Персональный лимит в /Admin/Users важнее; на админа не действует"),
            new("HubGroupMaxPerCoach", "3", "int", "livesite",
                "Сколько групп может ВЛАДЕТЬ пользователь с ролью Coach. Персональный лимит в " +
                "/Admin/Users важнее; на админа не действует"),
            // Лимиты избранного (решение 10.09.2026): сердечко должно что-то выделять, а список
            // «весь клуб» — это группа. Правило и тексты — FavoritesRules.
            new(FavoritesRules.MaxSwimmersKey, FavoritesRules.DefaultMaxSwimmers.ToString(), "int", "livesite",
                "Сколько ПЛОВЦОВ можно держать в избранном (звезда «это я» тоже в счёт), 1..200. " +
                "Кто уже выше лимита, ничего не теряет — только не может добавить"),
            new(FavoritesRules.MaxClubsKey, FavoritesRules.DefaultMaxClubs.ToString(), "int", "livesite",
                "Сколько КЛУБОВ можно держать в избранном, 1..200. Избранный клуб в пловцов не " +
                "разворачивается и в лимит пловцов не идёт"),
            // Потолки групп (Ш3.0, 28.09.2026): аккаунты дешёвые — у каждой самообслуживаемой
            // вставки есть потолок. Правило и тексты — HubGroupQuotaRules.
            new(HubGroupQuotaRules.MaxAccountMembersKey, HubGroupQuotaRules.DefaultMaxAccountMembers.ToString(), "int", "livesite",
                "Сколько АККАУНТОВ (участники + заявки) может быть в одной группе, 1..5000. Действует " +
                "и на самозапись, и на добавление по email; на админа сайта тоже"),
            new(HubGroupQuotaRules.MaxManualSwimmersKey, HubGroupQuotaRules.DefaultMaxManualSwimmers.ToString(), "int", "livesite",
                "Сколько ПЛОВЦОВ владелец может добавить в состав группы руками, 1..5000. Пловцы из " +
                "подписки на клуб не в счёт"),
            new(HubGroupQuotaRules.MaxMembershipsPerUserKey, HubGroupQuotaRules.DefaultMaxMembershipsPerUser.ToString(), "int", "livesite",
                "В скольких группах может СОСТОЯТЬ один аккаунт (участник + заявки), 1..5000. " +
                "Группы, которыми он владеет или админит, не в счёт"),
            new(HubGroupQuotaRules.MaxPendingPerUserKey, HubGroupQuotaRules.DefaultMaxPendingPerUser.ToString(), "int", "livesite",
                "Сколько ЗАЯВОК на вступление аккаунт может держать одновременно, 1..5000"),
            new(HubGroupQuotaRules.SelfJoinEnabledKey, "true", "bool", "livesite",
                "Самозапись в группы: false — кнопка «Join» закрыта всем (рубильник на волну спама). " +
                "Добавление участника админом группы по email работает"),
            // Права на контент (docs/plans/content-permissions-plan.md): политика для тех, у кого
            // в /Admin/Users нет своего исключения. Дефолт true — сайт ведёт себя как до плана
            // (решение Влада 18.11.2026). Правило — ContentPermissionRules.
            new(ContentPermissionRules.DefaultCanAddPhotosKey, "true", "bool", "livesite",
                "Права на контент: может ли пользователь без своего исключения в /Admin/Users добавлять " +
                "ФОТО и альбомы (ссылки). Админу сайта всегда можно"),
            new(ContentPermissionRules.DefaultCanAddVideosKey, "true", "bool", "livesite",
                "Права на контент: может ли пользователь без своего исключения в /Admin/Users добавлять " +
                "ВИДЕО (ссылки). Админу сайта всегда можно"),
            new(ContentPermissionRules.DefaultCanPublishKey, "true", "bool", "livesite",
                "Права на контент: может ли пользователь без своего исключения в /Admin/Users показывать " +
                "медиа другим — заявки на публикацию в клуб/группу, галерея группы, ссылки к тренировкам. " +
                "false — «новым только после одобрения админом» (исключение «да» в /Admin/Users). " +
                "Уже опубликованное смена не трогает"),
            // Жалобы «Report» (Р62, 29.09.2026): правило и пределы — MediaReportRules.
            new(MediaReportRules.HideThresholdKey, MediaReportRules.DefaultHideThreshold.ToString(), "int", "livesite",
                "Жалобы на медиа: сколько ОТКРЫТЫХ жалоб от разных аккаунтов прячет медиа со всех витрин " +
                "(включая страницу группы) до решения админа сайта на /Admin/MediaReports, 1..100. " +
                "Действует на новые жалобы: уже спрятанное смена порога не возвращает"),
            // Дефолт perGroup (решение 11.09.2026, §6-6): иначе галочка «Public group» у группы
            // ни на что не влияла. Приватная = только для участников, остальным — заглушка.
            new(HubGroupVisibilityRules.SettingKey, HubGroupVisibilityRules.Default, "string", "livesite",
                "Видимость групп: perGroup — решает галочка «Public group» у группы (снята — группу " +
                "видят только участники, остальным страница «только для участников», в каталоге её нет); " +
                "public — все группы открыты всем, галочка не действует; private — все группы только для участников"),
            // Бегущая лента внизу /, /competitions, /groups (16.10.2026): пока имена и времена в
            // ней выдуманные, поэтому дефолт — выключена. Читает клиент через /api/client-config.
            new("RecordTickerEnabled", "false", "bool", "livesite",
                "Бегущая лента внизу главной, /competitions и /groups: true — показывать. Пока в ней " +
                "ВЫДУМАННЫЕ имена и времена (заглушка до реальных данных), поэтому на проде её нет и при true"),
            // Защита читающего API, ступень 2 по разнообразию (З3в, ReadApiRules; 08.12.2026). Читает сайт
            // на каждый запрос — правка из ProdAdmin доходит до прода мостом кэша, без перезапуска.
            new(ReadApiRules.DiversityStage2Key, "true", "bool", "livesite",
                "Защита API от выкачки: клиент (адрес или аккаунт), открывший за час столько разных пловцов или " +
                "соревнований (пороги ниже), сразу получает ступень 2 — задержку 1–3 с и ответы без наших " +
                "выводов (PB, рекорды, уровни) — до конца часа. false — только ступени по числу запросов. " +
                "Подробности — /Admin/ApiProtection"),
            new(ReadApiRules.DiversitySwimmersKey, ReadApiRules.SuspectSwimmersPerHour.ToString(), "int", "livesite",
                "Порог ступени 2 по разнообразию: разных пловцов за час с одного клиента, 1..100000 (вошедшему вдвое больше). " +
                "Живой человек за час открывает единицы-десятки карточек"),
            new(ReadApiRules.DiversityCompetitionsKey, ReadApiRules.SuspectCompetitionsPerHour.ToString(), "int", "livesite",
                "Порог ступени 2 по разнообразию: разных соревнований за час с одного клиента, 1..100000 (вошедшему " +
                "вдвое больше). Выкачка 07.12.2026 — 140 соревнований за 6 минут"),
            // Свой потолок ботов и темп страниц (З3д, ReadApiRules; решение Влада 18.12.2026). Читаются на запрос.
            new(ReadApiRules.BotLimitsKey, "true", "bool", "livesite",
                "Защита API: клиент, сам назвавшийся роботом (curl, ClaudeBot, GPTBot…; проверенных Googlebot и " +
                "Bingbot не касается), считается по своему потолку — пороги ниже. false — боты идут по общим " +
                "порогам, как люди. Подробности — /Admin/ApiProtection"),
            new(ReadApiRules.BotStage1Key, ReadApiRules.BotStage1PerHour.ToString(), "int", "livesite",
                "Потолок бота, ступень 1 (задержка 1–3 с): больше стольких запросов в час, 1..100000. " +
                "Обычный бот делает до 20 в час"),
            new(ReadApiRules.BotStage2Key, ReadApiRules.BotStage2PerHour.ToString(), "int", "livesite",
                "Потолок бота, ступень 2 (задержка + ответы без наших выводов): больше стольких запросов в час, 1..100000"),
            new(ReadApiRules.BotStage3Key, ReadApiRules.BotStage3PerHour.ToString(), "int", "livesite",
                "Потолок бота, ступень 3 (отказ 429 до конца часа): больше стольких запросов в час, 1..100000"),
            new(ReadApiRules.BotDiversityKey, ReadApiRules.BotDiversityPerHour.ToString(), "int", "livesite",
                "Потолок бота по разнообразию: столько разных пловцов ИЛИ соревнований за час — сразу ступень 2 " +
                "до конца часа, 1..100000"),
            // Одновременные запросы ботов (ReadApiBotGate; решение Влада 22.12.2026). Выключатель — ReadApiBotLimits.
            new(ReadApiRules.BotConcurrentPerClientKey, ReadApiRules.BotConcurrentPerClient.ToString(), "int", "livesite",
                "Сколько запросов одного бота сайт выполняет одновременно, 1..1000. Лишние ждут места, не дождались — 429. " +
                "Проверенных Googlebot и Bingbot не касается"),
            new(ReadApiRules.BotConcurrentTotalKey, ReadApiRules.BotConcurrentTotal.ToString(), "int", "livesite",
                "Сколько запросов всех ботов вместе сайт выполняет одновременно, 1..1000: каждый может занять " +
                "подключение к базе, а бот ходит и с нескольких адресов"),
            new(ReadApiRules.BotConcurrentWaitKey, ReadApiRules.BotConcurrentWaitSeconds.ToString(), "int", "livesite",
                $"Сколько секунд лишний запрос бота ждёт места, прежде чем получить 429, 1..{ReadApiRules.BotConcurrentMaxWaitSeconds}"),
            new(ReadApiRules.ClubOverviewConcurrentKey, ReadApiRules.ClubOverviewConcurrent.ToString(), "int", "livesite",
                "Сколько обзоров клубов (страница клуба) сайт считает одновременно, 1..1000. Обзор — десяток запросов " +
                "к базе; лишние расчёты ждут очереди. Касается всех посетителей; готовых ответов из кэша не касается"),
            new(ReadApiRules.PagePaceStage2Key, "true", "bool", "livesite",
                "Защита API, «робот под видом браузера»: клиент, открывший за минуту столько страниц (порог ниже), " +
                "получает ступень 2 — задержку и ответы без наших выводов — до конца часа, как бы он ни назвался. " +
                "false — темп не проверяется"),
            new(ReadApiRules.PagePacePerMinuteKey, ReadApiRules.PagePacePerMinute.ToString(), "int", "livesite",
                "Порог темпа: страниц (HTML, не запросов API) за минуту с одного клиента, 1..100000 (вошедшему " +
                "вдвое больше). Человек открывает до 3 в минуту; общий Wi-Fi бассейна мешает — поднять или внести " +
                "адрес в ReadApi__Degrade__AlwaysAllow"),
            new(ReadApiRules.BotKeepSeoBodyKey, "true", "bool", "livesite",
                "Защита API, ступень 2: назвавшемуся роботом (поисковики, ИИ-поиск, SEO-роботы) HTML-страница отдаётся " +
                "с текстом для поиска (SEO-телом), остаётся только задержка 1–3 с. false — как было до 21.12.2026: " +
                "роботу на ступени 2 страница без тела. Ответов API не касается"),
            // Свой суточный лимит на адрес (З3г, ReadApiIpQuotaRules; 08.12.2026). Читается на каждый запрос.
            new(ReadApiIpQuotaRules.SettingKey, "", "string", "livesite",
                "Защита API: свой лимит запросов в СУТКИ (по Израилю) на адрес или подсеть. Формат: " +
                "«адрес=лимит» через «;», например «141.226.13.176=100; 203.0.113.0/24=0». Подсеть — один общий " +
                "лимит на все её адреса; 0 — не пускать вовсе; сверх лимита — 429 до полуночи. Считается и у вошедших. " +
                "Пусто — правил нет. Счёт за сегодня — /Admin/ApiProtection"),
            // Темп запросов к loglig / isr.org.il (OutboundPaceRules, 06.12.2026).
            new(OutboundPaceRules.GapKey, OutboundPaceRules.DefaultGapMs.ToString(), "int", "admin",
                "Пауза между запросами к loglig.com и isr.org.il в миллисекундах, 0..60000 — ОДНА на весь " +
                "процесс: все службы (стартовые протоколы, results-auto, импорт, доклейки, сверки) встают " +
                "в одну очередь. 6000 = 10 запросов в минуту. С 03.12.2026 loglig закрывает доступ на часы " +
                "после ~150 запросов подряд при 30 в минуту; снова блокирует — увеличить. Прод и ProdAdmin " +
                "читают одно значение, но очередь у каждого своя (адреса разные)"),
            new(OutboundPaceRules.BlockPauseKey, OutboundPaceRules.DefaultBlockPauseMinutes.ToString(), "int", "admin",
                "На сколько минут процесс перестаёт ходить на loglig.com и isr.org.il после ответа 429 " +
                "(«слишком много запросов»), 0..1440; 0 — не останавливаться. Пока идёт остановка, запросы " +
                "в сеть не уходят, службы видят обычный сбой сети и повторят на следующем тике. Отсчёт в " +
                "памяти процесса: рестарт его сбрасывает. Для loglig.com:2053 (П1, 10.12.2026) срок берётся из " +
                "Retry-After ответа (не меньше этого числа, не больше 14 суток) и пишется в базу по процессу — " +
                "переживает рестарт"),
            new(OutboundPaceRules.Loglig2053ManualKey, "true", "bool", "admin",
                "Ходить ли на loglig.com:2053 из работы, которую запускает админ: превью и импорт протокола " +
                "(сезон, участники, карточки пловцов), «После импорта» (Loglig-id, промежуточные), проверка " +
                "пар клубов, CLI. false — запрос в сеть не уходит, шаг видит «сеть не ответила»; PDF протокола " +
                "(loglig.com без порта) и isr.org.il не задеты. 09.12.2026 выключено: :2053 отвечает нам 429"),
            new(OutboundPaceRules.Loglig2053JobsKey, "true", "bool", "admin",
                "То же для фоновых задач расписания (results-auto, start-list, ночной обход loglig-строк и " +
                "др.). Отдельно от ручного, чтобы открыть :2053 админу для одного протокола, не выпуская туда " +
                "фон. 09.12.2026 выключено: :2053 отвечает нам 429"),
            new(OutboundPaceRules.Loglig2053ProbeOnlyKey, "false", "bool", "admin",
                "true — на loglig.com:2053 ходит ТОЛЬКО проба темпа (задача loglig-2053-probe, её включатель — " +
                "Loglig2053ProbeEnabled). Всё остальное — ручная работа и любые фоновые задачи — получает отказ до сети, как " +
                "при выключенном Loglig2053ManualEnabled/Loglig2053JobsEnabled, даже если они включены; шаги пишут «пропущено — " +
                "loglig.com:2053 разрешён только пробе». Чтобы мерить темп loglig, не смешивая пробу с другой работой"),
            // Дневной потолок запросов к loglig.com:2053 (docs/plans/loglig-week-budget-plan.md §3, 10.12.2026).
            new(Loglig2053BudgetRules.CapL1Key, Loglig2053BudgetRules.DefaultCapL1.ToString(), "int", "admin",
                "Дневной потолок запросов к loglig.com:2053 на уровне 1 (LogligLevel), 0..500; 0 — на этом уровне на " +
                ":2053 не ходим. Сутки по Израилю, счёт свой у каждого процесса (прод и ProdAdmin). Обязательные " +
                "запросы (старт-листы, регламент, зачёт, программа) идут до потолка, остальные (карточки, " +
                "промежуточные, страницы заплывов) — только в остаток, не нужный заборам. Сверх потолка запрос в сеть " +
                "не уходит, служба видит обычный отказ 429"),
            new(Loglig2053BudgetRules.CapL2Key, Loglig2053BudgetRules.DefaultCapL2.ToString(), "int", "admin",
                "Дневной потолок запросов к loglig.com:2053 на уровне 2, 0..500 (правила — как у Loglig2053DayCapL1)"),
            new(Loglig2053BudgetRules.CapL3Key, Loglig2053BudgetRules.DefaultCapL3.ToString(), "int", "admin",
                "Дневной потолок запросов к loglig.com:2053 на уровне 3, 0..500 (правила — как у Loglig2053DayCapL1)"),
            new(Loglig2053Table.SettingKey, Loglig2053Table.DefaultText, "string", "admin",
                "Таблица «вид запроса × уровень» для loglig.com:2053: сколько запросов каждого вида фон может сделать за " +
                "сутки на уровнях 1/2/3 и в каком порядке виды идут. Формат «вид=приоритет:ур1/ур2/ур3;…», число 0 — вид " +
                "выключен, 0..500; приоритет 1..99 (1 — первым). Правится таблицей на /Admin/Jobs. Потолок дня " +
                "(Loglig2053DayCapL1/L2/L3) — итог поверх таблицы. Ручную работу числа не держат (её держит потолок), " +
                "кроме карточек на импорте: их лимит — ячейка import-card, не больше 20"),
            new("DiscoveryEnabled", "false", "bool", "admin",
                "Автозабор isr.org.il: true — фоновая проверка списка соревнований по расписанию"),
            new("DiscoveryIntervalHours", "24", "int", "admin",
                "Интервал фоновой проверки isr.org.il в часах (минимум 1). Список стартов меняется " +
                "редко — раз в сутки (В12); «последний запуск» хранится в базе (Sys_JobRuns), рестарт " +
                "API заново не проверяет. Работает только там, где включены фоновые расписания (ProdAdmin)"),
            new("StartListEnabled", "false", "bool", "admin",
                "Автозабор стартового протокола (docs/plans/start-list-plan.md): true — фоновый " +
                "проход добывает logligId будущих стартов и тянет их стартовые протоколы по расписанию"),
            new("StartListDaysAhead", "14", "int", "admin",
                "Окно вперёд (в днях) для автозабора стартового протокола: сколько дней до старта " +
                "считается «предстоящим» для догрузки деталей/протокола"),
            // П3 (prod-auto-pull-plan §4.3, Р-4): свой шаг, раньше был общий с DiscoveryIntervalHours.
            new("StartListIntervalHours", "3", "int", "admin",
                "Старт-листы: как часто дочитываются детали «Входящих» (loglig-id будущих стартов), в часах " +
                "(минимум 1). С 10.12.2026 служба просыпается каждые 5 минут и идёт, только если какому-то " +
                "старту «пора» по слотам (StartListL1*, все уровни) или пора дочитать детали"),
            // Уровни запросов к loglig.com:2053 (docs/plans/loglig-week-budget-plan.md §1, §8, 10.12.2026).
            new(LogligLevels.SettingKey, LogligLevels.Default.ToString(), "string", "admin",
                "Уровень запросов к loglig.com:2053 для всех фоновых служб: 1, 2 или 3. Заборы на всех уровнях " +
                "одинаковые (старт-листы общим листом по слотам, results-auto — протокол, регламент, зачёт и " +
                "программа в свои слоты); уровни отличает дневной потолок (Loglig2053DayCapL1/L2/L3) и то, на что " +
                "идёт его остаток: уровень 2 — карточки loglig на импорте (проба промежуточных и ночные карточки — " +
                "этап 2), уровень 3 — ещё промежуточные и сверка старых кандидатов смены клуба (этап 3). Службы " +
                "карточек (игроки по строкам, смена клуба, сверка, пачка loglig-id) на этапе 1 не запускаются ни " +
                "на одном уровне. Кнопки и CLI уровня не слушают, но потолок дня считают. Переключатель — /Admin/Jobs"),
            new(StartListSweepOptions.L1WindowDaysKey, "3", "int", "admin",
                "Старт-листы, все уровни: за сколько дней до начала старт начинают проверять (1..14)"),
            new(StartListSweepOptions.L1FarSlotsKey, "6", "string", "admin",
                "Старт-листы, все уровни: часы проверки (по Израилю, через запятую) дальше 2 дней до старта, " +
                "в пределах окна StartListL1WindowDays"),
            new(StartListSweepOptions.L1NearSlotsKey, "6,20", "string", "admin",
                "Старт-листы, все уровни: часы проверки за 2 и за 1 день до старта (по Израилю, через запятую)"),
            new(StartListSweepOptions.L1StartDaySlotsKey, "6", "string", "admin",
                "Старт-листы, все уровни: часы проверки в день старта (по Израилю, через запятую)"),
            new(ResultsAutoLevelRules.SlotsKey, ResultsAutoLevelRules.DefaultSlots, "string", "admin",
                "results-auto, все уровни: часы заходов по Израилю, через запятую. Строки, которым «пора» в " +
                "ближайшие 30 минут, берутся в этот слот"),
            new(ResultsAutoLevelRules.RowsPerSlotKey, ResultsAutoLevelRules.DefaultRowsPerSlot.ToString(), "int", "admin",
                "results-auto, все уровни: сколько строк «Входящих» берётся за один слот (1..10). Строка — PDF " +
                "протокола (не :2053) и 4–6 обязательных запросов к loglig.com:2053: программа, регламент, зачёт"),
            // Тихие часы обхода (StartListSweepOptions, решение Влада 08.12.2026) — правятся и на /Admin/Jobs.
            new(StartListSweepOptions.QuietFromKey, "0", "int", "admin",
                "Старт-листы: тихие часы — с этого часа по Израилю служба не запускается (0..23). Ночью посев " +
                "не меняют, а прогон — 80–90 запросов к loglig (08.12.2026: ~325 к полудню, потом 429)"),
            new(StartListSweepOptions.QuietToKey, "6", "int", "admin",
                "Старт-листы: тихие часы — до этого часа по Израилю (0..23, не включительно). Окно через " +
                "полночь (22 → 6) работает; равен началу — тихих часов нет"),
            // П5 (prod-auto-pull-plan §4.4, Р-2): results-auto — результаты прошедших стартов.
            new(ResultsAutoModes.SettingKey, ResultsAutoModes.Off, "string", "admin",
                "Результаты прошедших стартов сами (results-auto): off — задача не работает; report — за " +
                "тик берёт одну прошедшую строку «Входящих» (не старше 7 дней, с loglig-id), разбирает как " +
                "кнопка пакетного затягивания, прогоняет гейты (🟢, не чемпионат, один день, соревнование " +
                "закончено, бассейн известен) и пишет строке вердикт «взяла бы сама» / «ждёт тебя» с причиной, " +
                "НЕ импортирует; import (П6) — то же, но «взяла бы сама» тут же импортирует тем же сервисом, " +
                "что «Затянуть», сверяет итог (сверка с файлом, новые ошибки проверок) и при расхождении " +
                "пишет письмо; чемпионаты, многодневки и рекорды — никогда сами. Идёт там же, где discovery"),
            new("ResultsAutoEnabled", "true", "bool", "admin",
                "Аварийный выключатель results-auto: false — задача не работает при любом ResultsAutoMode"),
            new("ResultsAutoIntervalHours", "1", "int", "admin",
                "Не действует с 12.2026 (уровни :2053). Шаг тика results-auto в часах (минимум 1); за тик одна строка. Перепроверка строки — своя: " +
                "«ещё идёт» через 2 ч, сбой через 3 ч, «протокола нет» через 6 ч, остальное раз в сутки; " +
                "«импорт не удался» — никогда (ждёт тебя)"),
            // П6 (Р-5): сводное письмо results-auto раз в сутки.
            new("ResultsAutoMailEnabled", "true", "bool", "admin",
                "Сводка results-auto письмом раз в сутки (с 08:00 по Израилю), пока ResultsAutoMode не off: что " +
                "затянуто само, что не сошлось, кто ждёт тебя и почему. Нечего сообщать — письма нет. Письма " +
                "«автоимпорт не сошёлся / не удался» идут сразу и от этого ключа не зависят"),
            new("ResultsAutoMailIntervalHours", "20", "int", "admin",
                "Шаг сводки results-auto в часах (20 вместе с окном «с 08:00» дают письмо каждое утро около восьми)"),
            new(ResultsAutoMailRules.RecipientsKey, "", "string", "admin",
                "Кому письма results-auto: адреса через запятую. Пусто — всем активным администраторам"),
            // LogligStampOnImport (loglig-id по имени после импорта) снят 08.12.2026: привязку делает
            // Р132 в шаге игроков по строкам, а он ночью (loglig-rows-night) или в results-auto.
            // loglig-rows-night — прод-расписание (AutoPull:Enabled), пятый проход забора.
            new("LogligRowsNightEnabled", "true", "bool", "admin",
                "Ночью (01–06 по Израилю) записывать игроков loglig по строкам и брать пол с карточек у стартов, " +
                "затянутых за последние 3 суток, где у личных строк игрока ещё нет. Импорт из админки страницы " +
                "дисциплин loglig не обходит — это делает эта задача с прода. Выключено — CLI --stamp-row-players <compID>"),
            new("LogligRowsNightIntervalHours", "20", "int", "admin",
                "Шаг ночной задачи игроков loglig в часах (20 вместе с окном 01–06 — раз за ночь)"),
            // Обход папки Azure (И1, docs/plans/azure-inbox-plan.md): по умолчанию ВЫКЛ (Влад 11.12.2026).
            new(Swimm.Application.Inbox.InboxScanRules.EnabledKey, "false", "bool", "admin",
                "Обход папки Azure (inbox/ISR): в конце захода results-auto и start-list прочитать список файлов " +
                "и записать журнал Sys_InboxFiles — что лежит, что новое, что дубль. Файлы никуда не " +
                "импортируются. Нужны адрес Inbox:BlobAccountUrl и роль чтения на хранилище; выключено — " +
                "в Azure не ходим. Вручную: CLI --inbox-scan [--dry-run]"),
            // Доклейка промежуточных сама после импорта (решение Влада 23.11.2026).
            new(Swimm.Application.Mapping.SplitAutoAttachRules.SettingKey, "true", "bool", "admin",
                "После импорта доклеивать промежуточные с loglig к строкам соревнования (тот же " +
                "сервис, что у кнопки «Промежуточные»: пишет только время этапов, строк не создаёт). " +
                "Идёт в фоне за импортом, по одному соревнованию; запрос на дисциплину (у чемпионата " +
                "~2.5 мин). Выключается, если сайт лежит или пачка большая — тогда кнопкой в шаге 9"),
            // Пол пловца с карточки loglig (Р125) — закрывает «Результаты без пола» без кликов.
            // По умолчанию ВЫКЛ (решение Влада 25.11.2026): включить после независимого ревью
            // расчёта последствий (GenderImpactService); до того — кнопка в /Admin/Health.
            new(Swimm.Application.Mapping.LogligCardGenderRule.SettingKey, "false", "bool", "admin",
                "После импорта results-auto и ночью (loglig-rows-night; импорт из админки этот шаг не делает) " +
                "брать пол с карточки loglig тем пловцам соревнования, у кого он пуст " +
                "(смешанный заплыв не печатает пол в шапке). Только при подтверждённом loglig-id, " +
                "совпавших имени и годе рождения; уже проставленный пол не трогает. Серьёзные случаи " +
                "(изменился бы рекорд, место, медаль, очки, топ; личность не подтверждена заплывом) не пишет — " +
                "они ждут в /Admin/Health, «Пол с loglig ждёт ручной проверки». Идёт в фоне после игроков по " +
                "строкам, запрос на пловца с паузой 1 с, не больше 40 запросов на импорт. " +
                "Выключается, если сайт лежит, — тогда кнопкой «взять пол с карточек loglig» в /Admin/Health"),
            // Игрок loglig у строки (Р122, И-69) — данные для проверки «два игрока на одной карточке».
            new(Swimm.Application.Mapping.LogligRowPlayerRules.SettingKey, "true", "bool", "admin",
                "После импорта results-auto (на проде) записывать каждой личной строке id игрока loglig со " +
                "страницы её дисциплины (совпадение по заплыву, дорожке и времени; неоднозначным не пишет). По " +
                "этим id /Admin/Health находит карточку, в которой слиты два человека, а карточку без " +
                "loglig-id шаг привязывает к игроку её строк, если имя и год совпали (Р132). Импорт из админки " +
                "этот шаг не делает — его старты добирает ночная задача loglig-rows-night (свой ключ " +
                "LogligRowsNightEnabled). Выключается, если сайт лежит, — тогда CLI --stamp-row-players <compID>"),
            // Ночная сверка предложенных loglig-id (docs/loglig-id-plan.md, шаг 6). Джоб читал эти
            // ключи и раньше, но в реестре их не было — из админки было не выключить (§8.2 плана деплоя).
            new("LogligVerifyEnabled", "true", "bool", "admin",
                "Ночная сверка предложенных пользователями loglig-id: true — фоновый джоб раз в " +
                "LogligVerifyIntervalHours сверяет карточки loglig и переводит предложения в Verified / " +
                "Rejected. Джоб работает только там, где включены фоновые джобы (локальная админка, не прод)"),
            new("LogligVerifyIntervalHours", "24", "int", "admin",
                "Интервал ночной сверки loglig-id в часах (минимум 1)"),
            // Проверка источников рекордов по расписанию (records-freshness-plan §4, 16.11.2026).
            new("RecordsCheckEnabled", "true", "bool", "admin",
                "Проверка источников рекордов по расписанию: true — фоновый джоб раз в " +
                "RecordsCheckIntervalHours делает то же, что кнопка «Проверить все источники» на " +
                "/Admin/Import (скачать, построить дифф, записать журнал). Apply НЕ делает. Работает " +
                "только там, где включены фоновые расписания (ProdAdmin)"),
            new("RecordsCheckIntervalHours", "24", "int", "admin",
                "Интервал проверки источников рекордов в часах (минимум 1)"),
            // Проба ожидающих стран хвостом records-check (решение Влада 11.12.2026).
            new(RecordsWaitingProbeRule.SettingKey, "true", "bool", "admin",
                "Проба ожидающих национальных рекордов: true — прогон records-check по расписанию в конце " +
                "заходит в World Aquatics за странами, чей национальный рекорд медленнее мирового своего же " +
                "пловца (шесть запросов на страну), и смотрит, обновил ли источник эти строки. Ничего не " +
                "применяет; итог — строка «Ждём национальные / можно брать» на дашборде. Не идёт, когда " +
                "ожидающих нет или прогон стран уже запущен"),
            // Автозапуск прогона всех стран по пробе (просьба Влада 17.12.2026).
            new(RecordsWaitingAutoRun.SettingKey, "true", "bool", "admin",
                "Автозапуск прогона всех стран: true — когда проба ожидающих находит обновлённую строку, " +
                "которой не было в прошлой пробе, ProdAdmin (пока открыт) сам ставит «Прогнать все страны» " +
                "(около полутора часов). Только скачивает и строит дифф; Apply — руками на /Admin/Import. " +
                "Одна и та же находка прогон повторно не запускает"),
            // Автосклейка надёжных двойников по неявкам стартового протокола (решение Влада 25.11.2026).
            new(Swimm.Application.Abstractions.NoShowTwinMergeRules.SettingKey, "true", "bool", "admin",
                "После импорта и сшивки стартового протокола склеивать «двойника» неявки: в заплыве и " +
                "дорожке заявки плыл тот же пловец под второй карточкой. Только если год совпал, имя то же " +
                "или одно полнее другого (опечатка — человеку), клуб тот же и loglig-id ровно у одной " +
                "карточки (она и остаётся). Аудит swimmer.auto-merge-noshow-twin; остальное — в Health, " +
                "«Заявки без результата»"),
            // Склейка дублей по игроку loglig (Р137, просьба Влада 09.12.2026).
            new(RowPlayerTwinRule.SettingKey, "true", "bool", "admin",
                "В конце шага игроков loglig по строкам склеивать дубль пловца: карточку без loglig-id, у строк " +
                "которой тот же игрок loglig, что подтверждённый (Verified) loglig-id другой карточки, — опечатка " +
                "в имени завела новую. Только если год совпал, пол не расходится и в именах есть общее слово; " +
                "общий заплыв — нет. Остаётся старая карточка. Аудит swimmer.auto-merge-row-player-twin; догон — " +
                "CLI --merge-row-player-twins"),
            // Сверка смены клуба пловца с loglig (Р98, §6 swimmer-club-change-plan, 18.11.2026).
            new("SwimmerClubCheckEnabled", "true", "bool", "admin",
                "Сверка кандидатов на смену клуба пловца с карточкой loglig: true — фоновый джоб " +
                "раз в SwimmerClubCheckIntervalHours (и сразу после импорта — только новых) открывает " +
                "карточки loglig (~1 в секунду, ответ кэшируется на сутки) и применяет смену, только " +
                "если loglig показывает новый клуб. Без джоба кандидаты ждут вечно. Работает только " +
                "там, где включены фоновые расписания (ProdAdmin)"),
            new("SwimmerClubCheckIntervalHours", "24", "int", "admin",
                "Интервал сверки смены клуба с loglig в часах (минимум 1)"),
            // Документы внешних источников (задача source-docs, data-sources-plan §5, 20.12.2026).
            new(JobNames.SourceDocsEnabledKey, "false", "bool", "admin",
                "Забор документов внешних источников (первый — архив swim4you.ru): true — фоновый джоб раз в " +
                "SourceDocsIntervalHours читает список соревнований источника в Sys_SourceCompetitions / " +
                "Sys_SourceDocuments и качает итоговые протоколы (PDF) в папку Azure (контейнер inbox, RUS/…). " +
                "Нужна роль Storage Blob Data Contributor на хранилище. Идёт на проде (SourceDocsOnProd:Enabled " +
                "в appsettings.Production.json), иначе — в ProdAdmin"),
            new(JobNames.SourceCalendarEnabledKey, "true", "bool", "admin",
                "Календарь swim4you: true — фоновый джоб раз в SourceCalendarIntervalHours читает swim4you.ru/events " +
                "(один запрос) и заносит новые старты и переносы дат в Sys_SourceCompetitions. Файлы не качает — это " +
                "SourceDocsEnabled. Пауза между запросами к источнику у них общая. Идёт там же, где документы"),
            new(JobNames.SourceCalendarIntervalKey, "24", "int", "admin",
                "Шаг календаря swim4you в часах (минимум 1)"),
            new(JobNames.SourceDocsIntervalKey, "24", "int", "admin",
                "Шаг забора документов источников в часах (минимум 1): как часто читается список источника"),
            new(Swimm.Application.Sources.SourceDocRules.CompetitionGapKey, "24", "int", "admin",
                "Документы источников: за файлами ОДНОГО соревнования ходим не чаще раза в столько часов " +
                "(1–8760). По этому же сроку повторяется неудачное скачивание"),
            new(Swimm.Application.Sources.SourceDocRules.PerRunKey, "5", "int", "admin",
                "Документы источников: сколько файлов скачать за один прогон (1–100). Остальные ждут следующего"),
            new(Swimm.Application.Sources.SourceDocRules.RequestGapKey, "3000", "int", "admin",
                "Документы источников: пауза перед каждым скачиванием, мс (500–60000)"),
            new(Swimm.Application.Sources.SourceDocRules.FilterKey, Swimm.Application.Sources.SourceDocRules.DefaultFilter, "string", "admin",
                "Документы источников: какие соревнования брать — части адреса события через запятую " +
                "(mad-wave-challenge,mad-wave-classic), * — все. Остальные в журнал не попадают"),
            new(Swimm.Application.Sources.SourceDocRules.CalendarFilterKey, Swimm.Application.Sources.SourceDocRules.DefaultCalendarFilter, "string", "admin",
                "Документы источников: какие БУДУЩИЕ старты брать из календаря источника — части адреса события " +
                "через запятую, * — все. Календарь читает задача «Календарь swim4you»; страница старта — сразу, раз в неделю, " +
                "за 3 дня, за 1 день и утром дня старта. Историю серии не качает (её отбирает SourceDocsFilter)"),
            new(Swimm.Application.Sources.SourceDocRules.ImportFilterKey, Swimm.Application.Sources.SourceDocRules.DefaultImportFilter, "string", "admin",
                "Документы источников: у каких соревнований протокол ВНОСИТЬ в базу (части адреса через запятую, " +
                "* — все). У остальных протокол только скачивается. Действует при SourceDocsImportEnabled"),
            new(Swimm.Application.Sources.SourceDocRules.ImportEnabledKey, "false", "bool", "admin",
                "Документы источников: true — после скачивания задача сама ВНОСИТ итоговые протоколы в базу " +
                "(читает PDF со склада, разбирает, импортирует как соревнование страны источника). Пишет в ту базу, " +
                "где идёт задача: на проде и в ProdAdmin это прод. Протокол, разобранный не чисто, не вносится и помечается " +
                "«не внесён» с причиной; сам повторно не пробуется"),
            new(Swimm.Application.Sources.SourceDocRules.ImportPerRunKey, "1", "int", "admin",
                "Документы источников: сколько протоколов внести за один прогон (1–20). Остальные ждут следующего. " +
                "На запросы к источнику (swim4you, Яндекс) не влияет: внос читает файлы со склада Azure"),
            new(Swimm.Application.Sources.SourceDocRules.EventDocsPerRunKey, "10", "int", "admin",
                "Документы источников: сколько запросов за документами СО СТРАНИЦЫ соревнования (регламент, " +
                "положение, заявочный протокол) сделать за один прогон (0–60; 0 — не ходить). Считаются и " +
                "страницы событий, и файлы; остальное ждёт следующего прогона. Файлы ложатся в подпапку docs " +
                "папки соревнования"),
            new(Swimm.Application.Sources.SourceDocRules.EventDocsGapKey, "60000", "int", "admin",
                "Документы источников: пауза перед КАЖДЫМ запросом за документами события (страница или " +
                "файл) и перед календарём, мс (1000–600000). По умолчанию минута. Прогон длится «запросов × пауза»"),
            new(Swimm.Application.Sources.SourceDocRules.EventDocKindsKey,
                Swimm.Application.Sources.SourceDocRules.DefaultEventDocKinds, "string", "admin",
                "Документы источников: какие документы страницы события качать, через запятую: regulations " +
                "(регламент), statute (положение), entry-list (заявочный протокол), timing (тайминг дня), " +
                "event-other (прочее: тренировки, документы на присвоение). Остальные только в журнале"),
            new(Swimm.Application.Inbox.InboxTaskRules.FirstTasksKey, "", "string", "admin",
                "«Что качать»: какие задания поднять на первое место, id через запятую (grid16015, comp16923.RESULTS). " +
                "Разово: задание выполнено — из списка уходит, порядок остальных не меняется. Пусто — обычный порядок"),
            new(Swimm.Application.Mapping.EveningProgrammeRules.SettingKey, "", "string", "livesite",
                "Вечерняя программа для дней, где финалов ещё нет в стартовом листе. Дни через «|», заплывы через «;»: " +
                "16923/2026-12-24: 813 - 50 breaststroke female; 814 17:07 50 breaststroke male; 821 18:58 4X100 freestyle female. " +
                "Время по Израилю, «-» — неизвестно. Дня нет — список сам выводится из утренних предварительных, без времени и эстафет"),
            // Проба темпа loglig.com:2053 (задача loglig-2053-probe, 16.12.2026) — прод-расписание (AutoPull:Enabled).
            new(JobNames.Loglig2053ProbeEnabledKey, "false", "bool", "admin",
                "Проба темпа loglig.com:2053: раз в Loglig2053ProbeIntervalHours ОДИН запрос к корню :2053 и запись исхода " +
                "(200 / 429 с Retry-After / «закрыто до» / сбой, сколько запросов процесс сделал с прошлого 429) — история " +
                "на /Admin/Jobs и раздел «Проба :2053» карточки loglig дашборда. Идёт мимо Loglig2053JobsEnabled/" +
                "Loglig2053ManualEnabled и дневного потолка (считается отдельным видом rate-probe), но в «закрыт до» " +
                "запрос не шлёт. Работает там, где идёт забор (прод, AutoPull:Enabled)"),
            new(JobNames.Loglig2053ProbeIntervalKey, "3", "int", "admin",
                "Шаг пробы темпа loglig.com:2053 в часах (минимум 1)"),
            new(Loglig2053ProbeUserAgent.SettingKey, Loglig2053ProbeUserAgent.Neutral, "string", "admin",
                "User-Agent запроса пробы темпа :2053 — только из списка: neutral (умолчание, нейтральный робот-UA «" +
                Loglig2053ProbeUserAgent.NeutralValue + "») или none (заголовка нет, как у всех наших запросов к loglig). " +
                "Сравнить, режет ли loglig запросы без User-Agent жёстче (гипотеза 16.12.2026): сперва neutral, потом none. " +
                "Выдавать себя за браузер — не делаем, такого значения нет"),
            new(Loglig2053ProbeSettings.SeriesEnabledKey, "false", "bool", "admin",
                "Серия пробы :2053: в следующий срок вместо одного запроса — подряд до первого 429 или " +
                Loglig2053ProbeSettings.SeriesMaxKey + ". Разовая: после серии выключается сама. При «закрыт до» не начинается; " +
                "после 429 запросов нет до срока"),
            new(Loglig2053ProbeSettings.SeriesMaxKey, Loglig2053ProbeSettings.DefaultSeriesMax.ToString(), "int", "admin",
                "Потолок серии пробы :2053 — запросов (1..300)"),
            new(Loglig2053ProbeSettings.SeriesGapKey, Loglig2053ProbeSettings.DefaultSeriesGapSeconds.ToString(), "int", "admin",
                "Пауза между запросами серии пробы :2053, секунд (0..600). Настоящая — не меньше общей паузы " +
                OutboundPaceRules.GapKey + ": её обработчик очереди держит сам"),
            new("DebugDetails", "false", "bool", "both",
                "Общий тумблер отладочных подробностей на витринах. Пока выключен, ни одна " +
                "опция из Sys_DebugOptions не действует — одним движением гасится всё. " +
                "Сами опции — секция «Debug details» ниже на этой странице"),
            new("RecordAgeAxis", "calendar", "string", "both",
                "Ось возраста ДЛЯ СВЕРКИ С РЕКОРДАМИ: calendar — по году заплыва, как ведёт " +
                "справочник федерация (год заплыва минус год рождения); season — по году " +
                "окончания сезона, как считаем возраст у себя. Оси расходятся только с " +
                "сентября по декабрь. Возраст на страницах (ростер, зачёт, категории) " +
                "настройка НЕ трогает — он всегда сезонный (docs/data-integrity.md §13)"),
            // Точность сброса кэша (docs/plans/cache-row-precision-plan.md §2.5, §4-6).
            new(CacheSettings.RowPrecision, CacheSettings.DefaultRowPrecision ? "true" : "false", "bool", "livesite",
                "Кэш: сужение до строк (по умолчанию вкл.). true — страница одной группы или клуба " +
                "зависит от своих строк и падает только от их правки; false — от всей таблицы, как " +
                "раньше. Аварийный рычаг: всплыл недосброс (подозрения сверки на /Admin/Cache) — выключить"),
            new(CacheSettings.ColumnPrecision, CacheSettings.DefaultColumnPrecision ? "true" : "false", "bool", "livesite",
                "Кэш: точность по служебным колонкам — loglig-привязка пловца, штамп проверки качества, " +
                "объединённые места, отметки «обновлено» (по умолчанию вкл.). true — правка только таких " +
                "колонок роняет лишь записи, которые их читают (season-best и витрины loglig-правка больше не " +
                "роняет); false — всю таблицу, как обычная правка. Аварийный рычаг, как и сужение до строк"),
            new(CacheSettings.HitVerifyPercent, CacheSettings.DefaultHitVerifyPercent(development).ToString(), "int", "livesite",
                "Кэш: сверка на попадании, % (0–100). Попадание в запись, суженную до строк (или читавшую " +
                "служебные колонки, пока включена точность по ним), с этой вероятностью строится заново " +
                "мимо кэша и сравнивается; расхождение — «подозрение на недосброс» в журнале /Admin/Cache " +
                "и сброс записи. В Development 20, на проде 0"),
        };

        foreach (var s in defaults)
            _settings.TryAdd(s.Key, s);
    }

    public IReadOnlyList<AdminSetting> GetAll()
    {
        EnsureLoaded();
        return _settings.Values.OrderBy(s => s.Scope).ThenBy(s => s.Key).ToList();
    }

    public AdminSetting? Get(string key)
    {
        EnsureLoaded();
        return _settings.GetValueOrDefault(key);
    }

    public T GetValue<T>(string key, T fallback)
    {
        EnsureLoaded();
        if (!_settings.TryGetValue(key, out var setting))
            return fallback;

        try
        {
            return (T)Convert.ChangeType(setting.Value, typeof(T));
        }
        catch
        {
            return fallback;
        }
    }

    public bool Update(string key, string newValue)
    {
        EnsureLoaded();
        if (!_settings.TryGetValue(key, out var existing))
            return false;

        if (!IsValid(existing, newValue))
            return false;

        // Сначала база, потом память: не записалось — значит, не изменилось нигде, и другой
        // процесс (прод при правке из ProdAdmin) не разойдётся с этим.
        if (_store is not null)
        {
            try { _store.Save(key, newValue); }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Настройка {Key} не записана в БД — значение не изменено.", key);
                return false;
            }
        }

        Apply(key, newValue);
        return true;
    }

    /// <summary>
    /// Перечитать изменённые значения из БД (мост кэша, страховка раз в 5 минут). Ключа в базе
    /// нет — возвращается дефолт: удалённая строка значит «вернуть как было».
    /// </summary>
    public void Reload()
    {
        if (_store is null) return;
        var stored = _store.LoadAll();
        foreach (var (key, def) in _defaults)
        {
            var value = def.Value;
            if (stored.TryGetValue(key, out var v))
            {
                if (IsValid(def, v)) value = v;
                else _logger?.LogWarning("Настройка {Key}: в БД недопустимое значение «{Value}» — действует дефолт.", key, v);
            }
            Apply(key, value);
        }
        _loaded = true;
    }

    /// <summary>
    /// Ленивая первая загрузка: на первом обращении, а не в конструкторе, — синглтон собирается и
    /// там, где базы нет (или она ещё лежит). Не загрузилось — работаем на дефолтах и пробуем снова
    /// через <see cref="LoadRetry"/>.
    /// </summary>
    private void EnsureLoaded()
    {
        if (_loaded || _store is null || DateTime.UtcNow < _retryAfterUtc) return;
        lock (_loadGate)
        {
            // Повторный вход тем же потоком: загрузка ходит в БД через EF, а EF может спросить
            // настройку (точность сброса кэша) — отвечаем дефолтом, а не рекурсией.
            if (_loaded || _loading) return;
            _loading = true;
            try { Reload(); }
            catch (Exception ex)
            {
                _retryAfterUtc = DateTime.UtcNow + LoadRetry;
                _logger?.LogWarning(ex, "Настройки не загрузились из БД — пока действуют дефолты, повтор через {Seconds} с.",
                    (int)LoadRetry.TotalSeconds);
            }
            finally { _loading = false; }
        }
    }

    private void Apply(string key, string value)
    {
        if (!_settings.TryGetValue(key, out var existing) || existing.Value == value) return;
        _settings[key] = existing with { Value = value };

        if (key is "SchemaCacheTTL" or "ForceRefresh" or "ShowSystemTables" or "DefaultSchema")
            _cache.Remove("DbSchema");
    }

    /// <summary>Тип и допустимые значения — одни правила для правки из админки и для загрузки из БД.</summary>
    private static bool IsValid(AdminSetting existing, string newValue)
    {
        var key = existing.Key;
        if (!ValidateType(existing.DataType, newValue))
            return false;

        // Перечислимые настройки: опечатка здесь молча сломала бы клиент — валидируем явно.
        if (key == "ResultsLoadMode" && newValue is not ("full" or "paged" or "client"))
            return false;
        if (key == "HubGroupCreationPolicy" && newValue is not ("admin" or "coach" or "any"))
            return false;
        if (key == "HubGroupVisibility" && newValue is not ("public" or "private" or "perGroup"))
            return false;
        if (key == "RecordAgeAxis" && newValue is not ("calendar" or "season"))
            return false;
        if (key is "HubGroupMaxPerUser" or "HubGroupMaxPerCoach"
            && int.Parse(newValue) is < 0 or > HubGroupCreationRules.MaxLimit)
            return false;
        if (key is FavoritesRules.MaxSwimmersKey or FavoritesRules.MaxClubsKey
            && !FavoritesRules.IsValidLimit(int.Parse(newValue)))
            return false;
        if (HubGroupQuotaRules.LimitKeys.Contains(key)
            && !HubGroupQuotaRules.IsValidLimit(int.Parse(newValue)))
            return false;
        if (key.StartsWith("StartList", StringComparison.Ordinal) && StartListSweepOptions.Keys.Any(k => k.Key == key)
            && !StartListSweepOptions.IsValid(key, int.Parse(newValue)))
            return false;
        if ((StartListSweepOptions.IsSlotKey(key) || key == ResultsAutoLevelRules.SlotsKey)
            && !LocalHourSlots.IsValid(newValue))
            return false;
        if (key == Swimm.Application.Sources.SourceDocRules.CompetitionGapKey
            && !Swimm.Application.Sources.SourceDocRules.IsValidCompetitionGap(int.Parse(newValue)))
            return false;
        if (key == Swimm.Application.Sources.SourceDocRules.PerRunKey
            && !Swimm.Application.Sources.SourceDocRules.IsValidPerRun(int.Parse(newValue)))
            return false;
        if (key == Swimm.Application.Sources.SourceDocRules.ImportPerRunKey
            && !Swimm.Application.Sources.SourceDocRules.IsValidImportPerRun(int.Parse(newValue)))
            return false;
        if (key == Swimm.Application.Sources.SourceDocRules.EventDocsPerRunKey
            && !Swimm.Application.Sources.SourceDocRules.IsValidEventDocsPerRun(int.Parse(newValue)))
            return false;
        if (key == Swimm.Application.Sources.SourceDocRules.EventDocsGapKey
            && !Swimm.Application.Sources.SourceDocRules.IsValidEventDocsGap(int.Parse(newValue)))
            return false;
        if (key == Swimm.Application.Sources.SourceDocRules.EventDocKindsKey
            && !Swimm.Application.Sources.SourceDocRules.IsValidEventDocKinds(newValue))
            return false;
        if (key == Swimm.Application.Sources.SourceDocRules.RequestGapKey
            && !Swimm.Application.Sources.SourceDocRules.IsValidRequestGap(int.Parse(newValue)))
            return false;
        if (key is Swimm.Application.Sources.SourceDocRules.FilterKey or Swimm.Application.Sources.SourceDocRules.CalendarFilterKey
                or Swimm.Application.Sources.SourceDocRules.ImportFilterKey
            && !Swimm.Application.Sources.SourceDocRules.IsValidFilter(newValue))
            return false;
        if (key == Swimm.Application.Inbox.InboxTaskRules.FirstTasksKey
            && !Swimm.Application.Inbox.InboxTaskRules.IsValidFirstTasks(newValue))
            return false;
        if (key == Swimm.Application.Mapping.EveningProgrammeRules.SettingKey
            && !Swimm.Application.Mapping.EveningProgrammeRules.IsValid(newValue))
            return false;
        if (key == LogligLevels.SettingKey && !LogligLevels.IsValid(newValue))
            return false;
        if (key == Loglig2053ProbeUserAgent.SettingKey && !Loglig2053ProbeUserAgent.IsValid(newValue))
            return false;
        if (key == Loglig2053ProbeSettings.SeriesMaxKey && !Loglig2053ProbeSettings.IsValidSeriesMax(int.Parse(newValue)))
            return false;
        if (key == Loglig2053ProbeSettings.SeriesGapKey && !Loglig2053ProbeSettings.IsValidSeriesGap(int.Parse(newValue)))
            return false;
        if (key == ResultsAutoLevelRules.RowsPerSlotKey && !ResultsAutoLevelRules.IsValidRowsPerSlot(int.Parse(newValue)))
            return false;
        if (key == OutboundPaceRules.GapKey && !OutboundPaceRules.IsValidGap(int.Parse(newValue)))
            return false;
        if (key == ReadApiIpQuotaRules.SettingKey && !ReadApiIpQuotaRules.IsValidSetting(newValue))
            return false;
        if (key is ReadApiRules.DiversitySwimmersKey or ReadApiRules.DiversityCompetitionsKey
                or ReadApiRules.BotStage1Key or ReadApiRules.BotStage2Key or ReadApiRules.BotStage3Key
                or ReadApiRules.BotDiversityKey or ReadApiRules.PagePacePerMinuteKey
            && int.Parse(newValue) is < 1 or > 100_000)
            return false;
        if (key is ReadApiRules.BotConcurrentPerClientKey or ReadApiRules.BotConcurrentTotalKey
                or ReadApiRules.ClubOverviewConcurrentKey
            && int.Parse(newValue) is < 1 or > 1000)
            return false;
        if (key == ReadApiRules.BotConcurrentWaitKey
            && int.Parse(newValue) is < 1 or > ReadApiRules.BotConcurrentMaxWaitSeconds)
            return false;
        if (key == OutboundPaceRules.BlockPauseKey && !OutboundPaceRules.IsValidBlockPause(int.Parse(newValue)))
            return false;
        if (key == Loglig2053Table.SettingKey && !Loglig2053Table.IsValid(newValue))
            return false;
        if (Loglig2053BudgetRules.IsCapKey(key) && !Loglig2053BudgetRules.IsValidCap(int.Parse(newValue)))
            return false;
        if (key == CacheSettings.HitVerifyPercent && int.Parse(newValue) is < 0 or > 100)
            return false;
        if (key == MediaReportRules.HideThresholdKey
            && int.Parse(newValue) is < MediaReportRules.MinHideThreshold or > MediaReportRules.MaxHideThreshold)
            return false;

        return true;
    }

    private static bool ValidateType(string dataType, string value) => dataType switch
    {
        "bool" => bool.TryParse(value, out _),
        "int" => int.TryParse(value, out _),
        "string" => true,
        _ => true
    };
}
