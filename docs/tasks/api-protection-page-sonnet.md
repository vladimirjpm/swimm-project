# Задание (Sonnet): страница `/Admin/ApiProtection` — этап З2б

Контекст: защита читающего API от выкачки, план —
[`docs/plans/api-scrape-protection-plan.md`](../plans/api-scrape-protection-plan.md), раздел
«З2-бис». На проде уже работают лимит частоты (З1) и учёт клиентов (З2а): сайт пишет в лог две
записи — «подозрительный клиент» и сводку раз в 5 минут; они лежат в Log Analytics, таблица
`AppTraces`. Смотреть их пока негде. Твоя работа — страница админки, которая их читает и
показывает, плюс одна цифра на дашборде.

Админки на проде нет: страница открывается локально / в ProdAdmin и читает Log Analytics под
входом `az` — ровно тем же путём, что `/Admin/AppInsights`.

**Где работать:** worktree `C:\_Proj\swimm-wt-api-protection`, ветка
`claude/api-protection-page`. Все пути ниже — от его корня. В основной чекаут
`C:\_Proj\swimm-project` не ходи. Не коммить и не пушь.

## Решения (зафиксированы, не пересматривать)

1. **Только просмотр.** Никаких кнопок управления, записи в базу, настроек.
2. **Источник** — `AppTraces`, роль `swimhub-web` (`AppInsightsRoles.WebRoleName`), категория
   `Swimm.ReadApiWatch`. Общая голова всех запросов (`{span}` — как в `AppInsightsQueries.Span`):

   ```kusto
   AppTraces | where TimeGenerated > ago({span}) | where AppRoleName == 'swimhub-web'
   | where tostring(Properties['CategoryName']) == 'Swimm.ReadApiWatch'
   | extend Ev=tostring(Properties['EventName'])
   ```

   `Ev` — `read-api-summary` или `scrape-suspect`. Все значения в `Properties` — строки
   (`"16"`, `"True"`), отсюда `tolong(...)`.
3. **Пять запросов** (проверены на живом workspace 07.12.2026 — текст после головы менять
   только по необходимости):

   - `totals`:
     `| extend IsSum = Ev == 'read-api-summary' | summarize Requests=sumif(tolong(Properties['Requests']), IsSum), ApiRequests=sumif(tolong(Properties['ApiRequests']), IsSum), PageRequests=sumif(tolong(Properties['PageRequests']), IsSum), Rejected=sumif(tolong(Properties['Rejected']), IsSum), PeakKeys=maxif(tolong(Properties['Keys']), IsSum), Summaries=countif(IsSum), Suspects=countif(Ev == 'scrape-suspect'), LastSummaryAt=maxif(TimeGenerated, IsSum)`
   - `limits`:
     `| where Ev == 'read-api-summary' | top 1 by TimeGenerated desc | project PerMinute=tolong(Properties['PerMinute']), PerDay=tolong(Properties['PerDay'])`
   - `clients`:
     `| where Ev == 'read-api-summary' | mv-expand T=parse_json(tostring(Properties['Top'])) | summarize Requests=sum(tolong(T.n)), Rejected=sum(tolong(T.r)), PeakHour=max(tolong(T.h)), Ua=take_any(tostring(T.ua)), SignedIn=countif(tobool(T.s)) > 0, Flagged=countif(tobool(T.f)) > 0, Swimmers=max(tolong(T.sw)), Competitions=max(tolong(T.c)), FirstSeen=min(TimeGenerated), LastSeen=max(TimeGenerated) by Key=tostring(T.k) | top 30 by Requests desc`
   - `timeline`:
     `| where Ev == 'read-api-summary' | summarize Requests=sum(tolong(Properties['Requests'])), Rejected=sum(tolong(Properties['Rejected'])), PeakKeys=max(tolong(Properties['Keys'])) by Bucket=bin(TimeGenerated, {bin}) | order by Bucket asc`
   - `suspects`:
     `| where Ev == 'scrape-suspect' | project TimeGenerated, Key=tostring(Properties['Key']), Reason=tostring(Properties['Reason']), Requests=tolong(Properties['Requests']), Rejected=tolong(Properties['Rejected']), Swimmers=tolong(Properties['Swimmers']), Competitions=tolong(Properties['Competitions']), Ua=tostring(Properties['UserAgentClass']), SignedIn=tostring(Properties['SignedIn']), TopPaths=tostring(Properties['TopPaths']) | top 50 by TimeGenerated desc`
