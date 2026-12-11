# И1: журнал папки Azure — `Sys_InboxFiles`, обход `inbox/ISR`, выключатель

**Постановка 11.12.2026.** Исполнитель — Sonnet. Рабочая папка —
`C:\_Proj\swimm-project\.claude\worktrees\rows-night-flag`, ветка `claude/inbox-i1` (уже создана от
`origin/master` = `7d707510`). Все команды — из этой папки, в основной чекаут `C:\_Proj\swimm-project` не ходить.
**Не коммитить и не пушить** — дифф принимает основной чат. В Azure и в прод-базу не ходить вовсе.

## Контекст

План [`docs/plans/azure-inbox-plan.md`](../plans/azure-inbox-plan.md) — прочитать §1, §1-бис, §2, §4, §9, §10.
Друг Влада руками кладёт PDF в Azure Blob (`swimhubinbox`, контейнер `inbox`, папки
`ISR/<yyyyMMdd>_comp<compID>_loglig<id>_<название>/`). Этап И1 (Влад разморозил 11.12.2026): прод умеет
**прочитать папку и записать журнал** — что лежит, что новое, что дубль. Файлы в И1 **никуда не импортируются**:
ни стартлист, ни результаты, ни таканон (это И2/И4). Выключатель по умолчанию **выключен** (Влад: «параметр смотреть
в папках — false»).

## Решения (зафиксированы, не пересматривать)

1. **Выключатель** — настройка `AzureInboxScanEnabled`, bool, умолчание `false`, в реестре `AdminSettingsService`
   (группа и вид — как у соседних фоновых выключателей, например `LogligRowsNightEnabled`). Константа ключа и чтение —
   в `Swimm.Application/Inbox/InboxScanRules.cs`. Выключено — обход не заходит в Blob вообще.
2. **Отдельной задачи и своего расписания нет** (план §10, В-3). Обход — хвост существующих слотов в
   `CompetitionDiscoveryBackgroundService`: в конце захода слота `results-auto` (рядом с `RunSplitProbeAsync`, тем же
   приёмом «хвост к итогу») и в конце захода обхода `start-list`. Итог обхода дописывается в строку итога прогона
   (` | папка: новых 2, дублей 1, отказов 0`); при выключенном `AzureInboxScanEnabled` хвост пустой. Сбой обхода
   (Blob недоступен, нет прав) **не роняет** заход: ловится, пишется Warning и хвост ` | папка: сбой — <первая строка>`.
3. **Порт хранилища** — `Swimm.Application/Abstractions/IInboxBlobStore.cs`:
   `bool IsConfigured`, `ListAsync(prefix, ct)` → список `InboxBlob(Path, ETag, Size, LastModifiedUtc)`,
   `OpenReadAsync(path, ct)` → `Stream`. Только чтение, записи и удаления в порту нет.
   Реализация `Swimm.Infrastructure/Services/Inbox/AzureInboxBlobStore.cs`: пакет `Azure.Storage.Blobs` (добавить в
   `Swimm.Infrastructure.csproj`; `Azure.Identity` уже есть), `BlobContainerClient(new Uri($"{accountUrl}/{container}"),
   new DefaultAzureCredential())`. Настройки из конфигурации: `Inbox:BlobAccountUrl` (пусто по умолчанию в
   `appsettings.json`) и `Inbox:Container` (умолчание `inbox`). Пустой `BlobAccountUrl` → `IsConfigured = false`,
   обход возвращает «папка не настроена» и в сеть не идёт. Ключей и SAS в конфиге нет — только адрес.
4. **Таблица `Sys_InboxFiles`** (сущность `Swimm.Domain/Entities/InboxFile.cs`, конфигурация — в
   `InboxConfigurations.cs` рядом с `InboxKey`, миграция через `/db-migrate`-порядок из корневого `CLAUDE.md`,
   `--context SwimmDbContext`). Одна строка на версию файла:
   `Id`, `Path` (≤1024), `ETag` (≤128), `ContentHash` (SHA-256 hex, 64; null у отказа до чтения), `Size` (long),
   `BlobLastModifiedAt`, `SeenAt`, `Country` (3), `OrgCompId` (int?), `LogligId` (int?), `Kind` (≤32, null — тип в И1
   не распознаём), `Status` (≤32), `Note` (≤1000), `JobRunId` (int?, без FK, если у журнала прогонов нет удобного id —
   оставить null и не изобретать). Индексы: уникальный `(Path, ETag)`; обычные по `ContentHash` и по `OrgCompId`.
   CHECK на `Status` со списком из п.5 (смотри, как сделан `CK_Sys_DiscoveredCompetitions_AutoPullVerdict`).
   Sys_-таблица: `swimm_ro` её не видит, в `server/db/seed-tables.txt` — в ту же секцию, что `Sys_InboxKeys`
   (в прод-наполнение не едет). Если `02-grants.sql` раздаёт права `swimm_rw` по списку таблиц — дописать.
5. **Статусы** — константы `InboxFileStatuses` в `Swimm.Application/Inbox/`: `new`, `done`, `skipped-duplicate`,
   `waiting-human`, `failed` (все пять — в CHECK; И1 пишет только `new`, `skipped-duplicate`, `failed`).
