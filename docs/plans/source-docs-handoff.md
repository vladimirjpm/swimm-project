# ПЕРЕДАЧА: документы внешних источников (swim4you → папка Azure)

**20.12.2026, дополнено 21.12.2026 (§0). Читать первым в новом чате.** План и разведка источника —
[data-sources-plan.md](data-sources-plan.md) §5; как работает задача —
[../admin-pages/jobs.md](../admin-pages/jobs.md), «Документы внешних источников».

## 0-бис. Состояние на 21.12.2026, вечер — читать первым

**На проде (версия `9eebfa1c`, PR #528 и #529):** фильтр страны на витрине, новые поля (разряды, очки
серии, ключ источника у соревнования), автоматический внос в задаче `source-docs`. Миграции прод-базы
`AddResultRanksAndCompetitionSource` и `AddSourceDocumentImport` накатаны.

**Внос выключен** — `SourceDocsImportEnabled` на проде не задан (умолчание `false`). Русских
соревнований в прод-базе нет, поэтому чипов фильтра страны на сайте не видно. В журнале прода у
итоговых протоколов: скачано 18 (внос ни один не пробовал), `failed` 4, ждут скачивания 25.

**Чтобы внос пошёл (решает и делает Влад):**

1. Перезапустить ProdAdmin — запущенный процесс собран до вноса и про него не знает.
2. По желанию — пробный прогон, ничего не пишет: включить настройку и
   `--source-docs-run --dry-run` в профиле ProdAdmin; печатает «внесла бы: … строк N» или причину
   отказа по каждому протоколу.
3. `/Admin/Settings`: `SourceDocsImportEnabled = true`. Дальше — по одному протоколу за прогон
   (`SourceDocsImportPerRun`), от новых к старым; 18 скачанных — около 18 часов работы ProdAdmin.

Как устроен внос — [../admin-pages/jobs.md](../admin-pages/jobs.md), «Внос в базу».

### Перенос задачи на Azure — НЕ решено (вопрос Влада 21.12.2026, ответа нет)

Сейчас задача идёт только в ProdAdmin (решение 20.12.2026, §1). Чтобы она шла на проде круглосуточно:

| # | Что | Кто |
|---|---|---|
| 1 | Отменить решение «на прод не выкатывать» (§1) | Влад |
| 2 | Службу `SourceDocsBackgroundService` перевести из «фонового расписания» (`BackgroundJobs:Enabled`, только ProdAdmin) в «прод-расписание» — как забор с loglig (правило 14 в `docs/pre-push-rules.md`) | код, `Program.cs` |
| 3 | Роль **Storage Blob Data Contributor** на `swimhubinbox` для идентичности приложения — сейчас у него только чтение | Влад (портал Azure / `az`) |
| 4 | Склад `SourceDocumentStore`: на проде входить идентичностью приложения, а не `AzureCliCredential` (`az login` Влада) | код |
| 5 | `SourceDocs:BlobAccountUrl` — в параметры прод-приложения (сейчас только в `appsettings.ProdAdmin.json`) | конфиг |
| 6 | Выкат и пробный прогон | агент |

Не проверено: отдаст ли swim4you и Яндекс (`storage.yandexcloud.net`) файлы адресу дата-центра
Azure — с машины Влада отдают; и нагрузка — разбор PDF на сто страниц и внос ~2000 строк пойдут в
процессе сайта (импорт loglig там уже работает; лимит оставить 1 протокол за прогон).

## 0. Состояние на 21.12.2026, 12:15 UTC — устарело, см. §0-бис

**Скачивание идёт само** (ProdAdmin, раз в час по 2 файла). На проде у итоговых протоколов:
скачано 12, `failed` 10, ждут 25 (всего 47); Lenex — 1 строка `seen`, онлайн-результаты — 43 `seen`.

**10 `failed` — не источник и не новая поломка.** Проверено 21.12 по журналу прода
(`Sys_SourceDocuments`): все десять — одна пачка 20.12 в 12:55–12:59 UTC, по одной попытке, ошибка у
всех `ManagedIdentityCredential authentication failed` — вход в Azure при записи на склад (история —
§2). С 13:00 того же дня скачано 12 файлов без сбоев. Это старты 2024–2026: Руза, Москва, Казань,
СПб 2026; Руза, Казань, Екатеринбург, СПб 2025; Казань и Екатеринбург 2024.

