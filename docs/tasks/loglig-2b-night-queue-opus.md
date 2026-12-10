# Задание Opus: этап 2б — карточки и страницы заплывов в остаток дня (ночная очередь)

**Поставлено 10.12.2026.** Статус работы — только в `docs/plans/loglig-week-budget-plan.md`, не здесь.

## 1. Контекст

Запросы к `loglig.com:2053` ограничены дневным потолком (уровни 1 / 2 / 3 = 30 / 60 / 80 в сутки). Этап 1 (потолок,
счётчик, таблица «вид × уровень», карточка дашборда) и этап 2а (проба промежуточных) — в master и на проде. Службы,
читающие карточки пловцов и страницы заплывов, сейчас не запускаются ни на одном уровне. Этап 2б возвращает их на
уровнях 2 и 3: одной ночной службой, только в остаток дня, только нужное, с места остановки, с честным «не дошли».

**Главный документ — спецификация [`docs/plans/loglig-2b-night-queue-spec.md`](../plans/loglig-2b-night-queue-spec.md).
Прочитай её целиком до первой правки.** Общий план — `docs/plans/loglig-week-budget-plan.md` (§3 уровни, §4 таблица,
§6 резерв, §10 этапы, решения П2 и П4). Перед правкой данных пловцов — `docs/data-integrity.md` (Р122, Р132, Р137).

## 2. Решения (зафиксированы, не пересматривать)

Все вопросы Влада закрыты 10.12.2026 (спецификация §3 и §11):

1. Всю работу ведёт одна ночная служба — прежняя `loglig-rows-night` (имя, тумблер, окно 01–06 сохраняются).
   `swimmer-club-check` и `loglig-verify` отдельными расписаниями не идут; их тумблеры выключают шаг ночи.
   `loglig-batch` не трогаем.
2. Порядок шагов — приоритет строк таблицы: `club-new` → `heat-pages` → `gender-card` → `verify` → `scale`.
3. Каждый шаг заранее спрашивает `RoomAsync(вид)` и просит не больше. Первый отказ потолка / 429 останавливает
   ночь целиком, остальное остаётся в очереди.
4. Очередь `Sys_LogligNightQueue` — для работы по соревнованию (`heat-pages`, `gender-card`, `scale`); смена клуба и
   предложения очередью считают свои таблицы.
5. П2: читаются только страницы дисциплин, где плыл пловец без loglig-id; отбор грубый (стиль + дистанция + пол, без
   возраста); сопоставление всегда `allowUntimed: false`.
6. Шкала очков: число вида `scale` по умолчанию 24 на уровнях 2 и 3, чтение «всё или ничего».
7. Сдаёмся после 3 ночей подряд без продвижения; вернуть — кнопкой.
8. Смена клуба ночью — старые кандидаты первыми.
9. Уровень 1: запросов 0, идёт только постановка в очередь.

Развилка внутри реализации, которой нет в спецификации, — твоё решение: выбери, запиши в отчёте с причиной.
Развилка, которая меняет одно из решений выше или смысл данных, — остановись и опиши в отчёте, не решай сам.

## 3. Что уже готово (не переделывать)

- Бюджет: `server/Swimm.Application/Mapping/LogligBudget/` (`Loglig2053Rows`, `Loglig2053Table`,
  `Loglig2053BudgetRules`, `Loglig2053Purpose`), `ILoglig2053Budget` / `Loglig2053DayBudget`, `OutboundPaceHandler`,
  `LogligLevels` (`CardJobs`, `Skips`, `Hint`).
- Ночная служба: `LogligRowsNightRunner` (API), `LogligRowsNightService`, `LogligRowsNightRules`,
  `Competitions.Loglig2053SkippedAt`, `MarkPendingAsync`.
- Шаг игроков: `LogligRowPlayerService` (`StampAsync`, `ReadPagesAsync`), `LogligRowPlayerMatcher`,
  `LogligRowPlayerRules`.
- Карточки: `ILogligCardGenderService`, `ISwimmerClubLogligCheckService`, `ILogligSuggestionService`.
- Шкала: `LogligClient` (место `Loglig2053BudgetRules.ScalePagesOff`), `IOfficialClubStandingService`.
- Этап 2а как образец свежего кода в том же стиле: `LogligSplitProbeRules`, `LogligSplitProbeService`,
  `LogligSplitProbeCandidates`, `ProbeSplitsCli`, тесты `LogligSplitProbe*Tests`, `FakeLogligSplitProbe`.
  Факт из 2а: `FetchDisciplineGridAsync` идёт мимо 5-минутной памяти программы — сетка всегда стоит запрос.
- Админка: `/Admin/Jobs` (`docs/admin-pages/jobs.md`), скрипты `wwwroot/js/admin/jobs/`, справки
  `docs/admin-notes/`.

Имена и сигнатуры сверяй по коду: спецификация писалась по чтению кода, расхождения возможны.

