# Шаг Ч: уборка недостижимых веток забора loglig (интервалы, Full-режимы, вечернее окно)

**Постановка 11.12.2026.** Исполнитель — Sonnet. Рабочая папка —
`C:\_Proj\swimm-project\.claude\worktrees\rows-night-flag`, ветка `claude/loglig-cleanup-ch` (уже создана от
`origin/master` = `cf5ab6c6`). Все команды — из этой папки, в основной чекаут `C:\_Proj\swimm-project` не ходить.
**Не коммитить и не пушить** — дифф принимает основной чат.

## Контекст

План [`docs/plans/loglig-week-budget-plan.md`](../plans/loglig-week-budget-plan.md) §8: с 12.2026 заборы loglig
(start-list, results-auto) на всех трёх уровнях идут по правилам прежнего уровня 1 — слоты по часам Израиля, только
общий лист SL, results-auto без шагов после импорта. Прежний режим «как до 10.12» (интервалы от прошлого забора,
Full SL, Full-скоуп results-auto, вечернее окно с почасовым шагом) оставлен в коде недостижимым за флажком
`LogligLevels.GentlePulls => true` и параметром `StartListSweepOptions.Intervals`. Этапы 1–3 плана на проде; этот
шаг убирает мёртвое. **Поведение фона не меняется** — это чистое удаление.

## Решения (зафиксированы, не пересматривать)

1. `LogligLevels.GentlePulls` удаляется; везде, где на него смотрят, остаётся ветка «true».
2. `StartListSweepOptions`: удаляются параметр `Intervals`, `Standard`, `IsGentle`, `RetiredKeys`, параметры и ключи
   интервалов (`NearDays`, `FarIntervalHours`, `NearNoSeedIntervalHours`, `NearSeededIntervalHours`,
   `StartDayIntervalHours`, `RetryAfterErrorHours` и их `*Key`, `TimeSpan`-свойства). Остаются тихие часы, `Level`,
   `L1WindowDays`, три строки слотов. `EffectiveNearDays` удаляется — вызовы берут `L1NearDays`. `Window(daysAhead)` —
   всегда `Math.Min(Math.Max(1, daysAhead), L1WindowDays)`.
3. **Имена `L1*` и ключи настроек `StartListL1*`, `ResultsAutoL1*` НЕ переименовывать** — ключи лежат в прод-базе.
4. `StartListSweepRules`: удаляются `NearDays`, `FarInterval`, `NearNoSeedInterval`, `NearSeededInterval`,
   `StartDayInterval`, `RetryAfterError`, `Slack`, `Interval(...)`, `EffectiveInterval(...)` и интервальные хвосты в
   `Decide` и `NextDueAt`. Вызов без опций = `StartListSweepOptions.Default` (было `Standard`). Вердикт
   `OutOfLevelWindow` **остаётся** — он достижим (окно обхода 14 дней, окно слотов 3).
5. `StartListModes` (класс и настройка `StartListMode`) удаляется целиком. Фоновый обход
   (`StartListScheduleService.RunAsync`) всегда передаёт `SheetOnly: true, SheetDaysFromFederation: true`.
   **`StartListPullOptions` и сам `StartListPullService` не трогать**: полный забор (`SheetOnly: false`) остаётся у
   ручной кнопки «Затянуть» и CLI.
6. `ResultsAutoScopes` (класс и настройка `ResultsAutoScope`) удаляется. В `ResultsAutoImporter` флаг «полный скоуп»
   в `StepSettings` удаляется вместе с кодом этого файла, достижимым только через него. Текст заметки итога
   переезжает в `ResultsAutoLevelRules`:
   `public const string PostImportSkippedText = "пропущено — шаги после импорта на :2053 фон не ведёт (их берёт ночная очередь)";`
   Сервисы шагов (зачёт, промежуточные, игроки, пол), которыми пользуются ручной чек-лист и ночь, **не удалять**,
   даже если из `ResultsAutoImporter` на них не останется ссылок.
7. `ResultsAutoTickWindow` (класс, настройка `ResultsAutoFromLocalHour`, `ResultsAutoTickWindowTests`) удаляется;
   в `CompetitionDiscoveryBackgroundService` остаётся только ветка слотов (без `if`), в
   `BackgroundJobsStatusService` — расчёт по слотам.