- Повторятся сами: правило `SourceDocRules.NeedsDownload` берёт и `seen`, и `failed`, а к одному
  соревнованию задача ходит не чаще раза в 24 ч (`SourceDocsCompetitionGapHours`, на проде не задан —
  умолчание 24). Сутки истекают 21.12 около 12:55–12:59 UTC.
- Очередь — от новых стартов к старым, поэтому упавшие пойдут первыми; по 2 в час — около 5 часов.
- **Как проверить:** у этих строк `Attempts` станет 2, статус — `downloaded`. Если вторая попытка
  упадёт с тем же текстом — вход в Azure не работает у того, кто запустил ProdAdmin (`az login`),
  чинить там, а не в коде. Запрос:
  `node server/db/prod-sql.mjs read -c "SELECT \"Status\", count(*) FROM \"Sys_SourceDocuments\" WHERE \"Kind\"='final-protocol' GROUP BY 1"`.

**Парсер — шаги 1 и 2 сделаны 21.12.2026**, ветка `claude/swim4you-parser-plan`, коммиты `93a8b0de`
(парсер PDF в память) и `85ebafb4` (отчёт сверки `--splash-report`); в `master` влито 21.12.2026. Статус и команды — [swim4you-parser-plan.md](swim4you-parser-plan.md) §0,
находки по формату — [data-sources-plan.md](data-sources-plan.md) §5.1, «Итог разбора».
На 26 образцах 2020–2026: непонятых строк 0, расхождений самопроверок 0, замечаний 78 (все объяснены).

**Что осталось:**

1. ~~Влить ветку парсера~~ — влито 21.12.2026 (выкат не нужен — на прод код источников не идёт).
2. Когда докачаются 2015–2019 (около 20 файлов; до них очередь дойдёт после упавших и 2020–2021) —
   забрать их со склада в `!protocol-sources/`, прогнать `--splash-report` и разобрать непонятые
   строки. **Формат этих лет не смотрели — не предполагать, что он тот же.**
3. Сверка с Lenex Казани 2016 — ждёт файлов: и PDF, и Lenex этого старта на проде в статусе `seen`.
   Читалка Lenex не написана.
4. Шаг 3 (импорт в базу) — **проба сделана 21.12.2026**: Руза 2026 в локальной базе, 1918 строк, как в
   протоколе (команда `--splash-import`, итог — [план парсера](swim4you-parser-plan.md) §0.1).
   **Автоматический внос задачей сделан 21.12.2026** (настройка `SourceDocsImportEnabled`, выключена
   по умолчанию; [jobs.md](../admin-pages/jobs.md), «Внос в базу»). Прежняя запись: автоматический
   внос задачей и прод — после решений §6 плана парсера (связь с таблицами, витрина, очки серии).

## 1. Решения Влада (20.12.2026) — не переоткрывать

- Цель — **пока только скачивать PDF** в папку Azure. Импорта результатов и витрины нет (отложено).
- Охват — **только Mad Wave Challenge** (47 итоговых протоколов, 2015–2026).
- Сначала таблицы, джоб и параметры, скачивание — потом. **Руками ничего не качать**: только
  `--dry-run`, пока Влад не включит задачу.
- Задача идёт **в ProdAdmin, на прод пока не выкатывать**.
- На дашборд (`/Admin`) нужна **карточка** этой задачи — сделана 20.12.2026, см. §4.

## 2. Что сделано (код есть, тесты зелёные, закоммичено 20.12.2026)

Ветка — `claude/source-docs` (коммит `22b1eb47`, не запушена). Полный прогон тестов: 7223 из 7223.

