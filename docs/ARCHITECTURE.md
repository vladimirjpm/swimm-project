# Архитектура Swimm — целевое состояние

Документ для людей и AI-агентов: как устроена система сейчас, куда она движется и через какие
швы (интерфейсы) проходят все будущие изменения. План работ по фазам — в [ROADMAP.md](ROADMAP.md).
Операционные инструкции (build/run/migrate) — в корневом [CLAUDE.md](../CLAUDE.md).

---

## 1. Общая картина

```
                    ┌─────────────────────── источники данных ───────────────────────┐
                    │  PDF-протоколы (isr.org.il)   сайт isr.org.il/competitions.asp  │
                    │  JSON-файлы (легаси)          будущие федерации/форматы         │
                    └────────────┬─────────────────────────┬─────────────────────────┘
                                 │ IResultSourceProvider   │ ICompetitionDiscoveryProvider
                                 ▼                         ▼
   ┌──────────────────────────── Swimm.API (один деплой) ────────────────────────────┐
   │                                                                                 │
   │  Swimm.Parsing (class lib) ──► IImportService ──► PostgreSQL                    │
   │       парсеры PDF/HTML            импорт+превью      два DbContext:             │
   │                                                      SwimmDbContext (rw/owner)  │
   │  Admin (Razor Pages) ────────► Application ◄──────── SwimmReadDbContext (ro)    │
   │       CRUD, импорт, превью        интерфейсы                                    │
   │                                                                                 │
   │  REST API (/api/*) ◄── ICacheService (memory → Redis) + HTTP-кэш (ETag/OutputCache)
   └────────────────────────────────────▲────────────────────────────────────────────┘
                                        │ fetch /api/*, /auth/*
                          React SPA (client/) — Vite, Redux Toolkit, Tailwind v4
```

Принципиальные решения (зафиксированы, не пересматривать без причины):

- **Один деплой-процесс.** Админка живёт в том же ASP.NET-приложении, что и API; изоляция —
  через least-privilege роли Postgres (`swimm` owner / `swimm_rw` / `swimm_ro`), а не через
  разделение процессов. Swimm.Parser как отдельный веб-сервис **упраздняется** — логика
  парсинга переезжает в class library `Swimm.Parsing`, вызываемую из API (решение 2026-07-09).
- **Источники данных — за абстракциями.** Всё, что добывает данные извне (PDF, HTML-скрейпинг,
  JSON), реализует провайдер-интерфейсы (см. §4). Смена/добавление источника = новый класс +
  регистрация в DI, ноль изменений в импорте и админке.
- **Медиа пользователей — только внешние ссылки** (YouTube/Vimeo/URL картинки). Бинарники не
  хостим, `IMediaStorage` не нужен (решение 2026-07-09).
- **Коды стран — alpha-3 World Aquatics (`ISR`, `GER`, `NED`…) везде в данных**: БД
  (`Countries.CountryCode`, `Competition.Country`, `Record.RegionCode`/`HolderCountry`,
  `NormativeStandard.Country`), импорт результатов и рекордов, API. Импорт рекордов с
  api.worldaquatics.com отдаёт именно эти коды — храним как есть, без конвертации.
  ISO alpha-2 (`il`, `de`…) существует **только для отрисовки флагов** (flagcdn понимает
  только alpha-2): единственная точка конвертации — таблица `ALPHA3_TO_ALPHA2` в
  `client/src/projects/components/mix/flag-icon/flag-icon.tsx`. Не менять данные на alpha-2
  и не резать alpha-3 до двух букв (`ISR`.slice(0,2) = `is` = флаг Исландии) — новые
  потребители флагов обязаны идти через `UI_FlagEmoji` (решение 2026-07-13).
- **Хостинг пока не выбран** — ничего деплой-специфичного в коде; всё внешнее (кэш, почта)
  за интерфейсами с локальными реализациями по умолчанию.

## 2. Слои сервера (Clean Architecture — уже соблюдается, поддерживать)

| Проект | Роль | Правило зависимостей |
|---|---|---|
| `Swimm.Domain` | Сущности, ноль зависимостей | ни от кого |
| `Swimm.Application` | Интерфейсы (`Abstractions/`), DTO, маппинги | только Domain |
| `Swimm.Infrastructure` | EF Core, репозитории, реализации сервисов | Application + Domain |
| `Swimm.Parsing` *(новый, из Swimm.Parser)* | Парсеры PDF/HTML, чистые функции «байты → DTO» | Application (DTO) + Domain |
| `Swimm.API` | Контроллеры, Razor-админка, DI-композиция, auth | все выше, инжектит только интерфейсы Application |
| `Swimm.Tests` | xUnit | что тестирует |