8. `IResultsAutoService.RunTickAsync` не удалять, если у него остаются вызовы вне удаляемой ветки (ручной «Запустить»,
   CLI). Если не остаётся ни одного — оставить как есть и написать об этом в отчёте.
9. `LogligLevels.RetiredSettings` остаётся, но в нём один ключ — шаг results-auto
   (`JobNames.Get(JobNames.ResultsAuto).IntervalKey`): описание задачи в `JobNames` общее и ключ убрать нельзя, а фон
   его не читает. `RetiredNote` остаётся. Комментарий у набора переписать под это.
10. Из реестра `AdminSettingsService` убираются записи удалённых ключей: шесть интервалов start-list,
    `StartListMode`, `ResultsAutoScope`, `ResultsAutoFromLocalHour`. **Строки в базе не удалять**, миграций и SQL нет:
    осиротевшие строки `Sys_Settings` безвредны. Проверь по коду, что `/Admin/Settings` и
    `BackgroundJobsStatusService` не падают на ключе из базы, которого нет в реестре; если падают — не чини молча,
    напиши в отчёте.
11. `LogligForecastService`, `LogligForecastRules`, `LogligLevelCost`, `LogligLevelParams`: ветки `gentle == false` /
    «уровень 2 как было» удаляются, локальные `gentle` — тоже.
12. Комментарии, где сказано «недостижимо до уборки (шаг Ч)», «прежний уровень 2 … до уборки», переписать в настоящем
    времени: что есть сейчас, без истории про флажок. Стиль файлов — русская проза, английские идентификаторы.

## Что уже готово (не переделывать)

- Правила слотов: `StartListSweepRules.SlotsFor`, `LocalHourSlots`, `ResultsAutoLevelRules` — рабочий код, менять
  только там, где он ветвится по `IsGentle` / `GentlePulls`.
- Потолок дня, счётчик, ночная очередь (`Mapping/LogligBudget/`, `Services/LogligBudget/`, `Services/LogligNight/`) —
  не трогать.

## Шаги

Карта мест (найдена grep-ом 11.12, перепроверь своим):

| Файл | Что |
|---|---|
| `server/Swimm.Application/Mapping/LogligLevels.cs` | убрать `GentlePulls`; `RetiredSettings` — п. 9; шапку-комментарий |
| `server/Swimm.Application/Mapping/StartListSweepOptions.cs` | п. 2; `Keys` — только тихие часы и `L1WindowDays`; `From` |
| `server/Swimm.Application/Mapping/StartListSweepRules.cs` | п. 4; таблицу «Уровень 2» из шапки убрать |
| `server/Swimm.Application/Mapping/StartListModes.cs` | удалить файл |
| `server/Swimm.Application/Mapping/ResultsAutoScopes.cs` | удалить файл |
| `server/Swimm.Application/Mapping/ResultsAutoTickWindow.cs` | удалить файл |
| `server/Swimm.Application/Mapping/ResultsAutoLevelRules.cs` | константа п. 6; комментарий |
| `server/Swimm.Application/Mapping/LogligForecastRules.cs`, `LogligLevelCost*.cs`, `LogligLevelParams.cs` | п. 11 |
| `server/Swimm.Application/Dtos/LogligStartListDtos.cs`, `StartListPullReport.cs` | ссылки на `StartListModes` в комментариях |
| `server/Swimm.Infrastructure/Services/StartListScheduleService.cs` | п. 5; `options ?? Default`; стоимость строки плана — `federationDays` |
| `server/Swimm.Infrastructure/Services/StartListPullService.Pdf.cs` | только ссылка на `StartListModes` (комментарий/подпись) |
| `server/Swimm.Infrastructure/Services/LogligForecastService.cs` | п. 11 |
| `server/Swimm.Infrastructure/Services/AdminSettingsService.cs` | п. 10 |
| `server/Swimm.API/BackgroundServices/CompetitionDiscoveryBackgroundService.cs` | п. 7; шапку-комментарий про `StartListIntervalHours`/`ResultsAutoIntervalHours` поправить по факту |
| `server/Swimm.API/Services/ResultsAutoImporter.cs` | п. 6 |
| `server/Swimm.API/Services/BackgroundJobsStatusService.cs` | переключатели режимов `StartListMode`/`ResultsAutoScope` и окно — убрать; `RetiredKeys` → `RetiredSettings` |
| `server/Swimm.API/wwwroot/js/admin/*.js`, `Pages/Admin/**` | grep по `StartListMode`, `ResultsAutoScope`, `ResultsAutoFromLocalHour`, `Full SL`, `One SL`, `One PDF` — убрать мёртвое |
| `docs/admin-pages/jobs.md`, `docs/admin-notes/*.md` | убрать описания удалённых режимов и настроек, написать как есть сейчас |