| Что | Где |
|---|---|
| Таблицы `Sys_SourceCompetitions`, `Sys_SourceDocuments` | `Swimm.Domain/Entities/SourceCompetition.cs`, `SourceDocument.cs`; конфигурация — `Data/Configurations/SourceDocConfigurations.cs`; миграция `20261220112540_AddSourceDocuments` |
| Правила, статусы, виды, ключи настроек, итог строкой | `Swimm.Application/Sources/SourceDocRules.cs` |
| Разбор страницы архива swim4you | `Swimm.Application/Sources/Swim4YouArchiveParser.cs` |
| Порты | `Swimm.Application/Abstractions/ISourceDocs.cs` (`ISourceArchiveClient`, `ISourceDocumentStore`, `ISourceDocsService`) |
| Клиент источника, склад с записью, прогон | `Swimm.Infrastructure/Services/Sources/` (`Swim4YouArchiveClient`, `SourceDocumentStore`, `SourceDocsService`) |
| Задача `source-docs` | `JobNames.SourceDocs` в `Mapping/JobSchedule.cs`; служба `Swimm.API/BackgroundServices/SourceDocsBackgroundService.cs`; регистрация в `Program.cs` под `backgroundJobsEnabled` (то есть ProdAdmin); карточка на `/Admin/Jobs` — запись в `BackgroundJobsStatusService.ScheduleInfo` |
| Настройки `SourceDocs*` (6 штук) и их проверка | `AdminSettingsService.cs` |
| CLI | `Swimm.API/Cli/SourceDocsCli.cs`: `--source-docs-run [--dry-run]` |
| Тесты | `Swimm.Tests/SourceDocsTests.cs`; поправлены `JobScheduleTests` (список задач) и `AdminSettingsServiceTests` (89 → 95 настроек) |
| Документы | `data-sources-plan.md` §5, `plans/README.md`, `admin-pages/jobs.md`, `admin-pages/settings.md`, `server/db/seed-tables.txt` |

Состояние баз: миграция применена к локальной и **к прод-базе (20.12.2026)**.

**Первый настоящий прогон — 20.12.2026**, руками из профиля ProdAdmin (`--source-docs-run`), по слову
Влада. Итог на проде: 47 соревнований, итоговых протоколов скачано 5 (8,3 МБ, лежат в `inbox/RUS/…`),
`failed` 10, ждут 32. Десять `failed` — не источник, а вход в Azure: `DefaultAzureCredential` на машине
Влада падал на поиске управляемой идентичности и до `az login` не доходил. Склад переведён на
`AzureCliCredential`; пять из десяти ушли в `failed` зря — прогон стартовал на старой сборке (пересборку
не пустил запущенный ProdAdmin). Повторятся сами через `SourceDocsCompetitionGapHours`.
**Не проверено:** вид карточки на `/Admin` и `/Admin/Jobs` глазами на настоящих данных (см. §6, п. 5).

## 3. Чтобы задача заработала по расписанию

1. ~~Роль **Storage Blob Data Contributor** на `swimhubinbox`~~ — выдана входу Влада 20.12.2026.
   (Owner хранилища писать блобы не даёт — нужна именно эта роль.)
2. ~~Миграция `AddSourceDocuments` на прод-базе~~ — применена 20.12.2026.
3. ~~Адрес склада для ProdAdmin~~ — решено 20.12.2026 (Влад): у задачи свой ключ
   `SourceDocs:BlobAccountUrl` (+ `SourceDocs:Container`), значение лежит в `appsettings.ProdAdmin.json`.
   Общий с входящими `Inbox:BlobAccountUrl` задачу больше не включает — иначе в ProdAdmin «настроился» бы и
   обход входящих (`AzureInboxBlobStore`, `DefaultAzureCredential` — вне Azure падает).
4. `SourceDocsEnabled = true` в `/Admin/Settings`. Умолчания: список раз в 24 ч, одно соревнование
   не чаще раза в 24 ч, 5 файлов за прогон, пауза 3 с, фильтр `mad-wave-challenge`.

## 4. Карточка на дашборде — сделана 20.12.2026

Блок «Документы источников» на `/Admin`, описание — п. 13 в `docs/admin-pages/index.md`.

| Что | Где |
|---|---|
| Ответ и правила (счёт по статусам, цвет, причины) | `Swimm.Application/Sources/SourceDocsCard.cs` (`SourceDocsCard`, `SourceDocsCardRules`) |
| Порт | `ISourceDocsCardService` в `Abstractions/ISourceDocs.cs` |
| Сводка из базы | `Swimm.Infrastructure/Services/Sources/SourceDocsCardService.cs`, регистрация в `DependencyInjection.cs` |
| Ручка | `GET /api/admin/dashboard/source-docs` — `DashboardAdminController` |
| Блок | `buildSourceDocsBlock` в `wwwroot/js/admin/dashboard.js`, запрос в `loadStatus()` |
| Тесты | 4 теста `Card_*` / `CardRules_*` в `SourceDocsTests.cs` (всего в файле 49, зелёные) |

