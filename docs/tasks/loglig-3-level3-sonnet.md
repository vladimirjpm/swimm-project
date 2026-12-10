# Задание Sonnet: этап 3 — уровень 3: промежуточные по пробе и повторная сверка смены клуба

**Поставлено 10.12.2026.** Статус работы — только в `docs/plans/loglig-week-budget-plan.md`, не здесь.

## 1. Контекст

Запросы к `loglig.com:2053` ограничены дневным потолком (уровни 1 / 2 / 3 = 30 / 60 / 80 в сутки). Этапы 1, 2а
(проба «есть ли промежуточные») и 2б (ночная очередь `Sys_LogligNightQueue`, шаги ночи) — в master. Этап 3 добавляет
два последних шага ночи, оба только на уровне 3: затягивание промежуточных порциями там, где проба ответила «есть»,
и повторную сверку старых кандидатов смены клуба.

**Главный документ — спецификация [`docs/plans/loglig-3-level3-spec.md`](../plans/loglig-3-level3-spec.md).
Прочитай её целиком до первой правки.** Затем — код этапа 2б как образец (раздел 3): новый шаг делается «как
`LogligNightHeatPagesStep`», а не с нуля. Общий план — `docs/plans/loglig-week-budget-plan.md`.

## 2. Решения (зафиксированы, не пересматривать)

Влад, 10.12.2026: «этап 3 по твоим рекомендациям» — все пять вопросов спецификации §9 приняты как предложено:

1. (3-1) Отрезки пишутся и показываются **по мере прихода**: каждая ночь доклеивает прочитанные дисциплины сразу.
2. (3-2) В очередь попадают соревнования с последним импортом за **30 дней**; старое — ручной кнопкой / CLI.
3. (3-3) Если прочитаны **все** дисциплины и отрезков нет ни в одной — `LogligHasSplits = false` всем дням прогона.
4. (3-4) Повторная сверка клуба: кандидат не чаще раза в **7 дней**, старейшая сверка первой.
5. (3-5) Порядок: промежуточные раньше повторной сверки (порядок строк таблицы).

Остальное — спецификация §3: промежуточные — элемент той же очереди с видом `splits`; все запросы элемента, включая
сетку дисциплин, — под целью `Loglig2053Rows.Splits`; ручная кнопка «Промежуточные» и CLI `--attach-splits` не
меняются; числа таблицы не меняются (0 / 0 / 40 и 0 / 0 / 2).

## 3. Что уже готово (не переделывать) — имена сверены с кодом 10.12

- Шаги ночи: порт `ILogligNightStep { string Row; Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct); }`
  (`Swimm.Application/Abstractions/ILogligNightStep.cs`), реализации в
  `Swimm.Infrastructure/Services/LogligNight/` — образец `LogligNightHeatPagesStep.cs` (план → порция → запись
  итога элемента), помощник `LogligNightItems` (`LiveAsync`, `RecordAsync`, `Target`), исход `LogligNightOutcome`.
- Раннер `Swimm.API/Services/LogligRowsNightRunner.cs`: сам берёт шаги по `ILogligNightStep.Row` в порядке таблицы,
  сам ставит пометку цели и наблюдение отказа (`Loglig2053Stop`), сам считает `RoomAsync`. Какие строки ведёт
  ночь — множество `LogligNightRules.Rows`; минимальный остаток — `LogligNightRules.MinRoom`; выключатель шага —
  `LogligNightRules.OffBy`; подписи — `LogligNightRules.Label`. Новый шаг = класс + регистрация в DI + строки в этих
  правилах.
- Очередь: сущность `LogligNightItem`, `LogligNightQueueRules` (состояния, `ReadPages` / план в `PagesJson`),
  `LogligNightQueueService` (`ILogligNightQueue`: постановка `EnqueueAsync`, счёт `CountsAsync`). CHECK на `Kind` —
  в `Data/Configurations/Loglig2053Configurations.cs` (сейчас `heat-pages`, `gender-card`, `scale`).
- Стоп по отказу: `Loglig2053Stop.Requested` / `Reason`; сервисы, глотающие сетевые ошибки, смотрят на него.
- Бюджет: `ILoglig2053Budget.RoomAsync(row, ct)`, `Loglig2053Rows.Splits` и `ClubRepeat` (пометка «этап 3» — снять),
  `Loglig2053Purpose`.
- Промежуточные: `ISplitSourceProvider` / `LogligSplitSourceProvider` (`Swimm.Parsing/Discovery/`),
  `ISplitAttachService` / `SplitAttachService`, `SplitAttachMatcher`, `SplitAutoAttachService`, `SplitAutoAttachRules`.
  ⚠ Infrastructure не ссылается на `Swimm.Parsing`: источник зовётся через порт из Application (как
  `ILogligSplitProbeSource` в этапе 2а).