4. **Период** — `1h | 24h | 7d`, умолчание `24h`, разбор — существующий
   `AppInsightsRanges.Parse`. Шаг графика `{bin}`: 1 ч → `5m`, 24 ч → `1h`, 7 дней → `6h`.
5. **Чего в данных нет — и на странице нет** (не выдумывать): страны клиента, пика в минуту,
   ступеней деградации (это З3), клика «запросы клиента по часам». Вместо пика в минуту —
   «пик за час» (`PeakHour`). Клиенты — только те, кто попадал в десятку сводки.
6. **Хэш клиента меняется каждые сутки** (соль суток по Израилю): на периоде 7 дней один и
   тот же клиент — разные строки. Это написать подписью под таблицей.
7. **Пороги «подозрительного»** прод в сводке не присылает: показываем умолчания кода
   (`ReadApiRules.SuspectPerHour`, `SuspectSwimmersPerHour`, `SuspectCompetitionsPerHour`) с
   подписью «умолчания кода; на проде могут быть переопределены настройкой
   `ReadApi__Watch__*`». Лимиты З1 (`PerMinute`, `PerDay`) — из последней сводки, то есть
   настоящие прод-значения.
8. **Пустая телеметрия.** `Summaries == 0` при удачном чтении — не сбой: плитки с нулями и
   строка «Сводок за период нет: читающих запросов не было или учёт выключен
   (`ReadApi:Watch:Enabled`)». Сбои Azure — те же три состояния карточкой, что на AppInsights
   (`AppInsightsConnections`, `AppInsightsErrorClassifier`).
9. **Дашборд.** Одно новое поле `ScrapeSuspects` в `AppInsightsTotals` (сколько записей
   `scrape-suspect` за период у роли) — **по образцу `ProbeHits`**: найди `ProbeHits` grep'ом
   и пройди те же места (KQL `Totals`, `AppInsightsRowMapper.Totals`, DTO, `Health`, тесты).
   - `Health`: `ScrapeSuspects > 0` → тон не ниже `warning`, причина
     «Подозрительных клиентов API: N — см. /Admin/ApiProtection».
   - `Summary` (блок дашборда): метрика
     `new("scrape", "Подозрительные клиенты API", N, N > 0 ? "warning" : "ok")`.
   - `wwwroot/js/admin/dashboard.js`, `buildAppInsightsBlock`: у метрики с ключом `scrape`
     ссылка ведёт на `/Admin/ApiProtection`, у остальных — как сейчас.
   Отдельного блока дашборда и отдельного запроса с дашборда не заводить.
10. **Стили.** Новых Tailwind-классов не вводить: бери только те, что уже есть в
    `Pages/Admin/AppInsights.cshtml`, `wwwroot/js/admin/appinsights.js`,
    `appinsights-visitors.js` (`admin-card`, `admin-table`, `admin-btn…`, `text-admin-*`,
    размеры текста и отступы оттуда). `node_modules` в worktree нет, бандл
    `wwwroot/css/admin.min.css` меняться не должен. Произвольные размеры графика — через
    атрибуты SVG, не классами.
11. **График** — инлайновый SVG, рисует скрипт: столбики запросов по `Bucket`
    (`fill="currentColor"` под классом `text-admin-text-muted`), поверх — столбик 429 того же
    интервала (под `text-admin-danger`); у каждого столбика `<title>` «время — N запросов,
    M отказов». Высота 120, ширина по контейнеру (`viewBox` + `preserveAspectRatio="none"`).
    Под графиком подпись шага. Библиотек не подключать.
12. **Время на странице** — местное время браузера, формат `ДД.ММ ЧЧ:ММ` (как `stamp` в
    `appinsights-visitors.js`).

## Что уже готово (не переделывать)

- Контракт записей лога — `docs/tasks/read-api-watch-sonnet.md`, решение 11; пишет их
  `server/Swimm.API/Hosting/ReadApiWatch.cs`.
- Образец «читатель Log Analytics + блок админки», самый свежий и короткий — посетители:
  `Swimm.Application/Abstractions/IVisitorStatsReader.cs`, `Dtos/VisitorStatsDtos.cs`,
  `Swimm.Infrastructure/Services/AppInsights/VisitorStatsReader.cs` (кэш 2 мин, таймаут,
  сбой → карточка, в журнал только вид сбоя), регистрация в
  `AppInsightsServiceCollectionExtensions.cs`, эндпоинт в
  `Swimm.API/Controllers/AppInsightsAdminController.cs`, тесты
  `Swimm.Tests/VisitorStatsReaderTests.cs`.