Проверено глазами в локальной админке под `utest-admin`: пустое состояние (локальная база — задача
не запускалась) и заполненное — на временных демо-строках в локальной базе, после проверки удалены.
Новых классов Tailwind нет: `npm run css:build` бандл не изменил. Полный прогон тестов после
карточки: 7227 из 7227. **Не проверено:** вид на настоящих данных ProdAdmin.

Заметки разбора (как устроен дашборд) — оставлены для справки:

- Блоки собирает `wwwroot/js/admin/dashboard.js`, функция со списком блоков (рядом с
  `buildCacheBlock(dashCache)`, `window.AdminDashLoglig.build(dashLoglig)`, `buildApiProtectionBlock(dashAp)`).
  Образец проще всего — `buildApiProtectionBlock`: объект
  `{ key, title, href, heroValue, heroSubs, rowNote, metrics: [{ v, label, sub, tone, href }], extraDetailHtml }`.
- Данные блока — своим запросом в `loadStatus()` (`Promise.all`, с `.catch(() => null)`), чтобы сбой
  ронял только этот блок. Образец серверной части — `GET /api/admin/dashboard/loglig`
  (`ILogligDayCardService`, регистрация в `DependencyInjection.cs`).
- Задумано для карточки: новый `GET /api/admin/dashboard/source-docs` (порт в Application,
  реализация в Infrastructure, контроллер — только интерфейс). В ответе: включена ли задача, задан
  ли склад и куда пишет (`ISourceDocumentStore.Describe`), фильтр; по источнику — соревнований,
  итоговых протоколов всего / скачано / ждут / ошибок / пропало; последний прогон (`IJobRunStore`:
  когда, итог, ошибка); до 10 последних `failed` с причиной и до 5 последних скачанных.
  Главная цифра — «скачано / всего»; жёлтый — есть `failed` или склад не задан при включённой задаче.
  Ссылка блока — `/Admin/Jobs`.
- Не забыть: пункт 13 в `docs/admin-pages/index.md`, тест сервиса сводки на InMemory, правило
  `[#hex]/opacity` из корневого `CLAUDE.md` и `npm run css:build`, если появятся новые классы Tailwind;
  пройти `docs/pre-push-rules.md` по диффу. Проверить глазами в локальной админке под `utest-admin`.

## 5. Хвосты и грабли

- **`!protocol-sources/swim4you/`** в корне репозитория — остаток первого, прерванного Владом
  подхода: 26 PDF (54 МБ), `manifest.json` и скрипт `fetch-final-protocols.mjs`. В git не добавлены и
  не должны попасть в коммит. Скрипт заменён задачей. Удалять — только по слову Влада (спрошено,
  ответа не было). Файлы годятся как образцы формата для будущего парсера.
- В `docs/admin-pages/jobs.md`, `settings.md`, `plans/README.md`, `pre-push-rules.md` до этой работы
  уже лежали чужие незакоммиченные правки (другая сессия). При коммите брать только свои куски.
- Фильтр формы на `swim4you.ru/results` (`?category_name=…&year=…`) ответ сервера не меняет —
  отбор только по ключу события (`SourceDocsFilter`).
- Скачивание разрешено только с `swim4you.ru` и `storage.yandexcloud.net` по https
  (`Swim4YouArchiveClient.IsAllowedDownloadUrl`): ссылки со страницы — чужие данные.
- Обход входящих (`--inbox-scan`) смотрит только `ISR/`; файлы задачи лежат в `RUS/…` того же
  контейнера и в `Sys_InboxFiles` не попадают.
- Общая очередь `OutboundPaceGate` — только про loglig; у источника своя пауза
  (`SourceDocsRequestGapMs`).
- Локально без Azure: `SourceDocs__LocalFolder=<папка>` — файлы лягут на диск той же раскладкой.
- Формат PDF 2020–2026 разведан (`data-sources-plan.md` §5.1). Не разведано: 2015–2019 и
  HTML-результаты (у 43 стартов из 47); «Файл-Lenex» есть у одного (Казань 2016). HTML и Lenex
  сейчас только запоминаются как `online-results` / `other`.