- Проба: `Competitions.LogligHasSplits` / `LogligSplitsProbedAt`, `LogligSplitProbeCandidates` (дни одного прогона).
- Смена клуба: `ISwimmerClubLogligCheckService.CheckPendingAsync(scope, …, maxRequests)`, `SwimmerClubCheckScope`
  (`Unchecked`, `AllPending`) в `Dtos/SwimmerClubDtos.cs`, шаг-образец `LogligNightClubNewStep.cs`.
- Админка: раскрывашка «Ночная очередь :2053» (`jobs-loglig-night.js`, `LogligNightQueueAdminController`), CLI
  `LogligNightCli.cs`, прогноз `LogligForecastRules.NightWork`.

Где спецификация называет имя иначе, чем код, — прав код; расхождение одной строкой в «Отклонениях».

## 4. Шаги

Порядок — спецификация §11; после каждого шага решение собирается и тесты зелёные.

1. Миграция `LogligNightQueueSplits`: `splits` в CHECK на `Kind`; применить к локальной базе.
2. Правила `LogligSplitsNightRules` + постановка элементов `splits` в `LogligNightQueueService` (спецификация §4).
3. Источник порциями: `PlanAsync`, `FetchPortionAsync` у `ISplitSourceProvider`; общий код чтения одной дисциплины
   вынести, `FetchAsync` ведёт себя как раньше (§5).
4. `ISplitAttachService.AttachSourceAsync`; `AttachAsync` = `FetchAsync` + `AttachSourceAsync`, поведение прежнее (§5).
5. Шаг `LogligNightSplitsStep` + строки в `LogligNightRules` + DI (§5), включая «все пусты → `LogligHasSplits = false`».
6. Повторная сверка: `SwimmerClubCheckScope.Repeat`, `SwimmerClubRepeatRules`, шаг `LogligNightClubRepeatStep` (§6).
7. Уровни и подписи: пометки «этап 3» у строк таблицы, `LogligLevels.Hint` уровня 3, подпись шага 9 на
   /Admin/Competitions, прогноз ночи, `--loglig-night --dry-run` (§7).
8. Справки и документы (§7), отметка шага 3 в `loglig-week-budget-plan.md` §11.

Файлы — маленькие, одна роль на файл (~150 строк); в большие существующие сервисы новое не дописывать, выносить.

## 5. Тесты (обязательно)

Список — спецификация §8. Образцы: `LogligNightStepsTests`, `LogligNightQueueRulesTests`,
`LogligNightQueueServiceTests`, `LogligNightQueuePgTests` (настоящий Postgres, с пропуском без базы),
`LogligRowsNightRunnerTests`, `SplitAttachServiceTests`, `SwimmerClubLogligCheckServiceTests`. В тестовых файлах
нет глобального `using Xunit;`. Старые тесты, противоречащие новому поведению, правь, не удаляй.

## 6. Проверка

```bash
dotnet build server/Swimm.sln
dotnet test server/Swimm.sln --no-build
dotnet ef database update --project server/Swimm.Infrastructure --startup-project server/Swimm.API --context SwimmDbContext
docker exec swimm-postgres psql -U swimm -d swimm -c '\d "Sys_LogligNightQueue"'
dotnet run --project server/Swimm.API --no-build -- --loglig-night --dry-run
```

`--dry-run` — без единого сетевого запроса. В отчёте — точные числа тестов и вывод `--dry-run`.

## 7. Footguns

- **К loglig НЕ ходить.** Никаких живых запросов к `loglig.com` — ни из тестов, ни из CLI без `--dry-run`, ни curl.
  Сеть — только фейками и существующими фикстурами PDF.
- **ProdAdmin и прод-база — запрещены.** Только Development и локальная база (порт хоста 5445).
- Не поднимай API с включёнными фоновыми службами (`BackgroundJobs__Enabled=false`, если нужен запуск).
- Локальные настройки (`Sys_AdminSettings`) менять только на время проверки и вернуть как были; сказать в отчёте.
- Два DbContext: команды EF — с `--context SwimmDbContext`.
- Доклейка пишет ТОЛЬКО `Results.TimeSplit` и `RelayMembers.SplitTime` в существующие строки — ничего не создаёт
  и не удаляет. Новый путь порциями обязан сохранять это свойство.
- Build-lock (`MSB3027`): убей только свой прошлый `dotnet run` или собирай `--configuration Release`.
- Tailwind: новых классов лучше не вводить; если ввёл — `npm run css:build` в `server/Swimm.API`, запрет на классы
  вида `[#hex]/opacity`.
- Работай только в своём рабочем дереве; не коммить и не пушь.

## 8. Вне скоупа (не делать)

- Автодоклейка сразу после импорта (`StepSettings.Full`) — остаётся выключенной.
- Изменение потолков, уровней по умолчанию и чисел таблицы.
- `loglig-batch`, шаг Ч плана, задача Inbox (папка Azure) — её ведёт другая сессия; файлы `Inbox*` не трогать.
- Клиент (`client/`), публичные API, витрина.

## 9. Отчёт

По каждому шагу — что сделано; числа build / test; вывод `--dry-run` и `\d` таблицы; список файлов; отдельно —
«Отклонения / не сделано / не проверено».
