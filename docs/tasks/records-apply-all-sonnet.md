# Задание (Sonnet): кнопка «Применить все (кроме сомнительных)» для рекордов

Контекст: на `/Admin/Import` (таб «Рекорды») обновления справочника применяются по одному
источнику: Fetch на карточке → превью → «Применить выбранное». После чемпионата мира копится
по 200 изменений в четырёх источниках, и Влад попросил одну кнопку: применить всё разом, кроме
сомнительных (решение Влада 07.12.2026). Сегодня то же умеет только CLI `--records-refresh`,
но он пишет и сомнительные.

**Где работать:** worktree `C:\_Proj\swimm-wt-records-apply-all`, ветка
`claude/records-apply-all`. Пути ниже — от его корня. В `C:\_Proj\swimm-project` не ходи,
чужие процессы dotnet не останавливай. Не коммить и не пушь. API не запускай, во внешние
источники не ходи (тесты — на подставных провайдерах).

## Решения (зафиксированы, не пересматривать)

1. **«Сомнительные»** — строки `Suspicious` диффа (сторож правдоподобия `RecordPlausibility`,
   И-20). Обычный Apply их ПИШЕТ и заводит кандидатом в реестр — это остаётся как есть. Новая
   кнопка их **не пишет и кандидатом не заводит**: строка остаётся в базе прежней и висит в
   диффе до ручного Apply с карточки источника.
2. **Порядок — `RecordSources.Order`** (И-13): World Aquatics, потом федерация. Не менять.
3. **Два прохода.**
   - Проход 1 — проверка всех источников (`CheckAllAsync`). Если хоть один не скачался
     (`Diff == null`) — **ничего не применять**, вернуть `Aborted = true` и по источникам
     исход с текстом ошибки. Причина: применить World Aquatics без федерации — откатить
     израильские рекорды.
   - Проход 2 — применение по порядку. `worldrecords`, `wa-masters`, `wa-junior` — диффом из
     прохода 1. Федеральные (`isrorg-age`, `isrorg-masters`) — **перепроверить заново**
     (`CheckAsync`) и применить свежий дифф, но только если `worldrecords` в этом прогоне
     применил хотя бы одну строку (его Apply меняет общую клетку `country/ISR/open`, и дифф
     федерации из прохода 1 устарел); иначе — диффом из прохода 1. Перепроверка федерации
     упала — записать ошибку у источника, идти дальше, в ответе `Warning`: «World Aquatics
     применён, федерация не скачалась — израильские рекорды могли откатиться, повторите».
   - Источник, у которого нечего применять (`AddedCount + ChangedCount == 0`), Apply не зовёт.
4. **Apply** — `ApplyAdded: true, ApplyChanged: true, SkipSuspicious: true`. Защита реестром
   (И-25) работает как раньше.
5. **Запрос синхронный и долгий** (до 5–7 минут), как у существующего `check-all`. Очереди и
   фоновой службы не заводить.
6. **Журнал задач:** как `check-all`, записать прогон в `Sys_JobRuns` под `JobNames.RecordsCheck`
   / `JobTriggers.Manual` (проверка состоялась — ночной джоб не должен повторять её сразу).
   `Success: true`, если не `Aborted`.

## Что уже готово (не переделывать)

- `Swimm.Application/Abstractions/IRecordSourceCheckService.cs`, реализация
  `Swimm.Infrastructure/Services/RecordSourceCheckService.cs` (`CheckAsync`, `CheckAllAsync`,
  `ApplyAsync` — ставит `AppliedAt`, отклоняет перекрытый дифф).
- `Swimm.Infrastructure/Services/RecordDiffService.cs` — `ApplyAsync` (фильтр защищённых,
  `AddIssueCandidatesAsync`, `IssueKey`).
- `Swimm.Application/Dtos/RecordSourceDtos.cs` — `RecordDiffApplyRequest`,
  `RecordDiffApplyResult`, `RecordSourceCheckResultDto`.
- `Swimm.API/Controllers/RecordsImportController.cs` — `check-all` (образец ручки и записи в
  `Sys_JobRuns`).
- `Swimm.API/Pages/Admin/Import.cshtml` (кнопка `rs-check-all-btn`, строка 330) и
  `wwwroot/js/admin/import.js` (обработчик `rs-check-all-btn`, ~строка 769) — образец.
- Тесты: `Swimm.Tests/RecordSourceCheckServiceTests.cs` (подставные провайдеры, своё время);
  тесты `RecordDiffService` найди grep'ом по `ApplyAsync`.
- CLI `Swimm.API/Cli/RecordsCli.cs` (`--records-refresh`) — не менять.

## Шаги