Контроллеры и Razor-страницы **никогда** не берут `Swimm.Infrastructure`-типы напрямую —
только интерфейсы из `Swimm.Application.Abstractions`. Новая возможность = интерфейс в
Application → реализация в Infrastructure → регистрация в `DependencyInjection.cs`.

## 3. Данные и БД

- **Два DbContext** (не забывать `--context SwimmDbContext` в EF-командах):
  `SwimmReadDbContext` (роль `swimm_ro`, NoTracking) — только публичное чтение через
  `ResultRepository` и будущий `RecordRepository`; `SwimmDbContext` (роль `swimm_rw`) — всё,
  что пишет или трогает `Sys_*`.
- **Новая публичная таблица ⇒ обязательный грант** `swimm_ro` в **двух** местах:
  `server/db/02-grants.sql` (единственный список) и в самой миграции, обёрнутый в проверку
  существования роли (fail-closed: забыл грант — публичный путь падает, это намеренно).
- **Рекорды живут в БД** (таблицы `Records`/`NormativeStandards`, фаза 2). Модель `Records` —
  три независимые оси, расширяемые на любые страны/континенты/категории без изменения схемы:
  территория (`RegionType` world/continent/country + `RegionCode` ''/EU/ISR/…) → категория
  (`Category` open/age/junior/masters + `AgeKey`) → дисциплина (Gender/PoolType/Style/Distance).
  Страна держателя (`HolderCountry`) ≠ территория рекорда. API и кэш режутся по регионам:
  `GET /api/records?region=…&category=…`, ключ кэша `records:{region}:{category}`.
  `NormativeStandards`: kind (regular/masters) + `Country` — система нормативов (сейчас RUS),
  другие системы лягут рядом. Легаси `client/public/data/normative*.js` удаляются на 2.7.
- **Признак сущности ХРАНИТСЯ, а не выводится из названия при показе.** Дисциплина
  соревнования (`Competition.Discipline`, `Sys_DiscoveredCompetitions.Discipline`) —
  свежий пример: догадка по имени срабатывает ОДИН раз (импорт/автозабор), дальше выборки
  фильтруются по колонке. Иначе правило распознавания расползается по вьюхам, новая
  дисциплина требует ещё одной подстроки в разметке, а промах распознавания нельзя
  поправить на одной строке (в админке для этого стоит селект, и повторный забор его не
  затирает). Родня этого правила — перф-урок «фильтр по `.Name` через JOIN убивает индексы,
  резолвить в `Id`»: **имя не идентификатор и не признак**.
- **Материализованный агрегат пересчитывается в ТОЙ ЖЕ операции, что меняет его вход.**
  Материализованы: клубный зачёт (`ClubCompetitionStandings` ← `IClubStandingService`),
  объединённые места (`Results.CombinedPlace` ← `ICompetitionRecalculationService`),
  находки реестра (`Sys_DataCheckFindings` ← прогон). Привязали правило очков, склеили
  клуб, перенесли результаты — сразу зовите пересчёт: без него операция выглядит удачной,
  а цифры на витринах остаются старыми (2026-08-10: привязка правила из находки Health без
  `RebuildForCompetitionAsync` «чинила» находку, не меняя Top Clubs).
- **Масштаб «миллионы результатов»:** ключевые индексы по `(CompetitionId)`,
  `(SwimmerId)`, `(StyleId, Distance, Gender, PoolType)`; пагинация — только keyset или
  LIMIT/OFFSET с потолком pageSize=500 (уже есть); никаких `SELECT *` без фильтра.

## 4. Швы (интерфейсы) — через них проходят все будущие изменения

