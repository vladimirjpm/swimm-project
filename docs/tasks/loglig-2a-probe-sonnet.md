# Задание Sonnet: этап 2а — проба «есть ли на loglig промежуточные»

**Поставлено 10.12.2026.** Статус работы — только в `docs/plans/loglig-week-budget-plan.md`, не здесь.

## 1. Контекст

Запросы к `loglig.com:2053` ограничены дневным потолком (уровни 1 / 2 / 3 = 30 / 60 / 80 в сутки). Этап 1
(потолок, счётчик, таблица «вид × уровень», карточка дашборда) уже в master и на проде. Этап 2а добавляет дешёвую
пробу: одним-двумя запросами узнать, есть ли у соревнования на loglig промежуточные времена, и записать ответ в
базу. Сами промежуточные этап 2а не затягивает, на витрине ничего не меняется.

**Главный документ — спецификация [`docs/plans/loglig-2a-probe-spec.md`](../plans/loglig-2a-probe-spec.md).
Прочитай её целиком до первой правки: там модель данных, правила, сервис, прогноз, админка, тесты.** Это задание
её не пересказывает, а фиксирует порядок, footguns и границы. Общий план — `docs/plans/loglig-week-budget-plan.md`
(§3 уровни, §4 таблица, §6 резерв, §10 этапы).

## 2. Решения (зафиксированы, не пересматривать)

Все вопросы Влада закрыты 10.12.2026 (спецификация §3 и §10):

1. Проба — **отдельный проход службы results-auto**, не шаг после импорта.
2. Уровень 1 — пробы нет. Уровень 2 — **одна** дисциплина (самая длинная личная > 50 м). Уровень 3 — **до двух**:
   первая с отрезками → «есть», «нет» только если пусты обе.
3. Чемпионат (`IsChampionship` у любого дня) — «есть» **без запроса**.
4. Ответ хранится тремя колонками у `Competitions`, всем дням прогона одинаково. `Competition.HasSplits` — другой
   признак, не трогать его смысл.
5. Окно пробы — 14 дней, свежие первыми; `MaxTries = 2` для «PDF у дисциплины нет».
6. Ручная доклейка промежуточных тоже пишет поле по своему исходу.
7. Число вида `probe` в таблице — это **запросы** в сутки, не соревнования; соревнование не начинаем, если на все
   его дисциплины запросов не хватает.
8. Отказ потолка / 429 останавливает проход целиком и не увеличивает `Tries`.

## 3. Что уже готово (не переделывать)

- Бюджет: `server/Swimm.Application/Mapping/LogligBudget/` (`Loglig2053Rows`, `Loglig2053Table`,
  `Loglig2053BudgetRules`, `LogligLevels`), `Loglig2053Purpose.Begin(row)` (AsyncLocal-пометка цели),
  `ILoglig2053Budget` / `Loglig2053DayBudget`, обработчик `OutboundPaceHandler`. Вид `probe` объявлен
  (`Loglig2053Rows.Probe`, числа 0 / 5 / 5) — нужно только начать им пользоваться.
- Прогноз: `LogligDayForecastRules`, `LogligDayForecastService`, поле `LogligMandatory.Probe` (сейчас всегда 0).
- Источник промежуточных: `server/Swimm.Parsing/Discovery/LogligSplitSourceProvider.cs`,
  `ICompetitionDiscoveryProvider.FetchDisciplineGridAsync` / `FetchDisciplineSplitPdfAsync`,
  `LogligIndividualSplitParser`, `LogligSplitPdfMissingException`.
- Доклейка: `ISplitAttachService`, `SplitAutoAttachService` (`RecordAsync`), `SplitAutoAttachRules` (`Caption`).
- Служба: `CompetitionDiscoveryBackgroundService` (проход results-auto), `ResultsAutoImporter`,
  `JobRunSummaries`.
- Дни одного прогона: `CompetitionIdentity.ResolveDaysAsync`.
- Образцы тестов: `LogligDayCardRulesTests`, `LogligDayForecastRulesTests`, `OutboundPaceTests.Loglig2053*`,
  `SplitAutoAttach*Tests`, `LogligRowsNightRunnerTests` (InMemory + фейковый провайдер).

Имена и сигнатуры сверяй по коду: спецификация писалась по чтению кода, мелкие расхождения возможны — тогда
минимальная адаптация и строка в «Отклонениях».

## 4. Шаги

Порядок — как в спецификации §12; после каждого шага решение должно собираться.

1. **Данные** (§4): три колонки в сущности `Competition` + конфигурация; миграция
   `CompetitionLogligSplitsProbe` с бэкфиллом `LogligHasSplits = true WHERE "HasSplits"`; копирование полей в
   сервисах разрезания и склейки дней (там же, где копируется `HasSplits`). Применить к локальной базе.
2. **Правила** (§5): `Swimm.Application/Mapping/LogligBudget/LogligSplitProbeRules.cs` — `LookbackDays`,
   `MaxTries`, `DisciplinesFor(level)`, `Candidate`, `Pick`, `Verdict`, тексты итога. Чистые функции + тесты.