1. **DTO.** `RecordDiffApplyRequest` — необязательный последний параметр
   `bool SkipSuspicious = false`. `RecordDiffApplyResult` — `int SkippedSuspicious = 0`.
   Новые записи:
   `RecordApplyAllSourceResult(string Source, string Outcome, string? Error, int Added, int Changed, int Applied, int SkippedSuspicious, int CandidatesCreated, int ProtectedCount)`
   (`Outcome`: `applied` | `nothing` | `failed` | `not-applied`) и
   `RecordApplyAllResult(bool Aborted, string? Warning, IReadOnlyList<RecordApplyAllSourceResult> Sources)`.
2. **`RecordDiffService.ApplyAsync`.** После фильтра защищённых: при `SkipSuspicious` убрать из
   `toApply` строки, чей ключ (тот же `IssueKey`: 8 осей + время) есть в `cached.Suspicious`;
   число — в `SkippedSuspicious` (и в раннем возврате «нечего применять» тоже). Кандидаты
   заводятся только по реально применённым — это уже так.
3. **`IRecordSourceCheckService.ApplyAllAsync(CancellationToken)`** → `RecordApplyAllResult`,
   по решениям 2–4. Федеральные источники — приватный набор из двух констант `RecordSources`.
4. **Ручка** `POST /api/admin/records/apply-all` в `RecordsImportController` (те же атрибуты и
   защита, что у `check-all`), решение 6; `_logger.LogInformation` с именем админа и итогом.
   Строка в `Pages/Admin/Shared/ApiCatalog.cs` рядом с записью `check-all`, если она там есть.
5. **Страница.** Рядом с «🔎 Проверить все источники» — кнопка
   `rs-apply-all-btn` «✅ Применить все (кроме сомнительных)», класс `admin-btn admin-btn-ghost
   text-sm` (новых Tailwind-классов не вводить — только уже встречающиеся в `Import.cshtml` /
   `import.js`). По клику — `confirm`: «Скачать все источники и применить изменения по
   порядку: World Aquatics, затем федерация. Сомнительные строки не применяются. До 7 минут.
   Продолжить?». На время запроса обе кнопки неактивны, в `rs-check-all-status` — «применяю…».
   Итог — в том же статусе построчно: `источник: применено N` + «пропущено сомнительных M»
   (если > 0) + «защищено K» (если > 0); `failed` — текст ошибки; `Aborted` — «Ничего не
   применено: <источник> не скачался — <ошибка>»; `Warning` — отдельной строкой. Если были
   пропущенные сомнительные — строка «Сомнительные остались в диффе: открой карточку
   источника (Fetch) и реши глазами». После ответа обновить свежесть карточек тем же вызовом,
   что делает обработчик `check-all`. Текст из ответа — через экранирование.
6. **Документы.** `docs/admin-pages/import.md` — раздел про кнопку (что делает, порядок, что
   сомнительные не пишутся и где их потом применить, прерывание при упавшем источнике);
   там же напомнить правило 11 `docs/pre-push-rules.md` (после боевого прогона — файлы
   источников в `!records-sources/`).

## Тесты (обязательно)

- `RecordDiffService`: `SkipSuspicious` — сомнительная строка не записана, кандидат не создан,
  `SkippedSuspicious == 1`, остальные записаны; без флага поведение прежнее.
- `ApplyAllAsync`: порядок применения = `RecordSources.Order`; упавший источник в проходе 1 →
  `Aborted`, в базе ничего не изменилось; федерация перепроверяется, когда `worldrecords`
  применил строки, и не перепроверяется, когда нет (счётчик вызовов подставного провайдера);
  упавшая перепроверка федерации → `Warning`, остальные применены; источник без изменений →
  `nothing`; `AppliedAt` проставлен у применённых проверок.

## Проверка

```bash
cd /c/_Proj/swimm-wt-records-apply-all
dotnet build server/Swimm.sln
dotnet test server/Swimm.Tests        # весь набор зелёный
git status --short                    # admin.min.css в списке быть не должно
```

## Footguns

- Дифф живёт в `IMemoryCache` по `DiffId`; `ApplyAsync` сервиса проверок отклоняет дифф, после
  которого источник перепроверили, — поэтому федерацию применяй именно свежим диффом.
- Clean Architecture: контроллер знает только `Swimm.Application`.
- `RecordDiffApplyRequest` — позиционная запись, её создают в нескольких местах: новый параметр
  только в конец и с умолчанием.
- `node_modules` в worktree нет — бандл CSS не пересобирается, так и надо.

## Вне скоупа (не делать)

- Менять обычный Apply, CLI, порядок источников, правила правдоподобия, реестр спорных.
- Прогон по странам (`worldrecords-countries`).
- Фоновые службы, миграции, клиент витрины.
- Коммиты, push, PR.

## Отчёт

Что сделано по шагам, число тестов, раздел **«Отклонения»**.