| Интерфейс | Сейчас | Потом |
|---|---|---|
| `ICacheService` | `MemoryCacheService`: токен на МЕТКУ; метки таблиц запись получает сама (К3), сохранение через EF сбрасывает их само после коммита (К4); общий сброс — импорт и настройки ([cache-tags-plan.md](plans/cache-tags-plan.md)) | `RedisCacheService` при горизонтальном масштабировании (версии меток в Redis) — только замена регистрации, если соблюдены правила §5 |
| `IResultSourceProvider` *(новый)* | `PdfResultSourceProvider` (обёртка над парсерами IsrOrg) | `IsrOrgWebSourceProvider` — скрейпинг isr.org.il; другие федерации |
| `ICompetitionDiscoveryProvider` *(новый)* | — | обнаружение новых соревнований на isr.org.il/competitions.asp → «входящие» в админке |
| `IRecordSourceProvider` *(новый)* | импорт из существующих JS/JSON + парсеры `IsrOrgAgeRecords`/`IsrOrgMastersRecords`/`WorldRecords` | автообновление рекордов из веба |
| `IImportService` | `JsonImportService` | принимает `ParsedCompetition` DTO от любого провайдера, а не только JSON-файл |
| `IEmailSender` | `LoggingEmailSender` (dev) | SMTP/Resend в проде |
| `IDataCheck` *(новый, фаза Д3)* | проверки данных живут россыпью: `DataQualityService`, `SuspectResultDetector`, `SwimmerDedupService`, `RecordQualityService` | единый реестр проверок с severity, историей и одной страницей `/Admin/Health`; существующие сервисы — адаптеры. См. [data-integrity.md](data-integrity.md) |

Контракт всех провайдеров: возвращают **общий DTO** (`ParsedCompetition` / `ParsedRecordSet`
в Application), никогда не пишут в БД сами. Пишет только `IImportService` — единая точка
валидации, дедупликации и инвалидации кэша.

## 5. Кэширование (три уровня, от дешёвого к дорогому)

1. **HTTP-уровень** — `OutputCache`/ETag на публичных GET (`/api/results`, `/api/records`,
   `/api/competitions`, `/api/categories`, `/api/club-points`). Результаты завершённого
   соревнования **иммутабельны** — им длинный TTL + ETag; список соревнований — короткий TTL.
   ⚠ Страницы, которые правят из их же таба Admin (группа, клуб), — `no-cache` + ETag, а не
   `max-age`: серверный сброс до кэша браузера не дотягивается, и с `max-age=60` правка минуту
   не была видна (11.09.2026).
2. **Приложение** — `ICacheService` для собранных ответов репозиториев. Ключ =
   нормализованный фильтр. Метки таблиц запись получает САМА (К3): SQL, выполненный при её
   сборке, отмечает таблицы (`CacheDependencyInterceptor`), вложенные записи передают свои.
   Сброс — тоже сам, по меткам (К4): `CacheInvalidationInterceptor` после `SaveChanges`
   сбрасывает метки изменённых таблиц (и таблиц каскада удаления), в транзакции — на коммите.
   Массовая запись мимо EF сбрасывает свою таблицу явно (`db.InvalidateTableCacheAsync<T>()`); весь кэш
   сбрасывают только импорт, смена настроек (они в памяти) и кнопка на `/Admin/Cache` — план
   [cache-tags-plan.md](plans/cache-tags-plan.md). Записывать в кэш — только `GetOrCreateAsync`.
   Точность до строки (К4б): сохранение сбрасывает и метки строк корней (`row:HubGroups:24`), а
   страница одной группы или клуба читает свои строки в блоке `db.CacheRows<TRoot>(id, …)` и
   падает только от их правки; выключатель `CacheRowPrecision` (по умолчанию вкл.). Служебные
   колонки (К4б.6, реестр `CacheServiceColumns`: loglig-привязка, штамп проверки качества,
   объединённые места, «обновлено») — правка только их сбрасывает `col:T.C`, а не `table:T`, и
   падают лишь записи, назвавшие колонку в SQL; выключатель `CacheColumnPrecision` (по умолчанию
   вкл.) — [cache-row-precision-plan.md](plans/cache-row-precision-plan.md).
3. **БД** — индексы + `SwimmReadDbContext` NoTracking. Только этот уровень платит за промах.

