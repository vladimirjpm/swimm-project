# Роадмап Swimm — фазы и этапы

Целевая архитектура и принятые решения — в [ARCHITECTURE.md](ARCHITECTURE.md).
**Рабочие планы незапущенных фаз — в [`plans/`](plans/README.md)** (там же список открытых
решений, ждущих ответа).
Порядок фаз выбран по зависимостям: сначала фундамент (парсинг как библиотека),
затем данные (рекорды в БД), затем масштаб/кэш, затем пользовательские фичи.
Каждая фаза самодостаточна — после неё продукт в рабочем состоянии.

Статусы: ☐ не начато · ◐ в работе · ✅ готово

---

## ⚠ СРОЧНО

- ✅ **Эстафеты в справочнике рекордов (`Records`)** — решение Влада 21.09.2026; Э0–Э6 сделаны
  22.09.2026 (ветка records-freshness). План и итог — [plans/records-relays-plan.md](plans/records-relays-plan.md).
  Пол `mixed` (смешанная эстафета) в `Records` и `Results`, `none` = пол неизвестен; WJR-эстафеты
  (однополые и смешанные, полоса 14–18); смешанные WR/NR/федерации; метки рекордов у эстафет
  в протоколе и карточке «New records»; кнопка «Mixed» на `/records`; эстафетные рекорды команды
  на странице пловца. Эстафеты мастерс не берём (другая ось). Хвосты §5 плана (104 эстафеты с
  `none`, M/F в карточках, бассейн у טריילז, команда в рекорде пловца) закрыты 22.09 — PR #88.

---

## Фаза 1 — Parsing как библиотека (диалог Parser ↔ API)

**Цель:** упразднить отдельный веб-сервис Swimm.Parser; парсинг вызывается из API напрямую.
Пайплайн админки: *загрузил PDF → распарсил → превью → импорт* — одним потоком, без ручного
скачивания JSON.

- ✅ 1.1. (2026-07-09) Class library `server/Swimm.Parsing` создана; перенесены `Parsers/*`
  (IsrOrg, IsrOrgAgeRecords, IsrOrgMastersRecords, WorldRecords), `Helpers`, `Models`,
  `ParserConstants` (git mv, namespace → `Swimm.Parsing.*`). Парсеры зарегистрированы в DI
  (`AddParsing()`); статический `ParserFactory` остался только для легаси Swimm.Parser.
- ✅ 1.2. (2026-07-09) `IResultSourceProvider` + DTO `ParsedCompetition`/`ResultSourceRequest`
  в Application; `PdfResultSourceProvider` в Swimm.Parsing. Совместимость с импортом — по
  построению: `ResultsJson` = тот же snake_case-массив, что принимает
  `IImportService.ImportAsync` / `IImportJobQueue.Enqueue`. Swimm.Parser стал тонкой
  обёрткой над библиотекой (живёт до 1.5); тесты переведены на Swimm.Parsing (62 зелёных).
- ✅ 1.3. (2026-07-09) Админка: страница Import получила режим «PDF» (переключатель
  JSON/PDF): upload файлов (primary + до 3 доп.) → `POST /api/admin/parse-pdf` → превью
  результата (счётчики, таблица соревнований, warnings, свёрнутый debug-лог) →
  `POST /api/admin/import-parsed` (превью в `IMemoryCache` по `previewId`, TTL 15 мин) →
  существующая фоновая очередь `IImportJobQueue`. Категории/привязка к событию переиспользуют
  контролы JSON-режима.
- ✅ 1.4. (2026-07-09) Регрессия: `dotnet test` — 62 зелёных. Смоук end-to-end: поднят API,
  распарсен реальный протокол (Maccabiah, IsrOrg) через новый UI-пайплайн — 851 результат
  (198+380+273 по трём дням), сверено с уже импортированным состоянием БД — совпадает точно.
- ✅ 1.5. (2026-07-09) Проект `Swimm.Parser` удалён из solution и репозитория целиком
  (Program.cs, контроллеры, wwwroot); заодно снесён осиротевший статический `ParserFactory`
  (последний потребитель ушёл вместе с Swimm.Parser). JSON-импорт в админке остался как
  легаси-режим.

**Критерий приёмки:** новый протокол попадает в БД целиком из админки, руками файл не
переносится; solution собирается без Swimm.Parser. **Фаза 1 завершена.**

## Фаза 2 — Рекорды и нормативы в БД

**Цель:** убрать `client/public/data/normative*.js` (~17k строк) — рекорды и нормативы живут
в БД, редактируются в админке, приходят с сервера.

- ✅ 2.1. (2026-07-09) Схема — **три независимые оси** вместо плоского scope (решение
  пользователя: система должна расширяться на любые страны/континенты/категории):
  территория (`RegionType`: world/continent/country + `RegionCode`: ''/EU/ISR/…) →
  категория (`Category`: open/age/junior/masters + `AgeKey`) → дисциплина
  (Gender/PoolType/Style/Distance). `NormativeStandards` — kind (regular/masters) +
  `Country` (система нормативов, сейчас RUS). Unique-индексы по всем осям (NOT NULL
  пустые строки вместо nullable). Миграция `AddRecordsAndNormativeStandards` применена,
  гранты swimm_ro/rw в setup-roles.sql и на живой БД.
- ✅ 2.2. (2026-07-09) Сидер `IRecordsSeeder` / `dotnet run -- --seed-records <dir> [--force]`
  (без --force отказывается перезаписывать непустые таблицы). Залито и сверено с
  исходниками потрое: 166 open (WR+ISR) + 827 age + 726 masters рекордов; 630 regular +
  5880 masters нормативов. Иврит не искажён.
- ✅ 2.3. (2026-07-09) API: `GET /api/records?region=&category=` (region обязателен —
  кэш и выборки по регионам) и `GET /api/normative-standards?kind=` через
  `IRecordRepository` (SwimmReadDbContext + ICacheService, TTL 24ч, ключи
  `records:{region}:{category}`). Смоук: world=83, ISR/age=827, 400 без region.
- ✅ 2.4. (2026-07-09, Sonnet) `records-helper.ts`: warmUp при старте страницы, синхронные
  геттеры отдают легаси-формы window.normative_* (fallback до/при недоступном API);
  `helper-normative.ts`, попап нормативов и age/masters-карточки переведены с прямого
  чтения `window.*`. Проверено в браузере, вкл. сценарий с выключенным API.
  Попутная находка: client — **multi-page Vite-сборка**, у results_main.html своя точка
  входа `src/pages/results-main-page.tsx` (client/CLAUDE.md обновлён).
- ✅ 2.5. (2026-07-09, Sonnet) Админ-CRUD: `IRecordAdminRepository` → `RecordsAdminController`
  → `Pages/Admin/Records` (вкладки Records/Standards, фильтры, пагинация, inline-правка,
  валидация осей, конфликт unique-индекса → 400, каждая мутация → InvalidateAllAsync).
  Смоук сквозь стек: правка в админке → /api/records → попап клиента.
- ✅ 2.7. (2026-07-09) Статика снесена: 5 файлов `normative*.js` (~17k строк) и их
  script-теги удалены (`filter-data.js` остался — другие данные). Геттеры
  `records-helper.ts` получили третий уровень fallback (пустое дерево вместо undefined);
  холодный сценарий «API выключен + статики нет» проверен в браузере — потребители
  деградируют мягко (—/null/false/[]), без исключений.
  Бонус (кусок 3.1 вытащен вперёд): `/api/records` и `/api/normative-standards` отдают
  **ETag + Cache-Control: public, max-age=300**; сериализованный JSON кэшируется в
  ICacheService (та же токен-инвалидация из админ-CRUD), If-None-Match → 304.
  Проверено curl-ом; побочный плюс — при падении API браузер до 5 мин живёт на
  HTTP-кэше.
- ✅ 2.6. (2026-07-09, Sonnet; принято Fable 2026-07-10) `IRecordSourceProvider` + 3 провайдера
  в `Swimm.Parsing/RecordSources/` (WorldRecords — авто-фетч 4 XLSX с api.worldaquatics.com;
  IsrOrgAge/IsrOrgMasters — PDF isr.org.il по URL из настроек `RecordsImport:*` с обязательным
  файл-fallback; SSRF-whitelist доменов, URL от пользователя не принимается).
  `IRecordDiffService`/`RecordDiffService`: дифф по 8 осям, превью-сессия 10 мин, Apply
  в транзакции + `InvalidateAllAsync`; `RecordsImportController`
  (`/api/admin/records/fetch|apply|source-status`, Admin + antiforgery). Экран Import
  перепланирован: верхние табы «Соревнования»/«Рекорды», источники — карточки-кнопки вместо
  `<select>`, на карточках рекордов «Обновлено: max(UpdatedAt)», превью-дифф перед Apply.
  **`Record.UpdatedAt`** + миграция `AddRecordUpdatedAt` (бэкофилл через `EXTRACT(YEAR…)` —
  точное сравнение timestamptz с DateTime-дефолтом не срабатывает из-за сдвига таймзоны),
  `updated_at` в API, на клиенте «updated dd/MM/yyyy» в карточках age/masters и попапе
  нормативов — проверено вживую. Уточнение против задания: парсеры IsrOrg*Records едят PDF
  (PdfPig), а не HTML. Доводка на приёмке (Fable): HttpClient в провайдерах получил
  User-Agent — без него api.worldaquatics.com не отвечает вовсе (висит до таймаута);
  живость URL и формат XLSX проверены curl-ом. Интерактивный Fetch→дифф→Apply из админки —
  за Владом (нужен админ-логин).

**Критерий приёмки:** `client/public/data/normative*.js` удалены; рекорд можно поправить в
админке, и он виден на сайте без деплоя клиента.

## Фаза 3 — Масштаб и кэш (готовность к миллионам записей)

**Цель:** сервер отдаёт быстро и дёшево; клиент не выкачивает датасеты целиком.

- ✅ 3.1. (2026-07-09) HTTP-кэш (ETag + Cache-Control) на публичных GET. Паттерн `CachedJson`
  из `RecordsController` (2.7) вынесен в `CachedJsonExtensions` (extension-метод на
  `ControllerBase`, `server/Swimm.API/Http/`) и переиспользован в `RecordsController` (без
  изменения поведения — тот же ключи/TTL) и на новых эндпоинтах: `/api/competitions`
  (5 мин / max-age=60), `/api/categories[/{key}]` и `/api/club-points` (1ч / max-age=300),
  `/api/athletes/career` и `/api/results/filter-hints` (5 мин / max-age=60). 400/404-ветки
  остаются до хелпера (не кэшируются). Инвалидация — существующая глобальная
  `ICacheService.InvalidateAllAsync()` из админ-CRUD/импорта, отдельно ничего не добавлял.
  `/api/results` (paged) осознанно не тронут — своя пагинация/кэш в репозитории.
  Проверено curl-ом: заголовки, byte-for-byte тело, 304 на повторный If-None-Match.