6. **Правила обхода** — чистые функции в `Swimm.Application/Inbox/` (без I/O, под юнит-тесты):
   - `InboxPathRules.Parse(path)` → страна (первый сегмент, ровно 3 латинские буквы, в верхний регистр), папка,
     `OrgCompId` из `comp(\d+)`, `LogligId` из `loglig(\d+)` в имени папки (оба необязательны), имя файла.
     Файлы `_итог.txt`, `_readme.txt` и любые с именем на `_` — служебные, в журнал не идут. Путь без папки
     соревнования (файл прямо в `ISR/`) — не идёт. В И1 обходим только префикс `ISR/`.
   - `InboxFileRules`: размер > 20 МБ → `failed` «больше 20 МБ» (файл не читаем); первые байты не `%PDF-` →
     `failed` «не PDF»; пустой файл → `failed`.
   - Решение по версии: `(Path, ETag)` уже в журнале → пропуск без записи; иначе читаем, считаем SHA-256;
     тот же `ContentHash` уже есть у строки со статусом не `failed` (под любым путём) → `skipped-duplicate`
     с `Note` «тот же файл: <путь первой>»; иначе `new`.
   - Потолок: не больше `InboxScanRules.MaxNewPerScan = 50` новых записей за обход (защита §1 «N файлов в час»);
     остальное — в следующий заход, в хвост итога дописать «ещё ждут N».
7. **Сервис** — порт `IInboxScanService` (`ScanAsync(bool dryRun, ct)` → `InboxScanReport(Configured, Listed, New,
   Duplicates, Failed, Deferred, Lines)`), реализация `Swimm.Infrastructure/Services/Inbox/InboxScanService.cs`
   (`SwimmDbContext`, `IInboxBlobStore`, `TimeProvider`). `dryRun` — ничего не пишет, но читает и считает.
   Файл в Blob **никогда не трогаем** (ни меток, ни переноса).
8. **CLI** — `--inbox-scan [--dry-run]` рядом с `--inbox-key-*` в том же месте `Program.cs`/CLI-обработчика:
   печатает отчёт построчно. Работает и при `AzureInboxScanEnabled=false` (ручной запуск — явная воля).
9. **UI нет.** Ни страницы, ни карточки на `/Admin/Jobs`, ни правок `/api/inbox/status`. Настройка видна в
   `/Admin/Settings` через реестр — этого достаточно.
10. Файлы мелкие, одна роль на файл; комментарии по-русски, идентификаторы по-английски — как в соседних файлах.

## Тесты (`Swimm.Tests`, паттерны — `InboxKeyRulesTests`, `InboxServiceTests`)

- `InboxPathRulesTests`: пример из плана (`ISR/20261210_comp16929_loglig16322_גביע קרן טנדלר/x.pdf`), папка без
  `comp`, служебные файлы, файл без папки, страна в нижнем регистре, чужой префикс.
- `InboxFileRulesTests`: 20 МБ ровно / на байт больше, не PDF, пустой.
- `InboxScanServiceTests` (InMemory + поддельный `IInboxBlobStore`): новый файл → `new`; повтор обхода → 0 записей;
  тот же путь с новым ETag и новым содержимым → вторая строка `new`; то же содержимое под другим именем →
  `skipped-duplicate`; новый ETag при том же содержимом → `skipped-duplicate`; не PDF → `failed`, и такой же файл
  позже дублем `failed`-строки не считается; `dryRun` ничего не пишет; не настроено → `Configured=false`, список не
  зовётся; потолок 50.
- Тест выключателя: при `AzureInboxScanEnabled=false` хвост пустой и `IInboxBlobStore` не вызывается (вынести решение
  «звать ли обход» в `InboxScanRules`, чтобы тестировать без фоновой службы).
- ⚠ InMemory не видит CHECK Postgres: список статусов в CHECK сверить глазами с `InboxFileStatuses` и добавить тест,
  что строка CHECK в конфигурации содержит каждый статус (как сделано для вердиктов results-auto, если такой тест есть).

## Доки (часть готовности)

- `docs/plans/azure-inbox-plan.md`: шапка и строка И1 в §9 — «код готов 11.12.2026», новый подраздел «Как сделано
  (И1)» после §4: таблица, статусы, где вызывается, `AzureInboxScanEnabled`, `Inbox:BlobAccountUrl`, CLI. Отдельной строкой
  «**Ещё не сделано на проде**: managed identity у `swimhub`, роль Storage Blob Data Reader на `swimhubinbox`,
  настройка `Inbox__BlobAccountUrl`, миграция» — их делает основной чат.
- `docs/admin-pages/settings.md` — строка про `AzureInboxScanEnabled`.
- `docs/admin-notes/job.results-auto.md` и `job.start-list.md` — одно предложение про хвост «папка».
- Пройти `docs/pre-push-rules.md` по диффу и сделать, что он требует.

## Готово, когда

- `dotnet build server/Swimm.sln` — 0 ошибок; `dotnet test server/Swimm.sln` — всё зелёное, число тестов в отчёте.
- Миграция создана и применена к ЛОКАЛЬНОЙ базе (`\d "Sys_InboxFiles"` показывает индексы и CHECK).
- `dotnet run --project server/Swimm.API --no-build -- --inbox-scan --dry-run` локально печатает «папка не настроена»
  и выходит с кодом 0.
- В отчёте: список созданных/изменённых файлов, что НЕ сделано, любые отступления от решений и почему, вывод
  `git status --short` по своим путям.

Развилка, которой нет в решениях, — не выбирать молча: сделать самый простой вариант и вынести в отчёт отдельным
пунктом «решил сам».