**Правила, готовые к Redis (соблюдать уже сейчас, до переезда):** всё — только через
`ICacheService` (никаких `static`-словарей и прямого `IMemoryCache`: второй экземпляр о них не
узнает); в кэш — только DTO/record, переживающие JSON-круг (не сущности EF, не кортежи — System.Text.Json
пишет `ValueTuple` как `{}`); значение из кэша не мутировать (в памяти правка видна всем, в
Redis — нет); сброс — по метке, не перебором ключей. Правило «что можно в кэш» — код (`CacheValueRules`):
проверяется при каждой записи и тестом по всем вызовам кэша. У записи — метки данных
(`table:`/`row:`/`anyrow:`/`col:`) или объявление `CacheTags.NotFromDb`: запись без них — ошибка
(сторож К5 в `MemoryCacheService`, в Development — исключение); прямой `IMemoryCache` — только из
закрытого списка `DirectMemoryCacheTests`. Подробности — [cache-tags-plan.md §4](plans/cache-tags-plan.md).

Правило: авторизованные и персональные данные (`/auth/*`, favorites, user media) —
**никогда** не кэшируются на уровнях 1–2.

Правило: кэш хранит только **полный** ответ. Всё, что зависит от зрителя-«вора» (ступень 2 защиты от
выкачки — ответ без наших выводов, реестр `DerivedFieldRules`), делается ПОСЛЕ кэша над копией
(`ReadApiStripFilter`) и уходит с `private, no-store` без `ETag` — иначе урезанное получили бы все
([api-scrape-protection-plan.md](plans/api-scrape-protection-plan.md), З3б).

## 6. Клиент

- SPA-роутера нет; экраны — через Redux (`store.ts`, единый `rootSlice`), а «страницы» это
  **отдельные html в корне `client/`** (multi-page Vite, `rollupOptions.input`): `home`,
  `results_main`, `competitions`, `groups`, `swimmer`, `club`, `media`, `season-best`, `about`.
- **Наружу — чистые URL, не `.html`**: `/results`, `/competitions/{id}`, `/swimmers/{id}`,
  `/clubs/{id}`, `/groups/{slug}`, `/season-best`, `/my-media`. Контракт живёт в ОДНОМ месте —
  `client/src/utils/routes.ts` (`routes.*()` генерят, `parseRoute()` разбирает), и у него
  **три синхронных зеркала**: сам `routes.ts`, `cleanUrlRewrite` в `vite.config.js` (dev) и
  rewrite-middleware в `Program.cs` перед `UseStaticFiles` (прод). Правило: в путь — только
  идентичность ресурса, вид (`tab`, `filter`, `club`, `swim`, `cat`, `season`) — в query.
- Единственный шов выбора данных — `filter-data-source-ddl.tsx` (уже на `/api/*`).
- ~~Убрать `<script src="/data/normative*.js">`~~ — **сделано (фаза 2.7)**: статики нет,
  нормативы и рекорды идут через `/api/records` + `/api/normative-standards` с прогревом
  `RecordsHelper.warmUp()` в точке входа страницы. Глобальных `window.normative*` больше нет.
- Фильтрация при больших датасетах уезжает на сервер: клиент не выкачивает все страницы
  `/api/results`, а передаёт фильтры query-параметрами (бэкенд уже принимает их в
  `ResultFilter` — клиент просто не пользуется). Переключение — админ-настройка
  `ResultsLoadMode` (`full`/`paged` принудительно, `client` = выбор через `?loadMode=`),
  доставляется клиенту через `GET /api/client-config` → `ResultsLoadModeHelper`.
  `paged`-ветка наполнена в фазе 3.2 (фаза 3 закрыта целиком).
- Auth-состояние: `/auth/me` (уже используется в `useFavorites`) → выделить в общий
  `useAuth`-хук при добавлении логин-UI.

## 7. Бэклог рефакторинга (технический долг, вне фаз — брать попутно)

1. ~~`client/src/pages/*` — мёртвые маршруты без роутера~~ — **неверно, не трогать**: это
   ЖИВЫЕ точки входа multi-page-сборки (`home-page.tsx`, `results-main-page.tsx`,
   `club-page.tsx`, `swimmer-page.tsx` …), каждая перечислена в `rollupOptions.input`
   `vite.config.js`. Удаление сломает сборку соответствующей страницы.
2. Следы CRA (`reportWebVitals`, `react-app-env.d.ts`, `setupTests.ts`) — удалить.
3. `data-helper2.js` и прочий JS среди TS — типизировать при первом же касании.
4. Поле стора `debigConfig` (опечатка) — переименовать одним атомарным PR со всеми ссылками.
5. `loadFromApi` в `filter-data-source-ddl/use-results-loader.ts` качает все страницы в цикле — заменить на
   серверную фильтрацию (фаза 3).