- Образец страницы: `Pages/Admin/AppInsights.cshtml(.cs)` + `wwwroot/js/admin/appinsights.js`
  (переключатель периода, «Обновить», карточка состояния подключения с `hint`).
- `AppInsightsRowMapper` — `Long`, `Text`, `Bool`, `Date`, `Double`.
- Справки «ⓘ»: `docs/admin-notes/README.md` (файл + метка `data-note`, код не правится).

## Шаги

### 1. Application

- `Swimm.Application/Dtos/ApiProtectionDtos.cs`:
  - `ApiProtectionOverview(AppInsightsConnection Connection, string Range, DateTime GeneratedAt, ApiProtectionTotals Totals, ApiProtectionLimits? Limits, ApiProtectionThresholds Thresholds, string BucketLabel, IReadOnlyList<ApiProtectionClient> Clients, IReadOnlyList<ApiProtectionSuspect> Suspects, IReadOnlyList<ApiProtectionBucket> Timeline)`;
  - `ApiProtectionTotals(long Requests, long ApiRequests, long PageRequests, long Rejected, long PeakKeys, long Summaries, long Suspects, DateTime? LastSummaryAt)`;
  - `ApiProtectionLimits(long PerMinute, long PerDay)` — `null`, если сводок нет;
  - `ApiProtectionThresholds(int SuspectPerHour, int SuspectSwimmersPerHour, int SuspectCompetitionsPerHour)`;
  - `ApiProtectionClient(string Key, long Requests, long Rejected, long PeakHour, string UserAgentClass, bool SignedIn, bool Flagged, long Swimmers, long Competitions, DateTime FirstSeen, DateTime LastSeen)`;
  - `ApiProtectionSuspect(DateTime At, string Key, string Reason, long Requests, long Rejected, long Swimmers, long Competitions, string UserAgentClass, bool SignedIn, string TopPaths)`;
  - `ApiProtectionBucket(DateTime At, long Requests, long Rejected, long PeakKeys)`.
  XML-комментарии на каждом поле, где смысл не очевиден (как в `VisitorStatsDtos.cs`).
- `Swimm.Application/Abstractions/IApiProtectionReader.cs`:
  `Task<ApiProtectionOverview> GetOverviewAsync(TimeSpan range, bool refresh = false, CancellationToken ct = default);`

### 2. Infrastructure — `Services/AppInsights/`

- `ApiProtectionQueries.cs` (internal static): имена запросов, `Source(range)`, пять KQL,
  `Bin(range)` (решение 4), `BucketLabel(range)` («5 минут» / «1 час» / «6 часов»).
- `ApiProtectionReader.cs` — по образцу `VisitorStatsReader`: ключ кэша включает период;
  любой отсутствующий в ответе запрос → `AppInsightsConnections.NoData()`; `suspects`
  `SignedIn` — строка `"True"`/`"False"`, сравнивать без учёта регистра.
- Регистрация в `AddAppInsightsReader`.

### 3. API

- `Controllers/ApiProtectionAdminController.cs`: `[Route("api/admin/apiprotection")]`, те же
  атрибуты, что у `AppInsightsAdminController`; `GET overview?range=&refresh=` (неверный
  `range` → 400 с тем же текстом).
- `Pages/Admin/ApiProtection.cshtml(.cs)`: `Title` — «API protection», подзаголовок «Кто
  читает сайт и API: клиенты, отказы 429, подозрительные»; рядом с заголовком первой карточки
  метка `<span data-note="page.apiprotection"></span>`. `OnGet` в Azure не ходит.
- `wwwroot/js/admin/apiprotection.js` — сверху вниз:
  1. шапка: состояние подключения, период, «Обновить», «данные на …»;
  2. плитки: Запросов (в подписи «API N · страницы M») · Отказов 429 · Подозрительных ·
     Клиентов в пике за 5 минут (`PeakKeys`). Отказы и подозрительные > 0 —
     `text-admin-warning`;
  3. «Как это работает сейчас»: лимит З1 из последней сводки («300 в минуту · 15 000 в
     сутки на адрес; вошедшему вдвое больше»), когда пришла последняя сводка, пороги
     подозрения (решение 7);
  4. график (решение 11);
  5. «Top API clients» (решение 5–6): хэш (моноширинно), класс User-Agent, «вошёл» да/нет,
     запросов, 429, пик за час, пловцов, соревнований, первый и последний раз; помеченный
     `Flagged` — строка с «⚠ подозрительный»;
  6. «Подозрительные клиенты»: время, хэш, причина (`requests` → «запросов за час»,
     `swimmers` → «разных пловцов», `competitions` → «разных соревнований»), цифры, топ путей
     (каждый шаблон с новой строки); пусто — «Подозрительных за период нет».
  Все значения из ответа — через `esc`.