3. **Сервис** (§6): порт `ILogligSplitProbeService` в `Swimm.Application/Abstractions`, реализация в
   `Swimm.Infrastructure/Services/LogligBudget/LogligSplitProbeService.cs`, регистрация в `DependencyInjection.cs`.
   PDF запрашивается строго внутри `Loglig2053Purpose.Begin(Loglig2053Rows.Probe)`. Сетка дисциплин — через
   5-минутную память (§6 п. 3); не получилось малой кровью — оставь два запроса и напиши в отчёте.
4. **Проход службы и CLI** (§6): вызов после обычной работы results-auto под тем же `BackgroundJobScope`; хвост в
   строке итога; CLI `--probe-splits <compID>` и `--probe-splits --dry-run`. Запись поля в
   `SplitAutoAttachService.RecordAsync`.
5. **Прогноз** (§7): `Probe` в `LogligDayForecastRules` / входе / сервисе.
6. **Админка** (§8): пометка этапа у `Loglig2053Rows.Probe`, `LogligLevels.Hint`, поле в
   `/Admin/Competitions/Edit`, подпись шага 9 чек-листа.
7. **Документы** (§8): справки `docs/admin-notes/*` с новой датой «Проверено», `docs/admin-pages/jobs.md`,
   `docs/admin-pages/competitions.md`, абзац «проба и ранняя остановка» в
   `docs/plans/splits-attach-without-repull-plan.md`, отметка шага 2а в `loglig-week-budget-plan.md` §11
   (исполнитель — Sonnet, проверил — основной чат; дату оставь 10.12.2026).

Файлы — маленькие, одна роль на файл (~150 строк); в большие существующие сервисы новое не дописывать, выносить.

## 5. Тесты (обязательно)

Полный список — спецификация §9: `LogligSplitProbeRulesTests`, `LogligSplitProbeServiceTests`, дополнения в
`OutboundPaceTests.Loglig2053*`, `LogligDayForecastRulesTests`, `SplitAutoAttach*Tests`. В тестовых файлах нет
глобального `using Xunit;` — добавляй явно. Тесты этапа 1, которые проверяют «проба = 0» или текст подсказки
уровня, поправь под новое поведение, а не удаляй.

## 6. Проверка

```bash
dotnet build server/Swimm.sln
dotnet test server/Swimm.sln --no-build
dotnet ef database update --project server/Swimm.Infrastructure --startup-project server/Swimm.API --context SwimmDbContext
docker exec swimm-postgres psql -U swimm -d swimm -c '\d "Competitions"'   # три новые колонки
dotnet run --project server/Swimm.API --no-build -- --probe-splits --dry-run
```

`--dry-run` должен отработать без единого сетевого запроса. В отчёте — точные числа тестов и вывод `--dry-run`.

## 7. Footguns

- **К loglig НЕ ходить.** Никаких живых запросов к `loglig.com` (ни `:2053`, ни обычных) — ни из тестов, ни из
  CLI без `--dry-run`, ни curl. Адрес ограничен, каждый лишний запрос вредит проду. Сеть — только фейками.
- **ProdAdmin и прод-база — запрещены.** Только Development и локальная база (порт хоста 5445). Не запускать
  `--launch-profile ProdAdmin`, не трогать `server/db/prod-sql.mjs`.
- Два DbContext: любая команда EF — с `--context SwimmDbContext`. Автомиграции на старте нет.
- InMemory не видит ограничений и умолчаний Postgres: колонки и бэкфилл проверь на локальном Postgres.
- Build-lock: `MSB3027 … Swimm.API.dll is locked` — убей свой прошлый `dotnet run` (только свой процесс) или
  собирай `--configuration Release`.
- Tailwind: появились новые классы в `Pages/Admin/**` — `npm run css:build` в `server/Swimm.API`
  (`node_modules` в этом worktree есть); в Admin-разметке запрещены классы вида `[#hex]/opacity` — пиши
  `[rgba(...)]`. Лучше обойтись уже существующими классами.
- Clean Architecture: контроллеры и страницы инжектят только интерфейсы `Swimm.Application`.
- Новые колонки в публичные DTO и ответы API не выводить; `swimm_ro` и кэш-теги не трогать.
- Видимые строки админки — как в соседней разметке страницы (в админке русский текст допустим там, где он уже
  есть); публичная витрина не меняется.

## 8. Вне скоупа (не делать)

- Затягивание промежуточных по результату пробы (этап 3).
- Этап 2б (ночная очередь, `RoomAsync`, `Sys_LogligNightQueue`) — отдельное задание.
- Включение `StepSettings.Full` / фоновой доклейки после импорта.
- Изменение чисел таблицы «вид × уровень», потолков, уровней по умолчанию.
- Правки клиента (`client/`), публичных API, витрины.
- Коммиты, push, PR — результат остаётся в рабочем дереве.