## 4. Шаги

Порядок — спецификация §10; после каждого шага решение собирается и тесты зелёные.

1. `RoomAsync` у бюджета + чистая формула + тесты (§4).
2. Очередь: сущность, конфигурация, миграция `LogligNightQueue`, правила, постановка вместо `MarkPendingAsync` (§5).
3. Шаг страниц: вынос чтения в отдельный файл, `PlanPagesAsync`, `StampPagesAsync` (§6). Проверку «номера сетки =
   номера страниц результатов» сделай по фикстурам в `server/Swimm.Tests/Fixtures/**`; не сходится или фикстур
   нет — остановись на этом шаге и опиши в отчёте (спецификация §6).
4. Лимиты `maxRequests` у сервисов клуба, пола, предложений + признак «остановлено отказом :2053» (§7).
5. Раннер, уровни (`LogligLevels`), итоговая строка, умолчание `scale` 24 (§7).
6. Админка: факты карточки, раскрывашка «Ночная очередь», эндпоинт, кнопка «вернуть в очередь» (POST с antiforgery),
   CLI `--loglig-night --dry-run` и `--loglig-night-enqueue`, прогноз (§8).
7. Справки и документы (§8), отметка шага 2б в `loglig-week-budget-plan.md` §11.

Файлы — маленькие, одна роль на файл (~150 строк); в большие существующие сервисы новое не дописывать, выносить.

## 5. Тесты (обязательно)

Список — спецификация §9. В тестовых файлах нет глобального `using Xunit;`. UNIQUE и CHECK очереди проверь на
локальном Postgres (InMemory их не видит): тестом на настоящей базе, если в `Swimm.Tests` есть такой образец, иначе
вручную через `psql` с выводом в отчёте. Старые тесты, противоречащие новому поведению уровней, правь, не удаляй.

## 6. Проверка

```bash
dotnet build server/Swimm.sln
dotnet test server/Swimm.sln --no-build
dotnet ef database update --project server/Swimm.Infrastructure --startup-project server/Swimm.API --context SwimmDbContext
docker exec swimm-postgres psql -U swimm -d swimm -c '\d "Sys_LogligNightQueue"'
dotnet run --project server/Swimm.API --no-build -- --loglig-night --dry-run
cd server/Swimm.API && npm run css:build   # если менялась разметка или скрипты админки
```

`--dry-run` должен отработать без единого сетевого запроса. В отчёте — точные числа тестов и вывод `--dry-run`.

## 7. Footguns

- **К loglig НЕ ходить.** Никаких живых запросов к `loglig.com` — ни из тестов, ни из CLI без `--dry-run`, ни curl.
  Сеть — только фейками и фикстурами.
- **ProdAdmin и прод-база — запрещены.** Только Development и локальная база (порт хоста 5445). Не запускать
  `--launch-profile ProdAdmin`, не трогать `server/db/prod-sql.mjs`.
- Два DbContext: любая команда EF — с `--context SwimmDbContext`. Таблица `Sys_*` приватная: без гранта `swimm_ro`,
  не в `seed-tables.txt`.
- Build-lock (`MSB3027`): убей только свой прошлый `dotnet run` или собирай `--configuration Release`.
- Tailwind: в Admin-разметке и скриптах запрещены классы вида `[#hex]/opacity` — пиши `[rgba(...)]`; после новых
  классов — `npm run css:build`, бандл `wwwroot/css/admin.min.css` должен попасть в дифф.
- Clean Architecture: Application не ссылается на Infrastructure / EF; контроллеры инжектят только интерфейсы
  Application. Infrastructure не ссылается на `Swimm.Parsing` (в 2а это решено портом в Application).
- Старые методы (`StampAsync`, `FillAfterImportAsync`, `CheckPendingAsync`, `VerifySuggestedAsync` без лимита) —
  ими пользуются ручные кнопки и CLI: поведение без нового параметра не меняется.
- Новый эндпоинт админки — под той же авторизацией, что соседние в `/api/admin/jobs`; мутация — с antiforgery.
- Работай только в своём рабочем дереве; не коммить и не пушь.

## 8. Вне скоупа (не делать)

- Этап 3: промежуточные по пробе, повторная сверка старых кандидатов смены клуба (`club-repeat`).
- `loglig-batch` (Serper). Шаг Ч плана (удаление недостижимых веток прежнего уровня 2).
- Изменение потолков, уровней по умолчанию и чисел таблицы, кроме `scale` → 24.
- Клиент (`client/`), публичные API, витрина.
- Ручные кнопки и CLI карточек: их числа таблицы не держат, как на этапе 1.

## 9. Отчёт

По каждому шагу — что сделано; числа build / test; вывод `--dry-run` и `\d` таблицы; список файлов; отдельно —
«Решения по ходу» (развилки, которые решил сам, с причиной) и «Отклонения / не сделано / не проверено».