- Сайдбар `Pages/Admin/Shared/AdminUi.cs`: сразу после «App Insights» —
  `new("API protection", "shield", "/Admin/ApiProtection", "System")` с комментарием.
- `Pages/Admin/Shared/ApiCatalog.cs`: запись про новый эндпоинт рядом с `appinsights/visitors`.

### 4. Дашборд — решение 9.

### 5. Документы

- `docs/admin-pages/apiprotection.md` (образец — `appinsights.md`): что показывает каждый
  блок, откуда цифра (какой запрос), чего нет и почему (решения 5–7), три состояния «нет
  данных». Строка в таблице `docs/admin-pages/README.md` после AppInsights.
- `docs/admin-notes/page.apiprotection.md` — справка «ⓘ», формат по README папки, «Проверено:
  07.12.2026». Содержание: что считается клиентом (адрес, у вошедшего — пользователь; наружу
  только суточный хэш); лимит 300/мин и 15 000/сутки → 429; когда клиент «подозрительный»
  (1 500 запросов, 200 пловцов или 100 соревнований за час) и что при этом происходит сейчас
  (только запись и строка здесь — замедления и урезания ответов ещё нет, это этап З3); что
  делать, если в списке свой (бассейн в день старта, школа) — сейчас ничего, им грозит только
  429 при 300 запросах в минуту; числа меняются настройками App Service `ReadApi__RateLimit__*`
  и `ReadApi__Watch__*` без выката кода.
- `docs/admin-pages/index.md` (блок App Insights дашборда) и `docs/admin-pages/appinsights.md`
  — по строке про `ScrapeSuspects`.

## Тесты (обязательно)

- `Swimm.Tests/ApiProtectionReaderTests.cs` по образцу `VisitorStatsReaderTests`: разбор всех
  пяти таблиц в DTO (включая `SignedIn="True"` у подозрительного и `Limits == null` без строк);
  кэш отдельно по периодам и мимо кэша при `refresh`; «не настроено» не зовёт Azure; сбой
  раннера → состояние, не исключение; нет одной таблицы → `NoData`; `Summaries == 0` →
  состояние `ok` и нули.
- `Swimm.Tests/ApiProtectionQueriesTests.cs`: во всех запросах роль, категория и период;
  шаг графика для трёх периодов; `top 30` / `top 50`.
- Дополнить существующие тесты `AppInsightsOverviewBuilderTests`, `AppInsightsQueriesTests`,
  `AppInsightsReaderTests` под `ScrapeSuspects` (причина, тон, метрика `scrape`, ноль — без
  причины).

## Проверка

```bash
cd /c/_Proj/swimm-wt-api-protection
dotnet build server/Swimm.sln
dotnet test server/Swimm.Tests          # весь набор зелёный
git status --short                      # admin.min.css в списке быть не должно
```

Живую проверку страницы (вход `az`, скриншот) делает постановщик после тебя — API не запускай.

## Footguns

- Процессы `dotnet` из `C:\_Proj\swimm-project` — чужие, не останавливай. Сборка в worktree
  им не мешает.
- Clean Architecture: контроллер и страница знают только `Swimm.Application`
  (`IApiProtectionReader`, DTO); KQL и раннер — в Infrastructure.
- `summarize` без `by` всегда возвращает строку; `maxif` по пустому набору даёт `null` —
  `AppInsightsRowMapper.Long` обязан вернуть 0, `Date` — `null` (проверь тестом).
- В журнал — только вид сбоя, не текст ответа Azure (как в `VisitorStatsReader`).
- Тексты страницы — русские (как вся админка), идентификаторы — английские.
- `ReadApiRules` лежит в `Swimm.Application/Mapping` — пороги брать оттуда, не дублировать.

## Вне скоупа (не делать)

- Любые изменения `ReadApiWatch`, `ReadApiRateLimiter`, `Program.cs`, контракта записей.
- Правило оповещения в Azure, письма.
- Замедление, урезание ответов, списки «пропускать / блокировать», ступени (З3).
- Миграции, таблицы, клиент витрины, `appsettings*.json`.
- Правка `docs/plans/*` и `docs/ROADMAP.md` — их обновит постановщик.
- Коммиты, push, PR.

## Отчёт

Что сделано по шагам, число пройденных тестов, раздел **«Отклонения»** — где отступил от
задания или не смог, и почему.