- ✅ 3.2. (2026-07-09) Серверная фильтрация на клиенте. Контракт —
  `docs/tasks/phase3-paged-results-contract.md`.
  **Сервер:** `/api/results` дополнен `birthYearFrom/To`, `ageGroup`, `position` (top/podium),
  `eventDate`, `total` в ответе (отдельный кэш-ключ на COUNT), лимит глубины
  `page*pageSize ≤ 10000` (иначе 400); публичный `GET /api/results/filter-hints`. Смоук на
  живом API + 67 зелёных тестов; предикаты на синтетике 3 млн едут на индексе 3.3.
  **Клиент:** `loadFromApi` в `filter-data-source-ddl.tsx` — paged-ветка делает один fetch
  страницы вместо `while hasMore`; `buildResultsFilterParams` (`utils/helpers/results-api.ts`)
  маппит `state.filterSelected` → query по контракту §2. Redux: `resultsPaging` (`store.ts`) —
  `{page, pageSize, total, hasMore}`. Смена фильтра/источника → рефетч страницы 1
  (`lastPagedFetchKeyRef` в DataSourceDDL защищает от задвоения с собственным
  дозагрузка-эффектом). «Show more» в `results-table.tsx` аппендит страницу+1, счётчик
  «showing N of total» — total из `resultsPaging`, не из длины массива. `level_filter`,
  `is_recalculated`, `activity_type` скрыты в paged (§5 контракта) — их серверные аналоги в 3.4.
  Опции style/distance/club/name в paged — из `/api/results/filter-hints`
  (`useFilterHints`, debounce 300мс на текстовых полях; `enabled` гейтит фетч, чтобы full-режим
  не дёргал hints вхолостую). Побочный фикс: `hasSource` (`results-main-project.tsx`,
  `results-table.tsx`) считался по `results.length` — в paged первая страница с дефолтными
  фильтрами законно может быть пустой, что прятало весь UI фильтров; переведено на `title`.
  Проверено вживую на SYNTH-соревновании (5000 строк): один запрос страницы, «showing 100 of
  995», Show more догружает и меняет счётчик, level/recalculate/activity_type не рендерятся;
  full-режим (`?loadMode=full` и без параметра) — прежние N запросов по 500 без query-фильтров,
  regression не найден.
  **Приёмка (Fable, 2026-07-09): принято с доводками.** (1) Серверный `position=top` теперь
  оставляет строки без места (DSQ/DNS) — зеркало клиентского фильтра, иначе ломался паритет
  full/paged; (2) `/api/competitions` отдаёт `day_dates`, `filter-event-date` в paged берёт
  опции дней оттуда (страница, сортированная по дате DESC, покрывает один день события);
  (3) смена источника сбрасывает `event_date` — устранён баг «день Maccabiah фильтрует SYNTH
  в ноль» (в full-режиме тот же сток-фильтр молча опустошал таблицу); (4) починен генератор
  синтетики: некоррелированный `LATERAL (SELECT random())` вычислялся один раз на INSERT и
  все 3 млн строк получали Distance='100' — рандомы перенесены во вложенный FROM, данные
  перегенерированы, EXPLAIN-профиль перепрогнан (paged-запросы ≤ 4 мс). Живая приёмка в
  браузере: 1 запрос страницы, Show more 100→200→300 of 328, паритет full/paged (78/78 и
  328/328), день с 0 результатов не ломает UI. Известное ограничение: опции Age-фильтра
  в paged — из загруженной страницы (неполные), кандидат на hints/3.4.
- ✅ 3.3. (2026-07-09) Индексы под реальные запросы. Синтетика: `server/db/synthetic-results.sql`
  (3 млн строк: 600 соревнований × 5000, маркировка `SYNTH`, откат `synthetic-results-cleanup.sql`);
  EXPLAIN-профиль 10 запросов — `server/db/explain-top-queries.sql`. Найден и закрыт один провал:
  фильтр по `CompetitionId`/`EventId` с сортировкой выдачи шёл по индексу даты с фильтрацией всей
  таблицы (335 мс) → композитный индекс `(CompetitionId, CompetitionDate DESC, Position)`
  миграцией `AddResultsCompetitionPagingIndex` (0.5 мс; заодно снят избыточный одиночный
  `IX_Results_CompetitionId`). Остальные запросы ≤ 40 мс. Известные тяжёлые, но закрытые кэшем:
  счётчики `GetSources` (~250 мс, TTL 5 мин) и `DISTINCT Distance` (~190 мс, TTL 10 мин) —
  кандидаты на серверные агрегаты в 3.4. Глубокий OFFSET растёт линейно (~37 мс на 10k) —
  в контракте 3.2 ограничена глубина страниц.
- ✅ 3.4. (2026-07-13) Агрегаты с клиента → на сервер + кэш. Была дыра: `HelperClub.getClubsSummary`
  считал очки/медали/пловцов по клубам на клиенте по полному датасету, поэтому в paged-режиме
  сводка по клубам просто отключалась (`filter-club.tsx`: `if (mode === 'paged') return`). Вынес
  на сервер `GET /api/club-summary?competitionId=|eventId=|country=` — переиспользует серверный
  `ClubPointsScoring` (из сезонного зачёта 8.5), считает per-club {points, gold/silver/bronze,
  swimmerCount, successfulCount} за `CachedJson` (TTL 2 мин, ETag). Паритет с клиентом: ключ клуба
  club→relay_team_name→club_en, эстафета ×2 очка, timeFail не гейтит. Клиент: хук `useClubSummary`
  + paged-ветка `filter-club` рендерит богатый `UI_ClubDetails` (поиск фильтрует локально). Фильтр
  результатов вынесен в переиспользуемый `BuildFilteredQueryAsync` (единая точка для paged и
  агрегата). Тесты 181 (было 178, +3). Проверено вживую на SYNTH Maccabiah: 40 клубов с медалями/
  очками, совпало с API. `GetSources`/`DISTINCT Distance` (~250/190 мс) оставлены за кэшем —
  внутри бюджета, отдельная оптимизация без повода не нужна.
- ✅ 3.5. Нагрузочный smoke: k6-профиль «список + 3 фильтра + карточка спортсмена»
  (`server/loadtest/paged-smoke.js`, детали — `server/loadtest/README.md`). Прогон 2026-07-13
  на Release-сборке, локальная БД с синтетикой ~3.01 млн строк: p95 list=7.65 мс,
  filtered=6.6 мс, athlete=6.41 мс — все ниже бюджета 300 мс с большим запасом,
  `http_req_failed`=0%. Механика порогов проверена вручную (временный p(95)<1 → падение,
  код выхода 99).
  - **Строгий бенчмарк по всей таблице + фикс обрыва** (`server/loadtest/full-scan-smoke.js`,
    2026-07-14): профиль вскрыл обрыв — несоскоупленные запросы (произвольные фильтры) под 20 VU
    давали **p95 ~14 с** на `global-filtered`. Корень: фильтр стиля по `Style.Name` через JOIN
    не давал планировщику взять уже существующие композитные индексы (LIMIT 34→4мс, COUNT 86→4мс
    по EXPLAIN). **Фикс (код, без миграции):** `ResultRepository` резолвит `styleName→StyleId`
    (кэш, Styles=8 строк) и фильтрует по `StyleId`. p95 14с→**5.5мс** (~2300×), пропускная
    4.4→451 итер/с (~100×). Теперь full-scan-smoke — green-gate по 300мс на всей 3М.
    Остаток (не блокер): `/api/athletes/career` — скан по имени без индекса, холодный ~5с/p99,
    тёплый мс; кандидат на индекс, если понадобится.

**Критерий приёмки:** страница результатов открывается без деградации на 3М строк — и
соскоуплено по источнику (6мс), и на несоскоупленном пути с фильтрами под конкуренцией (p95 5.5мс
после фикса StyleId); повторные запросы идут из кэша. **Фаза 3 завершена.**

- ⏳ 3.6. (план 11.09.2026; **К1–К4 сделаны и в master** — метки ставятся сами, склейка промахов, правила Redis тестом, сброс по меткам сам после коммита (14.09); К5 сделан 15.09 — сторож записей без меток данных и закрытый список прямого `IMemoryCache`; К6 Redis отложен до фазы масштабирования) **Сброс кэша по меткам + готовность к Redis** — вместо
  «любая запись сбрасывает всё» ответ объявляет, из каких данных собран, а запись сбрасывает
  свои метки автоматически. Redis пока не нужен, но правила под него действуют уже сейчас.
  План и этапы К1–К6 — [plans/cache-tags-plan.md](plans/cache-tags-plan.md). Точность сброса до
  строки — решено делать (14.09.2026); К4б.0–К4б.6 сделаны и влиты в master 14.09 вместе с К4
  (PR #28–#34: лишние зависимости страницы группы и журнал сбросов на /Admin/Cache; метки строк
  при записи; сужение при чтении со сверкой на попадании и выключателем; страница группы на
  блоках сужения; клуб, выключатель включён по умолчанию; служебные колонки — loglig и проверка
  качества больше не роняют витрины, выключатель включён по умолчанию), остался К4б.7 (пловец) —
  только по замеру на проде —
  [plans/cache-row-precision-plan.md](plans/cache-row-precision-plan.md).

## Фаза 4 — Логин на клиенте (Google + email/пароль)

**Цель:** пользователь логинится из React-приложения. Бэкенд полностью готов
(auth-фазы 0–4 закрыты) — работа только клиентская + SMTP.

- ✅ 4.1. `useAuth`-хук (обобщение логики `/auth/me` из `useFavorites`) + user-меню в шапке:
  аватар/имя, Sign out, Sign out everywhere (`POST /auth/logout-all`).
- ✅ 4.2. Экран/модал логина: кнопка Google (`/auth/login/google?returnUrl=`) + форма
  email/пароль (`POST /auth/login/local`), обработка 403 pre-verify и 429 lockout.
- ✅ 4.3. Регистрация + «забыл пароль» на клиенте (`/auth/register`, `/auth/forgot-password`);
  verify/reset остаются серверными HTML-страницами (уже есть).
- ✅ 4.4. Прод-`IEmailSender`: `SmtpEmailSender` (встроенный SmtpClient, STARTTLS) —
  включается конфигом `Email:Smtp:*` (env/user-secrets), без него остаётся `LoggingEmailSender`.
- ✅ 4.5. Favorites-UI показывает CTA «залогинься» вместо скрытия функций: гость видит
  сердечко и на клике получает модал логина (`openLoginModal()` из `LoginModalProvider`,
  см. `results-table.tsx`), а страница My media вместо пустоты — экран «Sign in to manage
  your media».
- ◐ 4.6. (2026-10-16, на проде с 17.10) «Set up profile» после входа — хендофф 1a: пункт с
  прогрессом первым в меню пользователя (и в шапке главной), точка на аватаре, страница
  `/setup-profile` с тремя шагами (это я → клуб → группа) и опросом «Who are you?» (колонки
  `AppUser.ProfileRole*`, прав не даёт; «Just watching» исключающий).
  Ручки `api/me/profile-setup`, правило `ProfileSetupRules`. `/privacy` дополнен. После завершения в меню тихий «My profile», новый шаг возвращает «Set up profile» с «New: …» (3b); у шагов есть отказ («Not a swimmer», «No club», «No group»).
  17.10 (хендофф ex3, не закоммичено): «I'm a parent» добавляет шаг «My family» — отметить детей
  семьёй, до 4; осталась выкатка миграции `AddUserProfileSkipFamily`. План — [plans/profile-setup-plan.md](plans/profile-setup-plan.md).