6. ~~Дублированные `using` в `Program.cs` (Swimm.API)~~ — **закрыто 08.10.2026** вместе с выносом
   консольных команд: 35 блоков `if (args.Contains(…))` переехали из `Program.cs` (1808 → 582 строки)
   в `server/Swimm.API/Cli/*Cli.cs` по темам, реестр и порядок — `Cli/CliCommands.cs`. Новая команда —
   метод в файле своей темы + строка в реестр. ⚠ Консольная команда зовёт ТЕ ЖЕ сервисы, что и
   кнопка в админке, а не свою копию конвейера: копия `--repull` молча разошлась с кнопкой (парсила
   один HE) и завела тень пловца (И-46). Тем же днём поиск пловца по строке протокола вынесен
   из `JsonImportService` (2667 → 2296 строк) в `ImportSwimmerResolver` — индексы, фоллбеки,
   страж тёзок, ноги эстафет; правила тестируются по одному (`ImportSwimmerResolverTests`).
   09.10: `SwimmDbContext.OnModelCreating` → классы `IEntityTypeConfiguration` в
   `Infrastructure/Data/Configurations/`; `IsrOrgCompetitionParser.ParseLines` (1350 строк) →
   вложенный `LineParser` с цепочкой методов `Try…` под эталонами `ParserGoldenTests`;
   `JsonImportService.ImportAsync` → вложенный `ImportRun`; обзор соревнования
   (`/api/competition-overview`) — `ResultRepository.Overview.cs`, метод на карточку; JS больших
   страниц админки — `wwwroot/js/admin/*.js` (правила — `docs/admin-pages/README.md`). Остальное —
   `docs/plans/refactor-handoff.md`.
7. `Gallery`/`GalleryItem` (импортные медиа заплыва) НЕ смешивать с `Sys_UserMedia`
   (пользовательские ссылки) — это разные вещи по владению и приватности.
8. ~~Соревнование сопоставляется с источником по названию~~ — закрыто фазой Д2
   (2026-08-03): при известном compID день ищется по дате внутри связанного события,
   резолв — в `CompetitionIdentity`. Матчинг по имени остался фоллбеком для источников
   без штампа. См. [data-integrity.md](data-integrity.md).

## 8. Конвенции для вайб-кодинга (чтобы агент делал правильно с первого раза)

- Новый публичный эндпоинт: интерфейс в `Application/Abstractions` → реализация-репозиторий в
  `Infrastructure/Repositories` (через `SwimmReadDbContext`, если только чтение) → контроллер →
  грант `swimm_ro` при новой таблице → кэш через `ICacheService`.
- Новый экран клиента: папка в `client/src/projects/<фича>/` по образцу `results-table/`
  (`feature.tsx` + `components/` + локальный `types.ts`).
- Комментарии — RU-проза, идентификаторы — EN (стиль репо).
- Всё security-чувствительное (auth, роли, antiforgery) — читать `auth`-раздел корневого
  CLAUDE.md; инварианты не ослаблять.
- **Два законных определения одной величины — два ИМЕНОВАННЫХ понятия, а не переопределение
  на месте.** Сезон: календарный `SeasonMath` (возраст в сезоне, фильтры страниц, ростер,
  `cYear` федерации) и витринный `ShowcaseSeason` (рекорды, season best, KPI клуба —
  режется последним зимним чемпионатом, [season-boundary-rule.md](season-boundary-rule.md)).
  Прецедент внутри самого `SeasonMath` — `StartYearOf` против `FederationYearOf`: «обе
  нумерации законны; ошибка — молча смешать их в одном месте». Правило: заводить соседнее
  понятие со своим именем и явной оговоркой, где какое живёт, а не менять смысл
  существующего — тихая подмена ломает всех потребителей сразу и незаметно.
- Всё, что касается достоверности данных (новая проверка, предикат «дыры», правка импорта
  или парсера) — читать [data-integrity.md](data-integrity.md) и записывать решение туда.
  Два правила оттуда нарушаются чаще всего: предикат живёт в ОДНОМ месте (копия = будущий
  инцидент), и поля ключа upsert (`ResultMatcher.KeyOfPersisted`) менять нельзя — иначе
  следующий переимпорт наплодит дубликаты.