Порядок: Application → Infrastructure → API → тесты → доки. Собирай после каждого слоя.

## Тесты (обязательно)

Новых правил нет — новых тестов не нужно. Работа с существующими (`server/Swimm.Tests`):

- Удалить: `ResultsAutoTickWindowTests.cs`; тесты интервалов в `StartListSweepRulesTests.cs`,
  `StartListSweepOptionsTests.cs`, `StartListSweepLevel1Tests.cs` (те, что проверяют `Interval`, шаг 3/6/24 ч, повтор
  после ошибки, `Standard`, `IsGentle`), строку со `Standard` в `LogligLevelCostTests.cs`, проверки
  `GentlePulls`/`RetiredKeys` в `LogligLevelRulesTests.cs`, случаи режимов в `StartListPullServiceSheetOnlyTests.cs`
  и `LogligForecastRulesTests.cs`.
- **Не удалять тест целиком, если он проверяет общее поведение** (вне окна, старт начался, ждёт loglig-id, тихие
  часы, `DetailsDue`, `IsSeeded`, `HasStarted`), а интервальным был только способ вызова: переведи его на
  `StartListSweepOptions.Default` и поправь ожидание под слоты. Каждый такой перевод перечисли в отчёте.
- `LogligLevelRulesTests`: тест на `RetiredSettings` — ровно один ключ (шаг results-auto).
- Тесты `StartListPullService*` на полный забор (`SheetOnly: false`) остаются — это ручной путь.

## Проверка

```bash
dotnet build server/Swimm.sln
dotnet test server/Swimm.sln
grep -rnE "GentlePulls|IsGentle|StartListModes|ResultsAutoScopes|ResultsAutoTickWindow|RetiredKeys|StartListSweepOptions\.Standard|Intervals:|EffectiveNearDays|шаг Ч|до уборки" server docs/admin-pages docs/admin-notes --include=*.cs --include=*.js --include=*.cshtml --include=*.md | grep -vE "/bin/|/obj/|Migrations/"
```

Сборка без новых предупреждений, все тесты зелёные (до работы — запиши число тестов, в отчёте дай «было / стало /
удалено»), grep пуст. Если менялись Tailwind-классы в `Pages/Admin` — `cd server/Swimm.API && npm run css:build`.

## Footguns

- `MSB3027 … Swimm.API.dll is locked` — жив чей-то `dotnet run` этого worktree; чужие процессы не убивать, собрать с
  `--configuration Release`.
- Два `DbContext` — здесь не нужны: миграций в задаче нет. Появилось желание сделать миграцию — стоп, это ошибка.
- `Swimm.Application` не ссылается на Infrastructure.
- Не пиши в Admin-разметке `[#hex]/opacity`.

## Вне скоупа (не делать)

- `docs/plans/**` — план правит основной чат.
- Переименование `L1*`, ключей настроек, `ResultsAutoLevelRules`.
- `StartListPullService` и `StartListPullOptions`, ночная очередь, бюджет дня, счётчик.
- Удаление строк настроек из баз, любые SQL и миграции.
- Рефакторинг «заодно», дробление больших файлов.
- Коммиты, push, PR.

## Отчёт

Список изменённых и удалённых файлов; число тестов было/стало; переведённые тесты; раздел «Отклонения» (всё, что
сделано не по пунктам выше, и почему); ответы на п. 8 и п. 10.