- ✅ 4.7. (на проде с 24.10.2026, PR #140) Кнопка «Delete account» на `/setup-profile` + удаление по письму
  из `/Admin/Users` тем же сервисом (Р1–Р7 Влада); миграция `AccountDeletionSetNullUserRefs`.
  Передача группы (У6) — отдельно. План — [plans/account-deletion-plan.md](plans/account-deletion-plan.md).

План/детали шагов: `docs/tasks/client-login-plan.md`.

**Критерий приёмки:** полный цикл register → verify → login → favorites → logout-all
проходит из UI клиента без curl.

## Фаза 5 — Пользовательские галереи (внешние ссылки)

> Паттерн «галерея = только ссылки» уже обкатан на группах (фаза 8.10, `Sys_HubGroupMedia`):
> лайтбокс `UI_SwimmerGallery` с контролируемым режимом, `HelperMedia` (youtube/vimeo/превью),
> тип `HubGroupMediaItem`, source_type `album` = внешняя ссылка. Здесь переиспользовать.

**Цель:** залогиненный юзер ведёт свои фото/видео (только ссылки YouTube/Vimeo/URL-картинки,
без аплоада) на трёх уровнях: пловец / соревнование / заплыв. Таблица `Sys_UserMedia` уже
создана (favorites Phase 1), эндпоинты закрыты — открываем осознанно.

- ✅ 5.1. (2026-07-22) **CRUD личных медиа.** Приехал как `/api/me/media` (`MediaController`),
  а не `/api/user-media`: scope по userId, antiforgery и rate-limit на мутациях, валидация
  URL по allowlist хостов (`MediaUrlValidator` — youtube/youtu.be/vimeo + прямые
  https-картинки).
- ✅ 5.2. (2026-07-22) **UI «моя галерея»** — страница **My media v3** (`media.html`),
  добавление ссылки только на СВОЁМ заплыве, private по умолчанию; подробности — 5.5.
- ✅ 5.3. **Публичный показ public-медиа** — `PublicMediaController` (`/api/media/results`
  + галерея пловца): аноним видит approved public, залогиненный — плюс своё и
  members-публикации своих групп. Per-viewer, без общего кэша (персональное и
  модерируемое кэшировать нельзя). Модель видимости — [media-page.md](media-page.md).
- ◐ 5.4. **Модерация — частично.** Есть `/Admin/Media` (здоровье ссылок: битые 404, кнопка
  Check links now — [admin-pages/media.md](admin-pages/media.md)) и одобрение публикаций
  админом группы. НЕТ глобальных рычагов «стереть всё по пловцу» (`SwimmerId`) и «стереть
  всё по юзеру» — если понадобится, это остаток фазы.

**Критерий приёмки:** юзер добавил YouTube-ссылку к заплыву → видит её сам; после
переключения в public её видят все; админ может скрыть.

- ✅ 5.5. (2026-07-22) Личные медиа реализованы как **My media v3** (swim-centric):
  страница `client/.../my-media-project` (`media.html`), `GET /api/me/swims` (заплывы
  favorite-пловцов по сезонам + медиа + реакции ❤/🎉), add media только на своём заплыве,
  сегменты All/With video/Without video. Закоммичено (`c60796d…a944147`). Публичный показ
  (5.3) сделан позже моделью видимости; из модерации (5.4) есть только здоровье ссылок.
- ✅ 5.6. (2026-07-22) **Эстафеты видны всем ногам** — сущность `RelayMembers` (структурное
  членство эстафета→пловцы вместо текста `Relay.SwimmersName`), импорт заполняет из
  `item.RelaySwimmers`, `/api/me/swims` включает эстафеты по членству. Бэкфилл старых данных
  `dotnet run -- --backfill-relay-members [--apply]`. Закоммичено (`cf5d7ec`, `f362f6b`,
  `93317d8` — фикс FK-падения чистки сирот).

## Фаза 6 — Автозабор данных с isr.org.il

**Цель:** новые соревнования обнаруживаются и затягиваются с
https://isr.org.il/competitions.asp полуавтоматически (человек подтверждает, машина делает).

- ✅ 6.1. (2026-07-15) `ICompetitionDiscoveryProvider` + `IsrOrgDiscoveryProvider`
  (`Swimm.Parsing/Discovery`): список competitions.asp (regex, UTF-8, диапазоны дат
  «19-20.6.2026»), детальная comp.asp (площадка, loglig-id). Вежливый троттлинг 2с,
  User-Agent, whitelist доменов. **Важно: PDF-протоколов на isr.org.il больше нет** —
  результаты в iframe loglig.com; PDF добывается экспортом
  `loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId=<logligId>` и
  парсится существующим IsrOrgParser (проверено вживую, language=he обязателен).
- ✅ 6.2. (2026-07-15) Админ-«входящие»: `Sys_DiscoveredCompetitions` (миграция
  AddDiscoveredCompetitions) + страница `/Admin/Discovery` + `DiscoveryAdminController`
  (`/api/admin/discovery`): sync, матчинг «уже импортировано» по дате+нормализованному
  имени, «Затянуть» → PDF → превью парсера → импорт через очередь (категории, событие
  для многодневных), ручное скачивание PDF, скрытие строк.
- ✅ 6.3. (2026-07-15) `CompetitionDiscoveryBackgroundService`: настройки
  `DiscoveryEnabled` (выкл. по умолчанию) / `DiscoveryIntervalHours`, перечитываются
  на лету. Плюс разовый прогон `dotnet run -- --discovery-sync`.
- ✅ 6.4. (2026-07-15) Устойчивость: снапшоты HTML/PDF на диск (конфиг
  `Discovery:SnapshotDir`), 0 распознанных строк / не-PDF от loglig / отсутствие
  loglig-iframe → явные ошибки в админке (LastError у строки, 502 у sync).
  Тесты — на снапшотах живого HTML в `Swimm.Tests/Fixtures/Discovery` (сеть в тестах
  запрещена).

- ✅ 6.5. (2026-07-22, закоммичено) **Штамп `Competition.OrgCompId` + кросс-линк
  Competitions↔Discovery.** Раньше `OrgCompId` не проставлялся при импорте нигде (ни PDF,
  ни discovery) — связь Discovery↔Competitions держалась только на имени+дате. Теперь:
  compID протянут через очередь импорта (`DiscoveryController.Import` → `ImportJobQueue` →
  `ImportBackgroundService` → `JsonImportService.ImportAsync(orgCompId)`), штампуется
  «первичному» соревнованию (OrgCompId уникален). Разовый бэкфилл для старых импортов —
  CLI `--backfill-discovery-orgcompid` (dry-run + `--apply`). Связь строк со справочником
  видна прямо в объединённой странице `/Admin/Competitions` (стадии OnSite/Imported/DbOnly).
  Discovery и старый справочник объединены в одну страницу 2026-07 (см.
  `docs/admin-pages/competitions.md`).

**Критерий приёмки:** новое соревнование на isr.org.il появляется во «входящих» без участия
человека; импорт — в два клика.

## Фаза 7 — Админка: максимальное удобство ввода

> **ЗАВЕРШЕНА (PR #4).** Все пять этапов сделаны и запушены. Что где живёт — по одному MD
> на страницу в [admin-pages/](admin-pages/README.md) (перенос результатов между
> соревнованиями — [competitions-moveresults.md](admin-pages/competitions-moveresults.md),
> аудит ручных правок — [audit.md](admin-pages/audit.md), дашборд — [index.md](admin-pages/index.md)).

**Цель:** любые данные правятся быстро, безопасно и без SQL. (Каркас уже хороший:
Razor + Tailwind, Competitions/Categories CRUD, фоновый импорт.)

- ✅ 7.1. Универсальные паттерны для всех CRUD: inline-edit в таблицах, поиск+фильтры,
  сортировка, пагинация — вынести в разделяемые partial/JS-хелперы, чтобы новый CRUD
  собирался из готовых блоков.
- ✅ 7.2. CRUD для оставшихся сущностей: Swimmers (merge дублей!), Clubs, Styles,
  Records (из фазы 2), точечное редактирование Result (исправить опечатку времени/имени).
- ✅ 7.3. Массовые операции: перенос результатов между соревнованиями, переименование клуба
  с каскадом, пересчёт агрегатов после ручных правок (инвалидация кэша автоматом).
- ✅ 7.4. Безопасность правок: подтверждение разрушающих действий, ImportHistory-стиль
  аудит для ручных мутаций (кто/что/когда), «dry-run» превью у массовых операций.
- ✅ 7.5. Дашборд: счётчики записей, последние импорты, здоровье БД/кэша, битые ссылки
  UserMedia.

**Критерий приёмки:** типовые операции («поправить время», «слить двух пловцов»,
«переименовать клуб») делаются из UI за <1 минуту без риска.

## Фаза 8 — HubGroups: тренировочные группы

Неформальные объединения пловцов из разных клубов (пример: DolphinNetanyaMasters) с публичной
страницей-агрегатом. Дизайн и спека: `docs/tasks/hubgroups-phase1-2-sonnet.md`.
**Модель ролей/участия (зафиксированные решения) — `docs/hubgroups-architecture.md`.**

- ✅ 8.1. Схема: `HubGroup`/`HubGroupMember` (бизнес-таблицы, grant `swimm_ro`), миграция
  `AddHubGroups`; настройки `HubGroupCreationPolicy`/`HubGroupMaxPerUser`/`HubGroupVisibility`
  с enum-валидацией.
- ✅ 8.2. Админ-CRUD `/Admin/HubGroups`: форма группы (slug-автогенерация, ссылки, привязка
  к клубу), участники с ролями member/captain/coach и поиском по справочнику.
- ✅ 8.3. Публичный API: `GET /api/hub-groups` (ETag-кэш, ключ включает Visibility),
  `GET /api/hub-groups/{slug}` — инфо + участники + 25 последних заплывов + «рекорды группы»
  (лучшее время по оси стиль+дистанция+бассейн+пол, без эстафет/DSQ); инвалидация кэша
  из админ-CRUD.
- ✅ 8.4. Клиент `groups.html` (+ пункт Groups в хедере): список карточек, страница группы;
  виртуальная группа «Моё избранное» (`/api/hub-groups/favorites`, `[Authorize]`) — тот же
  экран поверх `Sys_UserFavorites`.
- ✅ 8.5. Внутренний зачёт группы: сезонный рейтинг участников по клубным очкам
  (`ClubPointsRule`/`Entry`, правило по дате+scope; DSQ/эстафеты не в счёте), сезон
  с 1 сентября (`season_label`), поле `standings` в `HubGroupDetailsDto`, карточка
  **Season standings** на странице группы. Работает и для favorites. «Ближайшие старты»
  отложены до фазы 6 (будущих соревнований в БД нет).
- ✅ 8.6. Самообслуживание: enforcement `CreationPolicy=coach/any` + лимит `HubGroupMaxPerUser`
  по владельцу; пользовательский API `[Authorize]` (создать/править/удалить свою группу,
  участники, со-тренеры) поверх общей логики с `HubGroupAdminService`; со-тренеры
  (`Sys_HubGroupManagers`, права проверяются в одном хелпере); приватность per-group
  (владелец/со-тренер видят свою скрытую группу через rw-контекст); клиентская панель
  «Моя группа». Заявки на вступление вынесены из скоупа.
- ✅ 8.7. Официальные клубные группы: `HubGroup.IsOfficial` (одна на клуб), заявки
  `Sys_HubGroupClubRequests`, админ-одобрение (транзакция: official+ClubId+роль Coach+email),
  бейдж «Official Group of {Club}». Термин «со-тренер» упразднён → **админы группы**
  (`Sys_HubGroupAdmins`, рефактор из `Sys_HubGroupManagers`).
- ✅ 8.8. Участники-аккаунты: `Sys_HubGroupUserMembers` (приватно), самозапись в публичные
  группы (`Status='active'`), добавление владельцем/админом по email; списки «владею/админю»
  и «участвую» раздельно.
- ✅ 8.9. Локальные пловцы и приватные тренировки: `Swimmer.Origin='isr'|'local'` (фантом =
  обычный Swimmer), тренировки в `Sys_TrainingSessions`/`Sys_TrainingResults` (НЕ Results);
  единый хаб `results_main.html?group=<slug>&tab=trainings|competitions` (доступ к тренировкам
  решает сервер: владелец/админ/участник-аккаунт).
- ✅ 8.10. Шапка хаба (вариант 1) + галерея группы: богатая шапка из `HubGroupDetails`
  (иконка, official-бейдж, links-чипы, счётчик) с табами Overview/Members/Records (ссылки на
  groups.html) и Competitions/🔒Trainings (локальный toggle; Activity-фильтр в group-режиме
  убран — дублировал toggle); `Sys_HubGroupMedia` — медиа-ссылки (image/video/album,
  `TrainingId` null = публичная галерея на groups.html, иначе приватные фото тренировки),
  `POST/DELETE /api/hub-groups/{id}/media` (CanEdit+antiforgery+инвалидация кэша), MediaEditor
  в панели «Мои группы», медиа-полоска и «📷 N» в виде по сессиям. Прошло /code-review
  (8 находок исправлено). См. `docs/hubgroups-architecture.md` §8.

- ✅ 8.11. (2026-09-10) Лимит групп: любой вошедший создаёт (политика `any` по умолчанию),
  владеть — не больше 3 (`HubGroupMaxPerUser` / новый `HubGroupMaxPerCoach`), официальные в
  счёт; персональное исключение `Sys_AppUsers.HubGroupLimit` из /Admin/Users (0 = запрет);
  одно правило `HubGroupCreationRules`; гонка «посчитать → вставить» закрыта advisory-lock;
  «My groups» показывает счётчик и причину отказа по-английски, Delete — только владельцу.
  Подтверждение удаления с перечнем потерь (`delete-impact`: состав, тренировки, медиа,
  публикации, официальный статус), непустую группу — вводом имени; аудит `hubgroup.delete`
  на всех трёх путях удаления. Гостю на `/groups` — подсказка «Create your own group» со
  входом (с учётом политики из `/api/client-config`). См. `docs/hubgroups-architecture.md` §3, §3а.
- ✅ 8.12. (2026-09-10) Лимит избранного: 30 пловцов и 3 клуба (настройки
  `FavoritesMaxSwimmers` / `FavoritesMaxClubs`, 1..200), одно правило `FavoritesRules`; отказ —
  `422 favorites_limit`, «уже в избранном» по-прежнему 409 (и на пределе); гонка «посчитать →
  вставить» под advisory-lock; лимиты с подсказками — в `/api/client-config`. Сердечко на пределе
  погашено с подсказкой в таблице результатов, шапке и попапе пловца, H2H; звезда «это я» у
  не-избранного — тоже. Кнопка «Follow club» в шапке клуба. План — `docs/plans/hubgroup-club-subscription-plan.md` П1.
- ✅ 8.13. Подписка группы на клуб (одна на группу, состав пересобирается после импорта);
  официальная группа главная — копии клуба уходят из каталога, совпавшее имя получает
  « · community». Там же, П2–П4; открытые решения — §6.
  - ✅ П2 (2026-09-10) — сервер: `HubGroupClubSubscriptions`, источник пловца `manual`/`club`,
    скрытие клубного (`IsExcluded`) у всех читателей состава; пересборка при подписке, после
    импорта, после склейки клубов и CLI `--hubgroup-club-sync`; API владельца. Dolphin Netanya → 155.
  - ✅ П3 (2026-09-10) — «My groups»: блок «Roster from club» (выбор клуба, предпросмотр с
    предупреждением и подсказкой «вступить в существующую», подписка/отписка), состав тремя
    списками — руками / из клуба (Hide) / скрытые (Restore).
  - ✅ Официальная группа при одобрении сама подписывается на свой клуб (§6-1).
  - ✅ Приватная группа (2026-09-11, §6-6): видят участники и управляющие, остальным — страница
    «только для участников» вместо 404; вступление — заявкой; дефолт `HubGroupVisibility=perGroup`.
  - ✅ П4 (2026-09-10) — официальная группа главная: копии клуба не в каталоге (по ссылке
    работают, шапка ведёт в официальную), при одобрении совпавшие имена получают « · community»
    (аудит, перечень в админке до кнопки), имя клуба с официальной неофициальной не сохранить,
    в «My groups» — плашка «Not in the catalog».
- ✅ 8.14. (2026-09-26, L1–L5) Уровни пловцов и план дорожек: у группы свои
  уровни (4 стандартных, правятся), тренер ставит уровень каждому пловцу; план на дату —
  дорожки с уровнем и заданием, кнопка «Distribute» раскладывает пловцов по уровню, дальше
  руками; опубликованный план видят только участники (таб `Lanes`, подсветка «Your lane»).
  Всё приватное (`Sys_`). «Copy from previous», склейка пловцов и перечень потерь при
  удалении группы знают новые таблицы. «Auto lanes» (26.09) — дорожки между уровнями по числу
  пришедших, соседние уровни при нехватке дорожек вместе. Подуровни (20.10) — «Advanced 1 /
  Advanced 2…» у уровня (до 5) и лимит «Max per lane» в плане: дорожка полна — нижний подуровень
  по одному переходит на дорожку следующего уровня (только вниз; миграция `AddLevelSubLevels`).
  Этапы L1–L5 — [`plans/lane-plans-plan.md`](plans/lane-plans-plan.md).
- ✅ 8.15. (2026-09-28…29, Ш1–Ш4, ветка `entity-hero-roles`) Шапка группы и клуба, табы по ролям: имя до двух строк
  (не режется с начала), «✓ Member ⋯» / «✓ Following» вместо кнопок у имени, плитка
  «Competitions →», Records и Season bests — чипы таба Results, Lanes — внутри Trainings, у
  управляющего Trainings + Admin — «Coach tools» (на телефоне панелью снизу), липкая полоса,
  мобильное фото шапки. Ш2 — ответы «иду / не уверен / не приду» на ближайшее занятие
  (полоса, счётчики, кнопки; тренер видит, кто идёт, и отвечает за участника; приватно,
  `Sys_HubGroupTrainingRsvps`). Ш3.0 — потолки групп и rate limit мутаций групп. Ш3 — вид по
  дорожкам 3b в Trainings → Sessions: опубликованный план, иначе раскладка по уровням на
  «Usual lanes»; флаг «On break», уровень аккаунта без пловца, «Who's coming», быстрые заметки.
  Ш4 — баннер «Are you coming?» над фото (галка тренера). Правило доверия «своё свободно, чужое
  через доверие» — data-integrity И15. Ш5 (29.09) — флаг «Trusted» группы: public-медиа на чужой
  карточке и в протоколе только от доверенного источника (Р56/Р58/Р59). Ш6 (29.09) — жалоба
  «Report» на медиа: порог прячет везде, решает админ сайта на /Admin/MediaReports (Р62/Р64).
  Ш7 (29.09) — «группа только следит; публичное — только Trusted» (Р65): состав везде «Following»,
  роли наружу не отдаются, «Everyone 🌐» только у доверенной группы.
  Тест приватности тренировок (И16) — `TrainingResultsPrivacyTests`. Хвосты — [`plans/entity-hero-roles-handoff.md`](plans/entity-hero-roles-handoff.md) §2.
  [`plans/entity-hero-roles-plan.md`](plans/entity-hero-roles-plan.md).
  Дополнено 29.09 в том же PR #100: **пловцы группы** — человек без аккаунта и без loglig,
  которого заводит тренер, виден только своей группе (Р71; Deactivate вместо удаления);
  за него «иду / не приду» ставит тренер — он в полосе, списке и на дорожках (Р73);
  **тренировки кнопкой** (30.09, Е1 [plans/group-events-media-plan.md](plans/group-events-media-plan.md)):
  тренер заводит тренировку и без времён («подводная съёмка»); ссылки к ней добавляют и
  участники (Е2, группа может поставить «только тренер»); экран — карточка «Trainings & videos»
  в табе Trainings → Sessions (Е3); **статус человека в группе** (30.09, Р74): Active / On break /
  Doesn't train with us / Inactive одной выпадашкой в Following и «кто идёт»;
  **пара-очки** не считаются очками FINA (Р67–Р68); **скан качества** сам после импорта,
  помеченные вне Best swim / High Point (Р69–Р70). Передача — plans/entity-hero-roles-handoff.md.
- ✅ 8.16. (2026-10-01, Т0–Т10, ветка `entity-hero-roles`) Редизайн таба Trainings группы по
  хендоффу `design_handoff_trainings_tab`: виды `Next · Trainings · Lanes` на телефоне, две
  колонки на десктопе; каркас из модульных секций (вид = список секций, данные — один контекст
  таба). Next — ответы на три ближайших занятия, «Your lane», мини-бассейн, перерыв; у тренера —
  навигация по занятиям, перекличка со статусом по циклу и «Undo». Trainings — одна лента вместо
  «Trainings & videos» + журнала (фильтры Times / Videos, ★ ключевого сета, «Sets & times» на
  месте). Lanes — участнику «Your lane» и золотая заметка о переносе, тренеру редактор без режима
  правки (тап → «Move … to», перетаскивание, липкая панель Save / Publish). Формы — шторки снизу /
  модалы 480px (`DeepSheet`). Метки внимания: красная (нет ответа), золотая (черновик /
  неразложенные / тебя перенесли), акцентная (новые видео); пустые состояния. Сервер — лента
  (`stats`, `key_set_no`), `next_trainings`, «видел» (`Sys_HubGroupUserSeen`), `moved_from_lane`;
  миграции `AddTrainingKeySet`, `AddTrainingMarks`. План — [`plans/trainings-tab-redesign-plan.md`](plans/trainings-tab-redesign-plan.md).
  Меню статуса в Following с описаниями — доделано 02.10. Метка на самом табе группы «Trainings»
  (одна, красная › золотая › акцентная; план и лента — ленивой подгрузкой) — доделана 04.10. Дополнено 01.10: **тип тренировки** (Р7) —
  фиксированный список swim / technique / dryland / open-water / test-set / other, выбор в форме,
  значок на карточке, фильтр ленты (миграция `AddTrainingSessionType`).
- ✅ 8.17. (2026-11-10, К1–К5) **Заявка тренера на группу** — «Request access» в `/setup-profile`
  открывает выбор группы и шлёт заявку: вступление с пометкой `Sys_HubGroupUserMembers.CoachRequestedAt`
  (миграция `AddHubGroupCoachRequest`). Владелец / админ сайта (`CanManageAdmins`) решает в
  карточке «Coach requests» таба Admin (бейдж = публикации + заявки): Approve — админ группы +
  участие active + метка на его «Me»; Decline — снять заявку. Push владельцу о новой заявке.
  Решения Т1–Т3 и устройство — [plans/coach-access-request-plan.md](plans/coach-access-request-plan.md).
  На проде с 10.11 (PR #169, 173adfc7; миграция применена). Push владельцу на телефоне не проверен.
- ✅ 8.18. (2026-11-18, P0–P6) **Права на медиа отдельно от входа** — добавлять фото, добавлять видео,
  показывать другим: исключение у пользователя (`Sys_AppUsers.CanAddPhotos/CanAddVideos/CanPublish`,
  миграция `AddUserContentPermissions`) важнее политики `ContentDefault*` (дефолт — всё можно);
  одно правило `ContentPermissionRules`; 4 точки записи → 403; `/auth/me.permissions` прячет кнопки;
  блок в `/Admin/Users` с аудитом. Решения Влада 18.11: дефолт как сейчас, на реакции прав нет,
  опубликованное при снятии права остаётся — [plans/content-permissions-plan.md](plans/content-permissions-plan.md).
- ✅ 8.19. (2026-11-27) **Печать тренировки крупным шрифтом** — кнопка Print у workout занятия (участник
  и тренер в View, превью уровня в Edit), окно «Print preview», лист A4 с авто-подгонкой шрифта для
  чтения с бортика. Три вида в реестре `PRINT_VIEWS`: **Large** (главный сет справа / кубы змейкой),
  **Numbers** (куб на сет во всю ширину) и **Two sides** (лицо до главного + оборот, двусторонняя
  печать); метка `main` у сета, V-чипы из текста, «@» у времени выхода, выбранный вид запоминается.
  С 30.11 — четвёртый вид **Main apart** (стр. 1 вся тренировка со стрелкой на месте большого главного,
  стр. 2 — главные; план §4.4, Ш7).
  PR #300, #302, #306–#308, #311, #312; Влад проверил на бумаге 27.11. Как пользоваться —
  [workouts/README.md](workouts/README.md) «Печать»; решения — [plans/workout-print-plan.md](plans/workout-print-plan.md).
- 🚧 8.20. **Потоки занятия** (тренировка-соревнование «אימון תחרויות», 01.12.2026) — в одном занятии
  две программы: заплывы и обычная тренировка; кто в какой, решает дорожка, не уровень.
  ✅ Этап 1 (2026-12-01): `streams` в документе workout, `stream` у сета, версия дорожки и км — по
  потоку. ✅ Этап 2 (2026-12-01): редактор — панель «Streams» (название и дорожки потока) и выбор
  потока у сета; превью и печать из него — по выбранному потоку.
  ✅ Этап 3 (2026-12-01, код; на прод — после миграции `AddRaceHeats`): поток вида «заплывы» —
  сетка «заплыв × дорожка» в редакторе тренера (руками + «Auto-fill» по уровню, быстрые в последнем
  заплыве), у участника «Heat 2 · Lane 6», кнопка «Not racing» (сам переезжает на обычную дорожку
  своего уровня, остаётся «Going») и сетка на чтение.
  ✅ Этап 4 (2026-12-02, код; на прод — после миграции `AddTrainingResultRepeatUnique`): тренер
  отмечает сет заплывов «Timed», в сетке переключает «Arrange · Times» и вводит времена по стартам
  в шторке пловца (стиль, «Dive», «Next lane ›»); они пишутся в те же времена тренировки
  (`Sys_TrainingResults`, один повтор — одна строка) и сразу видны группе — в «Sets & times» и в
  блоке «Races» участника. Решения —
  [plans/trainings-coach-flow-plan.md](plans/trainings-coach-flow-plan.md) §5.5 «Потоки занятия».

**Критерий приёмки (8.1–8.10, выполнено):** группа создаётся в админке и пользователем по правам,
публичная страница показывает состав/рекорды/заплывы/сезонный зачёт/галерею, избранное работает
как личная группа, админы группы управляют ею в рамках прав, тренировки и их фото приватны.

## Фаза 9 — Поддержка стран (мультирегиональность)

**Цель:** страна — рабочая ось везде, где есть данные; «израильскость» вынесена в
конфигурируемые швы, деплой под другую страну = правка констант, не кода.
**Решение (ARCHITECTURE.md, 2026-07-13):** коды стран — alpha-3 World Aquatics (`ISR`) в
данных/БД/API; ISO alpha-2 (`il`) — только флагам (единственная конвертация в `flag-icon.tsx`).

- ✅ 9.1. (2026-07-13) Флаги: `UI_FlagEmoji` принимает alpha-3 и alpha-2, конвертация таблицей
  `ALPHA3_TO_ALPHA2` (фикс бага: `ISR` резался в `is` = флаг Исландии).
- ✅ 9.2. (2026-07-13) Импорт PDF: страна и язык протокола выбираются в DDL на Admin/Import
  (override по шву poolType до `IsrOrgParser.ResolveCountry/ResolveLanguage`), легаси-конвенция
  имени файла `*_ISR_he.pdf` — fallback; общий каталог `Pages/Admin/Shared/CountryCatalog`.
- ✅ 9.3. (2026-07-13) Рекорды: шов `HOME_REGION`/`HOME_REGION_LABEL`
  (`client/src/utils/constants/home-region.ts`) — вся «израильскость» рекордов оттуда; ключ
  дерева `ISR`→`NR` (национальный, не страна); GUID страны для NR-фетча worldaquatics —
  конфиг `RecordsImport:WorldAquaticsNationalCountryId`.
- ✅ 9.4. (2026-07-13, Sonnet/delegate №1) Нормативы: фильтр `country` в
  `/api/normative-standards` + админ-листинге, страна в кэш-ключах; клиент запрашивает свою
  систему через `NORMATIVE_COUNTRY='RUS'` (≠ HOME_REGION) — готовит сосуществование нескольких
  наборов нормативов без взаимной перезаписи деревьев.
- ✅ 9.5. (2026-07-13) HubGroups: страна группы — `HubGroup.CountryId` FK (миграция
  `AddHubGroupCountry`), `ApplyCountryAsync` find-or-create в админ- и пользовательском CRUD,
  флаг на карточке списка / странице группы / шапке group-режима.
- ✅ 9.6. (2026-07-13, Sonnet/delegate №2) Соревнования и результаты: фильтр `country` в
  `/api/competitions` (событие = любой ISR-день) и `/api/results`; витрина «Season · Israel»
  из `HOME_REGION_LABEL` + текущий год.
- ✅ 9.7. (2026-07-13) Данные-консистентность: слияние дубля Израиля `IL`(alpha-2)→`ISR`
  (миграция `MergeCountryIlIntoIsr` — 3186 пловцов/197 клубов/9656 результатов перецелены,
  дубль удалён); `Competition.Country` строка → FK на Countries (миграция
  `CompetitionCountryToFk` с бэкфиллом, как у Swimmer/Club/HubGroup). Countries теперь
  1-строчный (только ISR) — JOIN в результатах дешёвый.
- ☐ 9.8. `AppUser`: страна / настройка «мой регион» (какие рекорды и систему нормативов
  показывать лично) — продуктовая фича с UI профиля.
- ✅ 9.9. (2026-09-22) UI-переключатель региона рекордов — выбор региона в табе **WR** на
  `/records` (решение Влада 22.09.2026): World — мировые рекорды, как было; страна — все её
  национальные рекорды бассейна и пола, колонка «vs WR» с отставанием от мирового (на мобайле —
  на месте даты), дисциплина ведёт в рейтинг стран с этой страной подсвеченной. Регион в адресе
  `?region=USA`. Только open: возрастные и мастерские рекорды есть лишь у Израиля — их табы
  не переключаются.

**Критерий приёмки:** страна фильтруется в API соревнований/результатов/нормативов, у групп
есть страна и флаг, коды alpha-3 консистентны; деплой под другую страну = `HOME_REGION` +
`NORMATIVE_COUNTRY` + `WorldAquaticsNationalCountryId`. **Основное (9.1–9.7) выполнено;
9.9 сделан 22.09.2026; 9.8 — по продуктовому поводу.**

## Фаза 10 — Публичные страницы сущностей (спортсмен, клуб)

> **Ветка клуба (10.4–10.7) ЗАВЕРШЕНА 2026-08-01.** Страница `/clubs/{id}` работает:
> сезонный шов, материализованный клубный зачёт, три публичных эндпоинта, страница с
> карточками из хендоффа и админка. План и решения —
> [plans/club-page-plan.md](plans/club-page-plan.md), модель —
> [plans/club-page-model.md](plans/club-page-model.md). Осталась ветка спортсмена (10.2–10.3).
>
> **Ветка спортсмена (10.2–10.3) ЗАВЕРШЕНА 2026-08-13.** Страница `/swimmers/{id}` работает:
> пять публичных эндпоинтов поверх общего шва заплывов, карусель сезонов и шесть табов по
> макету 2a «Card DNA» (`!design_handoff/design_handoff_athlete_page/`). Статус, расхождения
> с контрактом хендоффа и оставшиеся дыры — §10
> [plans/athlete-page-plan.md](plans/athlete-page-plan.md).

**Цель:** у спортсмена и клуба есть полноценные диплинкуемые страницы со статистикой по
сезонам, а не только попап/бедная заготовка.
**Рабочий план: [plans/entity-pages-plan.md](plans/entity-pages-plan.md)** (этапы, контракты
API, решения, «как вернуться»). Дизайн-материал:
[design-handoff-athlete-page.md](design-handoff-athlete-page.md),
[design-handoff-club-page.md](design-handoff-club-page.md).

**Почему одной фазой:** обеим страницам нужен один и тот же серверный примитив —
**сезонный агрегат** (сезон федерации: октябрь–август, метка по году начала) и «лучшее в
сезоне» поверх `ResultRecord`. Считать его дважды по-разному нельзя.
Отдельно от него — **витринный сезон** (какой сезон витрина считает текущим): переключается
после последнего зимнего чемпионата, см. [season-boundary-rule.md](season-boundary-rule.md).

- ✅ 10.1. **Сезонный агрегат — общий шов.** `SeasonMath` + `SeasonAggregator` (границы сезона,
  best-in-season, PB-детекция; `TimeFail`, `SuspectReason` и эстафеты исключены; ключ
  дисциплины — стиль × дистанция × **бассейн** × пол и, для страницы спортсмена,
  `EventCategory`). Сделано этапом K0 клубной страницы, 21 юнит-тест.
- ✅ 10.2. **Спортсмен: API** — профиль с сезонами, `summary`, `best-times`, `personal-bests`,
  `progress` поверх общего шва `ISwimmerPageRepository` (этапы A1–A4).
  Попутно: `/api/athletes/career` научился искать **по id**, имя осталось алиасом для попапа.
- ✅ 10.3. **Страница спортсмена** по макету 2a: карусель сезонов + табы, этапы A5–A6.
  Сначала было шесть (Season · Results · Records & PB · Progress · Media · History), сейчас
  четыре — **Season · Results · Media · H2H**: Records & PB и Progress стали фильтрами
  внутри Results, а History снят (он дублировал Season в режиме ∞) и заменён head-to-head — сравнением
  с выбранным пловцом. Подробности — `docs/plans/athlete-page-plan.md` §11–12.
- ✅ 10.3-бис. (04.12.2026) **Плитки шапки пловца и их попапы**: чип периода на всех трёх
  плитках, Medals и Level следуют за каруселью сезонов (Level по сезону — решение Влада 04.12,
  отменяет правило 25.08), золотая строка «за всё время», попапы Activity / Medals / Level на
  общей карточке `UI_SwimCard` (вынесена из My media). Сервер: `/api/swimmers/{id}/swims`,
  `/records`, одно правило медали `MedalRule` (Р134). План — `docs/plans/swimmer-hero-kpi-plan.md`.
  Доработка 04.12 (вечер): первая плитка — тело про выбранный период (рекорды и SB сезона),
  золотая строка про карьеру; `season` у рекорда, `/api/swimmers/{id}/season-best-titles` (Р135, план §10).
- ✅ 10.4. **Клуб: идентичность.** Новый ресурс `/clubs/{id}` — html-точка входа +
  **три зеркала контракта** (`routes.ts`, `cleanUrlRewrite` в `vite.config.js`,
  rewrite-middleware в `Program.cs`). Сейчас `club` — фильтр в query, не идентичность.
- ✅ 10.5. **Клуб: `club_id` в результатах.** `ResultDto` отдаёт только строки `club`/`club_en`,
  все клубные агрегаты клеятся по имени. Добавить `club_id` (горячий путь — аккуратно) и
  пережить merge дублей (редирект со старого id).
- ✅ 10.6. **Клуб: API** — `GET /api/clubs/{id}` (профиль), `/timeline` (сезоны),
  `/roster` (состав), `/records` (**переиспользовать ось «рекордов группы»** из 8.3),
  `/competitions` (история участия с местом клуба).
- ✅ 10.7. **Страница клуба** — hero с логотипом-инициалами, KPI, сезонный свитчер, лидеры,
  ростер, клубные рекорды, ссылка на официальную hub-группу.

**Решения, которые надо принять до 10.6:** (1) складывать ли очки клуба за сезон, если они
начислены по **разным правилам** `PointRuleClubs` разных соревнований — либо сумма со сноской,
либо показывать место в зачёте вместо суммы; (2) логотип клуба сейчас — файл по **имени**
(переименование ломает картинку) — заводить ли поле в БД; (3) страница у псевдоклубов
(`IsPseudo` — страны/сборные) — нет или явно иная.

**Критерий приёмки:** `/swimmers/{id}` и `/clubs/{id}` диплинкуемы, показывают статистику по
сезонам и лучшее время в сезоне, переживают merge дублей, работают в RTL и обеих темах.

## Фаза 11 — Рекорды всех стран: импорт, рейтинг, head-to-head

**Цель:** рекорды перестают быть «мир + Израиль» и становятся мультистрановыми данными, на
которых стоят две новые публичные страницы: **рейтинг рекордов** (с фильтрами) и
**head-to-head сравнение двух стран**.
**Рабочий план: [plans/records-all-countries-plan.md](plans/records-all-countries-plan.md)**
(этапы, контракты API, инварианты импорта, «как вернуться»).

**Что есть сейчас** (замер БД 2026-07-29): `ISR` — 779 age + 726 masters + 105 open,
`world` — 101 open, и по одной случайной записи у `USA`/`JAM`. Схема к этому готова: у
`Record` три независимые оси (территория × категория × дисциплина), режется по регионам.
Именно недостаток данных блокировал 9.9 (переключатель региона рекордов) — эта фаза его
разблокирует.

> **РЕШЕНО (Влад, 2026-07-29): для других стран берём ТОЛЬКО `Category='open'`** — национальные
> рекорды. `age` и `masters` остаются **исключительно израильскими** (их источник — PDF
> isr.org.il, а не worldaquatics; у остальных стран их там просто нет).
> Следствия по всей фазе: фетч = 2 запроса на страну (NR SCM + NR LCM), объём таблицы растёт
> ~×12 (≈100 open-строк × ~200 стран ≈ 20k), а не на порядки; фильтр «категория» на новых
> страницах для мультистранового режима не нужен; `junior`-рекорды в этой фазе не трогаем.

> **ФАЗА ЗАКРЫТА 2026-09-17** — из того, что планировалось. Сверх плана заведён **11.4**
> (мастерские рекорды в нормативах), он не начат. В последний день
> добавлено сверх плана: **архив источников для батча** (прогон сам пишет выгрузку разобранных
> строк, правило 11-бис в [pre-push-rules.md](pre-push-rules.md)); **нормализация состава
> эстафет** — она же убрала шум «эстафеты меняются каждый прогон» и починила разбор, который
> уносил фамилию первой ноги в конец строки; **планка сторожа для мастерсов** опущена с
> абсолютного мирового до рекорда его полосы. Второй боевой прогон (214 стран, 0 упавших)
> разобран в [data-integrity.md](data-integrity.md).

### 11.1 Импорт рекордов всех стран

- ✅ 11.1.1. (2026-09-16) **Перечисление стран.** `WorldAquaticsCountriesProvider` за один
  запрос `GET /fina/countries` отдаёт справочник `GUID worldaquatics ↔ alpha-3` — **215
  действующих стран** из 246 записей ответа (11 псевдо-сборных с пустым регионом + 20
  расформированных и нейтральных, у которых регион заполнен — И-24, отсев дописан 16.09).
  Список тянется живым в начале прогона, миграции и хранения в БД нет. Домен, URL и клиент
  источника вынесены в `WorldAquaticsSource` — один предикат SSRF на все обращения к
  worldaquatics. Тесты: фрагмент живого ответа + живой под `SWIMM_NET_TESTS=1`.
- ✅ 11.1.2. (2026-09-16) **Батч-фетч (только NR, `open`).** Фоновая задача по образцу
  импорта протоколов: `RecordCountryRunQueue` (очередь и статусы в памяти) +
  `RecordCountryRunBackgroundService` + `RecordCountryRunner`. WR SCM/LCM качаются **один раз
  на прогон**, дальше по паре NR-файлов на страну; пауза 2 с, прогресс «страна N из M»,
  упавшая страна не роняет прогон (повтор — новый прогон с её кодом). Итог — один дифф,
  который живёт 12 часов вместо 10 минут превью: сам прогон идёт час-два. «Нет в источнике»
  сужено до регионов прогона. Эндпоинты `POST/GET /api/admin/records/countries[/run]`;
  вкладка админки — 11.1.4, боевая заливка — отдельный шаг плана.
  **Инвариант 1 (age/masters) держится сам собой:** Apply только upsert, удаления нет.
  **Инвариант 2:** `ISR` вылетает из прогона даже если его попросили явно — на
  `country/ISR/open` федерация обязана применяться ПОСЛЕ World Aquatics (И-13), иначе молча
  откатятся более свежие рекорды; Израиль обновляет только `--records-refresh`.
  Живой прогон 16.09 (AGU + JAM): 175 строк, дифф только `open` этих стран, Apply не делался.
- ✅ 11.1.3. **Качество кодов регионов** (закрыт 2026-09-17 данными двух боевых прогонов).
  **Отдельный разбор несовпадений в админке НЕ НУЖЕН:** за прогон по 214 странам источник
  вернул ровно ОДНО несовпадение — `GER`→`GDR` (400 к/п ж 50 м Петры Шнайдер, осознанная цена
  решения И-24). Строки в статусе прогона на это хватает, экрана заводить не под что. Парсер выводит `RegionCode` не из запрошенного
  countryId, а **из кода страны спортсмена в строке XLSX** (NR/CR → код страны), и на массиве
  всех стран это дало бы мусорные коды (одиночные `USA`/`JAM` — ровно такой артефакт).
  *Причина `USA`/`JAM` найдена и починена 2026-09-15:* повторённый мировой рекорд `=WR`
  парсер считал национальным (data-integrity И-19). Там же найдено, что источник сам отдаёт
  невозможное время (И-20) — сторож правдоподобия сделан 2026-09-15: находки идут в реестр
  спорных рекордов кандидатами (records-quality-plan §3-бис).
  **Сделано 2026-09-16:** `WorldAquaticsCountryFetcher` берёт код региона ИЗ ЗАПРОСА, а
  строку с чужим или пустым `NF Code` не пишет вовсе — она уходит в отчёт прогона
  (`RecordCountryMismatchDto`). Карантинный экран не понадобился (решение Влада 16.09.2026).
  **16.09 добавлено третье правило сторожа** `slower-than-stored` — строка стала медленнее той,
  что в базе: так вскрылось, что федерация потеряла два мастерских рекорда (И-21).
- ✅ 11.1.4. **Админка** (2026-09-16). На вкладке «Рекорды» экрана Import — блок «Прогон по
  странам»: **одна кнопка «Прогнать все страны»** (охват решён §7, пустой `codes` = все),
  прогресс «страна N из M» с опросом раз в 4 с, счётчики строк и мировых, повтор упавших
  списком кодов, отчёт о строках с чужим кодом страны. Дифф и Apply — общие с карточками
  источников: два пути записи в `Records` были бы двумя местами, где можно разойтись.
  Поле кодов спрятано: оно для повтора упавших и одной страны на отладку, а не для выбора
  охвата. Израиль исключается самим прогоном, и в статусе для этого отдельный флаг (И-13).
  ⚠ `state` прогона уходит строкой (`JsonStringEnumConverter`): числовой enum ломал вкладку
  молча — опрос прекращался после первого ответа, а прогон шёл и заканчивался нормально.
  Держит тест `RunStatus_SerializesStateAsString_NotNumber`.
  **Блок «Рекорды» на дашборде** свёрнут тогда же: мир и Израиль отдельными карточками,
  остальные страны одной сводной «Другие страны · стран: N» (иначе после заливки там было бы
  больше двухсот карточек).
- ✅ 11.1.5. (2026-09-16) **Масштаб — померен боевым прогоном:** 13 788 иностранных строк по
  211 странам, в базе всего 16 685. Оценка «≈20k» была верна по порядку. С open-only рост
  умеренный: ≈65 строк на страну против ожидавшихся ~100. Проверить индексы/кэш: ключи `records:{region}:{category}` при 200 регионах,
  TTL 24ч (200 регионов × категории = много мелких записей кэша — возможно, для рейтинга
  разумнее один ключ на фильтр, а не на регион).
  **Соседи, читавшие `Records` без фильтра по региону, закрыты 2026-09-16:** сверка качества
  (`RecordQualityService`) сужена до `world` + `ISR` — рекорд чужой федерации сверять не с чем,
  и без фильтра сводка показала бы «не найдено 12 000»; блок дашборда свёрнут (11.1.4).
  Там же 16.09 закрыты два соседа появившейся оси `world/masters` (11.1.6): сверка качества
  сужена до `world` + **`open`** (мастерские мировые сверять не с чем — их держатели на наши
  старты не приезжают), а витрина перестала тянуть `region=world` без категории.
  Осталось посмотреть глазами после первой заливки: страница пловца ищет рекорды по имени
  держателя во всех регионах, и у иностранцев из наших протоколов появятся рекорды их стран.

- ✅ 11.1.6. **Мастерские мировые рекорды** (2026-09-16, вне исходного плана фазы). Источник
  `wa-masters`: PDF «Masters World Records — Individual» с worldaquatics.com/masters/records,
  ось `world/masters`, 1095 строк (LCM 533 + SCM 562), полосы 25-29 … 105-109. Ссылки
  резолвятся со страницы-оглавления (в адресе файла дата и GUID — протухает при каждом
  обновлении), карточка на `/Admin/Import`, в `--records-refresh` — сразу за `worldrecords`.
  Эстафеты сознательно не берём — в модель `Record` они не ложатся.
  **Залито 16.09.2026** боевым `--records-refresh`: `world/masters` — 1095 строк.
  → решение Влада 16.09.2026, [data-integrity.md](data-integrity.md), «Мастерские мировые рекорды».
- ✅ **Мировые юниорские рекорды (WJR)** — 21.09.2026, план
  [world-junior-records-plan.md](plans/world-junior-records-plan.md) (J0–J7). Источник
  `wa-junior` — JSON-выдача World Aquatics, ось `world/junior`, полоса в `AgeKey` (ж 14-17,
  м 15-18); в `--records-refresh` за `wa-masters`. Израильский возрастной рекорд в полосе
  получает WJR правой стороной карточки («World Junior» + плашка «Ages 14–17»), на `/records`
  — таб World Junior. **Залито 21.09.2026** (`--records-refresh --source wa-junior`): 70 строк.
  Эстафетные WJR — после пункта «⚠ СРОЧНО» выше.
- 🟡 **Рекорды страны на чужом старте и юношеские рекорды России** — 22.12.2026,
  [rus-age-records-handoff.md](plans/rus-age-records-handoff.md). Код готов: карточка «RUS Records»
  (взрослый и юношеский рекорд) и источник `rus-junior` в `records-check`. **На проде:** выкат 22.12.2026
  ([PR 548](https://github.com/vladimirjpm/swimm-project/pull/548)), Apply 23.12.2026 — 90 строк
  `country/RUS/junior`. Осталось: рекорды по возрастам — шаг 3, источник не найден.

### 11.4 Мастерские рекорды в нормативах — ЗАКРЫТ 2026-09-19

- ✅ 11.4.1. **Колонки WR и ISR в «Normative Info» для мастерсов показывают АБСОЛЮТНЫЕ
  рекорды, а не рекорды выбранной полосы.** Поймано 17.09.2026 на живом экране: попап
  «Freestyle · 25-29» с табами полос 25-29 … 90-94 печатает в колонке WR `19.90`, а в ISR
  `21.08` — это абсолютный мировой и абсолютный национальный, и они не меняются при
  переключении полосы. Для мастерса 25-29 это бессмысленный ориентир: он сравнивает себя
  с открытым рекордом, а не со своей полосой.

  Причина в форме данных: `getRecordCell` берёт запись по оси
  `нормативы[пол][бассейн][стиль][дистанция].WR|NR` — возраста в ключе нет вовсе
  (`popup-content-normative.tsx`).

  **Данные для этого уже лежат и уже сходятся:** ось `world/masters` — 1095 строк, все
  полосы 25-29 … 105-109 (источник `wa-masters`, 11.1.6); `country/ISR/masters` — 845 строк,
  и **все 845 имеют пару в `world/masters` по той же полосе** (замер 17.09.2026, делался при
  правке сторожа, records-quality-plan.md §3-бис). То есть ни маппинга ключей, ни новых
  источников не нужно — нужно протащить полосу в ключ записи и выбрать её по выбранному табу.

  ⚠ Сразу решить: что показывать, когда полосы в мировой оси нет (эстафеты мы не берём —
  там ось по СУММЕ возрастов четвёрки). Варианты — пустая клетка или откат на абсолютный
  рекорд с явной подписью; молчаливый откат на абсолютный повторит нынешнюю беду.

  **Сделано 19.09.2026.** В режиме мастерсов колонки берут рекорды ВЫБРАННОЙ полосы: WR —
  `world/masters`, ISR — `ISR/masters`; подпись колонки «World · 25-29». **Полосы нет в оси —
  прочерк, без отката** (решение Влада 18.09.2026). Вне режима мастерсов не изменилось ничего.
  Проверено вживую: 50 в/с 50 м м, 25-29 — 22.30 / 24.30, 40-44 — 23.14 / 25.20 (сходится с
  табом Masters на `/records`). Исполнитель — Sonnet по
  [tasks/normative-masters-band-records-sonnet.md](tasks/normative-masters-band-records-sonnet.md).

### 11.2 Страница рейтинга рекордов (с фильтрами)

- ✅ 11.2.1. (2026-09-16) **API.** `Records.TimeMs` — ВЫЧИСЛЯЕМАЯ колонка
  (`GENERATED ... STORED` из `Time`, функция `swim_time_ms`): разъехаться с `Time` не может,
  бэкфилл не понадобился. Два разбора времени держит `SwimTimeSqlContractTests` на 2615
  живых значениях. Поверх неё — `GET /api/records/ranking`: страны одной дисциплины по
  времени, с местами, мировым рекордом и отставанием от него. `/api/records` для этого не
  годится — он **требует** `region`, а рейтингу нужен срез ПОПЕРЁК регионов.
  Четыре оси дисциплины (`style`, `distance`, `gender`, `pool`) обязательны: рейтинг со
  смешанными дистанциями или полами показывать нечего. **Категория фиксирована `open`** —
  параметра нет. Кэш — по составу фильтра, коды стран в ключе сортируются
  (`?regions=USA,FRA` и `?regions=FRA,USA` — одна запись). Замер: рейтинг любой дисциплины —
  seq scan на 16 685 строках, **2.4 мс**, при суточном кэше индекса не заводили.
- ✅ 11.2.2. (2026-09-16) **Страница** `/records`: одна дисциплина — страны по времени, с
  местами, флагами, мировым рекордом карточкой и отставанием от него. Выбор дисциплины
  полосой кнопок (бассейн · пол · стиль · дистанция, эстафеты отделены); «Israel #31 of 207»
  плашкой над таблицей; строка быстрее мирового помечена как аномалия (И-22), а не выдана за
  достижение. Одна разметка на десктоп и мобайл. Маршрут — по правилу трёх зеркал. Карта
  флагов `UI_FlagEmoji` дополнена до всех 212 стран справочника.
- ✅ 11.2.3. (2026-09-16) **Клиентский шов.** Страница ходит в API напрямую и
  `records-helper.ts` (ключ `ISR→NR`, под одну страну) не трогает — в её точке входа нет даже
  `warmUp()`. Попапы нормативов и возрастные карточки работают как работали. Пункт «Records»
  в топбаре перестал быть заглушкой.

### 11.3 Head-to-head: сравнение двух стран ✅ 2026-09-16

- ✅ 11.3.1. (2026-09-16) **API** `GET /api/records/compare?a=ISR&b=USA[&pool=&gender=]` —
  выравнивание по общей оси дисциплин: время каждой стороны с датой, дельта по модулю, исход
  строкой (`a`/`b`/`tie`/`no_data`) и сводный счёт. Разрез необязателен: смысл экрана в
  обходе всех дисциплин сразу. Рядом — `GET /api/records/countries` (коды, у которых есть
  рекорды В БАЗЕ) для выбора сторон.
- ✅ 11.3.2. (2026-09-16) **Страница** `/records/compare`: две стороны (слева домашняя, справа
  пусто — «с кем сравнить» и есть вопрос экрана), кнопка обмена, разрезы по полу и бассейну,
  сводный счёт и таблица по дисциплинам с датами. Сегмент `compare` в пути, пара в query.
- ✅ 11.3.3. (2026-09-16) **Честность сравнения.** Правило «нет данных ≠ медленнее» держится
  в четырёх местах сразу: отдельный исход `no_data` с `delta_ms = null`; знаменатель счёта —
  только общие дисциплины, односторонние отдельными числами; в таблице прочерк и подпись
  «no record» вместо пустой ячейки; под счётом строка «4 not compared (4 only ISR)» обычным
  текстом. Дата стоит рядом с каждым временем — иначе рекорд 2002 года читается просто как
  «медленнее». Живой пример перекоса: ISR против HUN — 86 общих дисциплин и 4 только у
  Израиля, в счёт они не идут.

### Решённое и открытое

**Решено (2026-07-29):** только `Category='open'` для других стран; `age`/`masters` —
израильские, из PDF isr.org.il; `junior` в этой фазе не трогаем.

**Решено Владом 2026-09-16** (подробности и следствия — §7 рабочего плана):
1. **Все страны** — все действующие; порог покрытия остаётся вопросом витрины 11.2, не импорта.
   ⚠ Дополнено 16.09 после боевого прогона: расформированные федерации и нейтральные сборные
   в «действующие» не входят — их убрали из прогона и из базы (И-24). Стран 215, не 235.
2. **Код страны — из запроса** (11.1.3): несовпадения строкой в отчёт прогона, карантинного
   экрана нет.
3. **Израиль в батче пропускаем** — только через `--records-refresh`, где порядок источников
   (И-13) гарантирован.
4. **`TimeMs`** — колонка миграцией, делается в 11.2 вместе с рейтингом.

**Критерий приёмки:** админка умеет затянуть национальные (`open`) рекорды выбранных стран
(включая «все»), не задевая израильские age/masters; `/records` показывает рейтинг с
фильтрами; `/records/compare` сравнивает две страны и явно отличает «нет данных» от
«медленнее»; 9.9 (переключатель региона) разблокирован.

---

## Фаза 12 — Стартовый протокол (Start List / נרשמים)

> **ЗАВЕРШЕНА:** С1–С10 сделаны 27–28.08.2026, редизайн таба (Т1–Т12) — 29–30.08.2026.
> Планы и решения: [plans/start-list-plan.md](plans/start-list-plan.md) (статус и точка
> входа — [plans/start-list-status.md](plans/start-list-status.md)), редизайн —
> [plans/start-list-ticket-plan.md](plans/start-list-ticket-plan.md). Дизайн-материал —
> [design-handoff-start-list-tab.md](design-handoff-start-list-tab.md).

**Цель:** до старта видно, кто на какой дорожке плывёт, а не только итоговый протокол.

- ✅ 12.1. **Забор заявок с loglig** по `logligId` соревнования; своя таблица заявок, а НЕ
  `Results`: заявка — не результат, и смешивать их значит пускать несостоявшийся заплыв
  в рекорды и зачёты.
- ✅ 12.2. **Публичный API** `GET /api/start-list/{orgCompId}` (+ по дисциплине, по клубу,
  поиск по имени) и сшивка заявки с уже импортированным результатом.
- ✅ 12.3. **Таб Start list** на странице соревнования — три зума: программа → заплыв с
  дорожками → пловец. Строка заплыва там своя (`SwimRowD3`), не `SwimRow` — решение
  28.08.2026, см. [ui-components.md](ui-components.md) §6.
- ✅ 12.4. **Предстоящие соревнования** в общем списке: адрес
  `/competitions/upcoming/{orgCompId}` (id федерации и наш `Competitions.Id` — разные
  пространства чисел, см. `routes.ts`).
- ✅ 12.5. **Редизайн «3a Ticket + Following»** (Т1–Т12): справка о старте, клубы
  соревнования, личный план per-соревнование, пикер «за кем следить», карточка-билет,
  ARRIVE BY, «не опубликован», share-ссылка. Зона фильтров — своя (`FilterZone`).
- ☐ 12.6. **С0 — проверить в октябре:** есть ли `logligId` у ЕЩЁ НЕ прошедшего старта.
  Отрицательный ответ обесценивает весь конвейер (заявки появятся только постфактум).
  Единственный незакрытый пункт фазы; §1.6 плана.
- ☐ 12.7. **Push «стартовый протокол обновился»** — залогиненному, по пловцам из плана
  соревнования (и, возможно, «Me»/семьи): опубликован, пересев, снялся, сдвиг старта. Шлёт
  прод-джоб по снимку пользователя, на механике напоминаний о тренировках. **⏸ Отложено
  (Влад, 09.11.2026)**, не начато; решения §7 не приняты —
  [plans/start-list-push-plan.md](plans/start-list-push-plan.md).
- ◐ 12.8. **Прод сам затягивает стартовые протоколы и результаты** (решения Влада 19.11.2026,
  частичный пересмотр В17) — этапы П0–П7 в
  [plans/prod-auto-pull-plan.md](plans/prod-auto-pull-plan.md). ☐ П0 проба сети с App Service
  (запускает Влад). ✅ П1 замок прогона в `Sys_JobRuns` (код 19.11.2026, миграция `AddJobRunClaim`).
  ✅ П0 проба сети пройдена 20.11.2026 → `AutoPull:Enabled = true`. ✅ П2, П3, П4 — на проде 20.11.2026. ◐ П5 `results-auto` в режиме `report` — на проде 20.11.2026 (PR #244,
  `claude/autopull-p5-results-report`, миграция `AddDiscoveredAutoPullVerdict`): вердикт «взяла бы сама /
  ждёт тебя» с причиной у строки «Входящих», чип и фильтр в /Admin/Competitions, блок дашборда; режим по
  умолчанию `off`, импорта нет (П6). Готово, когда — две недели отчёта (SQL в «П5 — ход»).
  С 20.11.2026 `ResultsAutoMode = report` на проде — отчёт идёт до ~04.12.2026, затем решение про П6.
  ✅ Отчёт П5 (07.12.2026): 5 из 5 «взяла бы» сошлись с ручными → «да» Влада на П6. ◐ П6 (07.12.2026, код в PR):
  режим `import` (зелёную затягивает сама, сверка после импорта, расхождение — письмо, не откат), сводка
  письмом `results-auto-mail`, проверка `discovery.finished-not-pulled`; миграция `AddAutoPullImportVerdicts`.
  Включение — «П6 — ход»: миграция → деплой → Влад ставит `ResultsAutoMode = import`.
  ✅ Страницы заплывов после импорта (08.12.2026, код в PR): импорт из ProdAdmin страниц дисциплин loglig не
  читает — loglig-id по имени после импорта снят (привязка — Р132), игроки по строкам и пол — ночная задача прода
  `loglig-rows-night` (Р136); подпись шага 9 — «30 с – 3 мин».
- ✅ 12.9. **Мониторинг `/Admin/Jobs` и справки админки** (20.11.2026, PR #247–#251): колонка «Откуда»
  в истории прогонов (`Sys_JobRunLog.RunBy`); страница по передаче дизайнера — виды «Таймлайн» и
  «Стена», зоны «ПРОД · Azure» / «LOCAL», панель деталей службы, блок Jobs на дашборде
  ([admin-pages/jobs.md](admin-pages/jobs.md)); справки «ⓘ» из `docs/admin-notes/`
  ([admin-pages/admin-notes.md](admin-pages/admin-notes.md)).

## Фаза 13 — Витрины сезона и общие блоки витрины

> **ЗАВЕРШЕНА 26–28.08.2026.** Три работы, которые нельзя было делать порознь: страница
> списков сезона и два общих блока, на которых она стоит.

**Цель:** «кто быстрее всех в сезоне» — отдельная страница, а строка заплыва и панель
фильтров существуют в одном экземпляре на весь продукт.

- ✅ 13.1. **Страница `/season-best`** — списки лучших в сезоне на связку возраст × пол ×
  стиль × дистанция × бассейн (`GET /api/season-best`), карусель сезонов, мастерские
  срезы и хвост «18+» (до 19.10.2026 — «21+», Р84), открытая вода исключена. Дедупа по пловцу НЕТ: два его результата
  в списке — это два места, так и печатаем. Тех-бриф —
  [design-handoff-season-best.md](design-handoff-season-best.md).
- ✅ 13.2. **Общая строка заплыва `SwimRow`** (Р1–Р6): одна и та же строка была написана
  ПЯТЬ раз (карточка спортсмена, три подтаба страницы пловца, `/season-best`). План и
  итог — [plans/swim-row-shared-component-plan.md](plans/swim-row-shared-component-plan.md).
- ✅ 13.3. **Общая панель фильтров** (Ф1–Ф5): один компонент работает и на `results`, и на
  `/season-best` через шов `FilterHost` —
  [plans/filters-reusable-panel-plan.md](plans/filters-reusable-panel-plan.md).
- ✅ 13.4. **Витринный сезон — один шов** (`ShowcaseSeason`): на новый сезон витрины
  переключаются после последнего зимнего чемпионата, а не 1 сентября. Правило —
  [season-boundary-rule.md](season-boundary-rule.md).
- ✅ 13.5. **Эмблема клуба ведёт на страницу клуба** (`/clubs/{id}`) всюду, где она есть:
  таблицы результатов, `SwimRow`, карточки Overview, таб Clubs. Контракт и решения —
  [competition-overview-cards.md](competition-overview-cards.md),
  [ui-components.md](ui-components.md).
- ✅ 13.6. **Head-to-head одним экраном на двух местах** (02.09.2026): таб `?tab=h2h`
  страницы пловца и отдельная страница `/h2h?a=&b=&season=` — это ОДИН компонент
  `UI_H2HCompare`, а не две вёрстки. Слот стороны — данные (`onClear: null` = «сменить
  нельзя»), ширину экран решает по своему контейнеру (`@container`), а не по вьюпорту.
  План и решения — [plans/h2h-page-plan.md](plans/h2h-page-plan.md), устройство таба —
  [plans/athlete-page-plan.md](plans/athlete-page-plan.md) §12.

- ✅ 13.7. **Полоса чипов сведена, `/my-media` на общей панели, семья hp на теме**
  (07–08.09.2026): `FilterBar` и `MobileFiltersDrawer` стали общими — это был последний
  дубль панели фильтров; `/my-media` переехала на общий шов и на тему **deep**, а вслед за
  ней — вся семья hp (`/home`, `/competitions`, `/groups`), у которой светлой темы не было
  вовсе. Карта ролей `--t-*` («акцент», «рамка», «приглушённый текст») теперь одна на
  продукт и живёт в `deep-theme.css`. План, решения и §9 про семью —
  [plans/my-media-filters-plan.md](plans/my-media-filters-plan.md).

## Фаза 14 — Официальное награждение по регламенту (серии турниров)

> **Код готов 28.10.2026, на прод не выкачен.** План, этапы и открытые решения —
> [plans/official-awards-plan.md](plans/official-awards-plan.md) (§7, §8).

**Цель:** на Overview видно, кто получил кубки и деньги по регламенту турнира, рядом со
стандартным High Point; регламент заводится один раз на повторяющийся турнир.

- ✅ 14.1. **Серия турнира** (`CompetitionSeries` + части, версии регламента, награды) и
  админка `/Admin/Series` ([admin-pages/series.md](admin-pages/series.md)); привязка дня к части.
- ✅ 14.2. **Карточка «Official awards»** — по блоку на день, группы по сезонному возрасту, тройка
  и приз за место ([competition-overview-cards.md](competition-overview-cards.md)).
- ✅ 14.3. **Узнавание нового выпуска при затягивании** — фраза серии + возрасты дня, проверки
  Health `series.*` (Р88 в [data-integrity.md](data-integrity.md)).
- ✅ 14.4. **Переключатель «All days / Day N»** на Overview многодневного события.
- ⏳ 14.5. Серия «רודובסקי/נימרי» на проде (Влад, ProdAdmin) и сверка с эталоном §3 плана.
- ✅ 14.6. (2026-11-12) **Значок серии** — картинка байтами в базе (`SeriesEmblems`), загрузка
  и предпросмотр в `/Admin/Series`, публичный адрес `/api/series-emblems/{id}/{sha256}`
  ([plans/series-emblem-plan.md](plans/series-emblem-plan.md)). Локально; на прод не выкачено.
- ⏳ 14.7. Показ значка на витрине (шапка соревнования, календарь) и на обложках My media.
- ⏳ Потом: стандартные правила на серию (Красное море, Маккаби), кубки 200 гб, рекорды
  соревнования, «Previous editions» — О9–О12 плана.

## Открытая вода — площадка соревнования (ядро ✅ 2026-12-04)

План — [plans/open-water-course-plan.md](plans/open-water-course-plan.md), решение Р133 в
[data-integrity.md](data-integrity.md).

- ✅ **Ф1** — поле `Competitions.WaterKind` (`pool` | `openwater`), CHECK WK1, `WaterKinds`.
- ✅ **Ф3** — клиент понимает курс `openwater`: подпись «Open water», без уровней и рекордов.
- ✅ **Ф2.5 / Ф2** — сервер читает и пишет курс одним токеном; импорт, превью, пачка,
  results-auto, админка, роль зачёта, защиты рекордов и season best, две проверки Health.
- ✅ **Ф4** — бэкфилл миграцией (6 дней: события 42 и 45), тесты, доки.
- ☐ **Ф5 (отложена решением Влада 04.12.2026)** — фильтр курса и дистанции 1600–10000 на сайте,
  сегмент открытой воды у клуба; категории `ow-*`; ось воды в справочнике рекордов (§6 плана).

## Хостинг — решение (2026-07-15, зафиксировано, не реализовано)

**Весь стек на Azure, без гибридов:**
- **App Service (Linux, план B1)** — Swimm.API, он же раздаёт прод-сборку клиента из
  `wwwroot` (`npm run build:azure`). Один origin — cookie-auth/antiforgery работают как
  в деве, CORS не открываем. Отдельный фронт-хостинг (Vercel/Static Web Apps) отвергнут:
  второй origin ломает cookie-модель (SameSite=None, CORS+credentials, OAuth-редиректы).
- **Azure Database for PostgreSQL Flexible Server (B1ms)** — роли
  `swimm`/`swimm_rw`/`swimm_ro` переносятся как есть. Регион БД = регион App Service
  (West Europe): кросс-регионные/кросс-провайдерные задержки убивают наш перф-бюджет.
  Гибриды (БД на Railway/Neon/Supabase) отвергнуты: экономия ~$15/мес не стоит
  cold start'ов и второго провайдера.
- **Email** — любой SMTP-провайдер (Resend/Postmark/…): `Email__Smtp__*` в конфигурации
  App Service; код уже готов (фаза 4.4).
- Секреты — App Service Configuration/Key Vault; прод-redirect URI в Google OAuth Console;
  `ASPNETCORE_ENVIRONMENT=Production`; миграции — явный шаг (`--migrate`), не автостарт.
- Ориентир по цене: ~$30+/мес. Альтернатива «весь Railway» (~$5–15/мес) осознанно
  отклонена в пользу managed-БД с бэкапами и запаса на рост.

Реализация (создание ресурсов, CI/CD) — отдельной задачей, пока НЕ делаем.

**Ход работ** — [plans/azure-deploy-plan.md](plans/azure-deploy-plan.md) (передача —
[plans/azure-deploy-handoff.md](plans/azure-deploy-handoff.md)). Решения 14.10.2026: регион
Israel Central, домен `swimhub.co.il`, **админки на проде нет** (В17 — локальная админка
ProdAdmin пишет в прод-БД). ✅ 14.10 — код под В17 (прод без админки, ProdAdmin, мост кэша
NOTIFY, настройки в БД, синхронизация «прод → локально»), план §0-четыре. ✅ 14.10 — В4 (галочка
13+) и код A10 (`/privacy`, серверные заголовки страниц, `sitemap.xml`, снят `noindex`, скрыть
пловца из поиска, `www` → корень), план §0-пять. Ресурсов Azure ещё нет — команды готовы:
[plans/azure-a7-commands.md](plans/azure-a7-commands.md).

- ◐ **Application Insights** (В14, 17.11.2026) — телеметрия прода: запросы, исключения, Postgres,
  логи Warning+ сайта и ProdAdmin с вычисткой токенов (А1–А3, на проде с 17.11, PR #197); оповещения
  `swimhub-alerts` — 5xx, сбои фона, объём (А4); страница `/Admin/AppInsights` и блок 10 дашборда
  (Б1–Б3, ветка `claude/app-insights-b1-5ff754`, не влито). Осталось: PR 2, замер памяти «после».
  План — [plans/application-insights-plan.md](plans/application-insights-plan.md).

## Порядок и зависимости

```
Фаза 1 (Parsing lib) ──► Фаза 2 (Records в БД) ──► Фаза 6 (isr.org.il)
Фаза 3 (кэш/масштаб) — независима, можно параллельно после 1
Фаза 4 (логин UI) ──► Фаза 5 (галереи)
Фаза 7 (админка) — сквозная, этапы добираются после фаз 2 и 6
Фаза 9 (страны) — сквозная; 9.1–9.7 и 9.9 сделаны, 9.8 ждёт продуктового повода
Фаза 10 (страницы сущностей) — после 10.1 (общий сезонный агрегат) ветки спортсмена
  (10.2–10.3) и клуба (10.4–10.7) независимы и идут параллельно
Фаза 11 (рекорды всех стран) ──► разблокирует 9.9; 11.1 (импорт) обязателен до
  11.2 (рейтинг) и 11.3 (head-to-head) — без данных страницы показывать нечего
Фаза 12 (стартовый протокол) — независима от остальных; открыт только С0 (12.6)
Фаза 13 (витрины сезона): 13.2 (SwimRow) и 13.3 (панель фильтров) — фундамент 13.1,
  делались одной работой; после 10.1 (сезонный агрегат)
```

Рекомендуемая последовательность: **1 → 2 → 3 → 4 → 5 → 6 → 7**, при этом 7.1–7.2 можно
подтягивать сразу после фазы 2 (CRUD рекордов), а 3.1 (OutputCache) — дешёвый ранний выигрыш.