## 6. Что дальше, по порядку

Состояние на конец дня 20.12.2026: весь код в `master` (PR #515–#518, последний merge `30a4cc94`),
на прод **не выкачен** — задача живёт только в ProdAdmin. Незакоммиченного по этой работе нет.

1. ~~Карточка на дашборде (§4)~~ — сделана, влита (#515).
2. ~~Вход в Azure с машины Влада~~ — `AzureCliCredential` (#516); ~~свой ключ склада~~ (#517);
   ~~строка «Склад» в «Фактах» карточки на `/Admin/Jobs`~~ (#518).
3. ~~Первый настоящий прогон~~ — сделан из CLI, итог в §2 (скачано 5, `failed` 10, ждут 32).
4. **За Владом:** перезапустить ProdAdmin на свежем `master` и поставить `SourceDocsEnabled = true`
   в `/Admin/Settings`. Пока он не перезапущен, запущенный процесс держит `bin/Debug` — собирать и
   гонять тесты с `--artifacts-path server/.tmp-artifacts-api`.
5. **Не проверено глазами в ProdAdmin:** блок «Документы источников» на `/Admin` на настоящих данных
   и строка «Склад» с адресом `swimhubinbox` на `/Admin/Jobs` (в локальной админке видели только
   «не задан»). После перезапуска — посмотреть; 10 `failed` должны докачаться сами через 24 ч.
   Блок на `/Admin` на настоящих данных Влад видел 20.12.2026 (скриншот: 5 / 47, склад
   `swimhubinbox…/inbox`, 10 `failed` с текстом `ManagedIdentityCredential…`) — это те самые ошибки
   входа из §2, не новые. Строка «Склад» на `/Admin/Jobs` — ещё не смотрели.
6. ~~Разведка формата протоколов~~ — сделана 20.12.2026 на 26 файлах 2020–2026, итог —
   [data-sources-plan.md](data-sources-plan.md) §5.1. Все файлы текстовые, из Splash Meet Manager 11;
   читать по координатам. 2015–2019 не смотрели — образцов нет.
7. HTML-результаты — одна страница посмотрена 21.12.2026 (§5.1): это оглавление со ссылками на PDF
   по дистанциям, результатов в HTML нет; ссылка на Lenex (`results.lxf`) есть, файла нет (404).
8. **Lenex в задаче — код 21.12.2026:** колонка `Sys_SourceCompetitions.LenexStatus`
   (`unknown` / `absent` / `present` / `downloaded`), проверка `results.lxf` запросом HEAD,
   скачивание найденного, строка «Lenex» на карточке дашборда. Миграция `AddSourceLenexStatus`
   применена к локальной базе и **к прод-базе (21.12.2026)** — все 47 соревнований в `unknown`.
   Код в `master` (PR #521). Описание — `docs/admin-pages/jobs.md`, «Lenex».
   Попутно: у прод-базы заведены постоянные правила файрвола `vladdell-work` и `vladdell-home`,
   `auto-vladdell` остался плавающим для телефона — см. `docs/deploy.md`, «не подключаются к базе».
   **Темп на проде (Влад, 21.12.2026):** раз в час, по 2 файла, пауза 10 с — `SourceDocsIntervalHours=1`,
   `SourceDocsPerRun=2`, `SourceDocsRequestGapMs=10000` (записано в `Sys_AdminSettings`). Первый прогон по
   расписанию — 21.12 в 12:34: скачано 5, Lenex проверен у 20 свежих стартов (2021–2026) — нет ни у одного.
   ~~Парсер — следующий шаг~~ — шаги 1 и 2 сделаны 21.12.2026, см. §0.
9. ~~До импорта в базу — решение про дату рождения детей~~ — **решено 21.12.2026 (Влад): хранить
   только год** (⚠ с 23.12.2026 — ещё и закрытое поле, Р147). Что
   писать первым — читалку Lenex или парсер PDF — видно после первых прогонов по счёту Lenex на
   карточке. После скачивания 2015–2019 — досмотреть формат PDF.
