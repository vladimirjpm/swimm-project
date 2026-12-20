# loglig и 429

Обновлено: 19.12.2026. Единственное место по теме «loglig закрывает нам доступ»: новое — сюда, в остальных
документах только ссылка. 429 нашего сайта — другая тема: [plans/api-scrape-protection-plan.md](plans/api-scrape-protection-plan.md).

## 1. Сейчас

Прод закрыт для `loglig.com:2053` с 17.12.2026 («גישה אוטומטית חסומה»). На `:2053` не ходим и ждём.

**Автоматику прода не запускаем до 31.12.2026 (Влад, 19.12.2026).** До того — только по слову Влада: ручной
запуск локально или одноразовая команда с прода (§5).

На проде: `Loglig2053JobsEnabled`, `Loglig2053ManualEnabled`, `Loglig2053ProbeEnabled`, `LogligRowsNightEnabled` —
все `false`; `LogligLevel` = 1; «закрыт до» у процесса `prod` — 31.12.2026 14:35 по Израилю.

⚠ 31.12 — НАШ потолок паузы (14 суток). Сам loglig в `Retry-After` назвал ≈ 21 сутки — **07.01.2027 ~14:30**.
31.12 адрес может быть ещё закрыт.

- Работает: PDF результатов на `loglig.com:443`, isr.org.il, «Входящие» ([inbox-status-guide.md](inbox-status-guide.md)).
- Не работает: стартлисты, программа, таканон, клубный зачёт, промежуточные, карточки игроков, смена клуба, loglig-id.

```bash
node server/db/prod-sql.mjs read -c "SELECT * FROM \"Sys_Loglig2053Blocks\""
node server/db/prod-sql.mjs read -c "SELECT \"Key\",\"Value\",\"UpdatedAt\" FROM \"Sys_AdminSettings\" WHERE \"Key\" ILIKE '%loglig%' ORDER BY 1"
```

## 2. Правила Влада — не пересматривать без него

1. **В loglig не пишем** (info@loglig.com)
2. **При 429 больше не шлём**: до срока «закрыт до» к адресу не идёт никто — ни службы, ни админка, ни проба (17.12.2026).
3. **Пока `:2053` отвечает 429 — не ходим туда вовсе**, оба выключателя `false` (09.12.2026).
4. **Закрытый `:2053` — «не проверили», а не «нет»**: затянутое без него помечается (`Competitions.Loglig2053SkippedAt`)
   и потом перезатягивается; ложных вердиктов не пишем (09.12.2026, Р139 в [data-integrity.md](data-integrity.md)).
5. **Слушаемся `Retry-After`** у `:2053`: не меньше `LogligBlockPauseMinutes`, не больше 14 суток; срок хранится в базе (10.12.2026).
6. **Фон ходит по уровню**, умолчание 1; дневной потолок жёсткий: 30 / 60 / 80 (10.12.2026).
7. **`start-list` не идёт 00–06 по Израилю** (08.12.2026).
8. **Никаких параллельных запросов**; новый обход loglig — только через фабрику HttpClient (05.12.2026).
9. **Включать `:2053` после блока — по слову Влада**: ручной ключ → одно соревнование → фоновый (09.12.2026).

## 3. Что знаем о loglig

Точного правила не знаем. Факты:

- До 03.12.2026 — ни одного 429. Блок — по адресу подключения, только `:2053`; браузер с того же адреса идёт в тот же счёт.
- По частоте (03–05.12): отказ после ~150 запросов при 30/мин; блок 3–10 ч.
- По объёму (08.12): 429 на одиночный запрос после ~325 запросов за полсуток в темпе 6 с.
- Каждый следующий блок быстрее и дольше: часы → 5,7 суток (10.12) → 21 сутки (17.12, после двух запросов за сутки).
- `Retry-After` бывает точным (10–16.12) и завышенным в разы (16.12: назвал 12,5 ч, открылось за 1,5 ч).

Не знаем: что вызвало блок 17.12 (адрес Azure, заголовки или история адреса); окно счёта; режет ли запросы без
User-Agent жёстче. Пробу промежуточных, ночную очередь и уровень 3 на живом loglig не проверяли.

## 4. Наша защита

Всё на loglig.com и isr.org.il идёт через `OutboundPaceHandler` (все HttpClient'ы фабрики). Он проверяет по порядку:
выключатели `:2053` → «закрыт до» (`Sys_Loglig2053Blocks`) → дневной потолок по уровню → пауза `LogligRequestGapMs` (6 с).

| Уровень (`LogligLevel`, /Admin/Jobs) | 1 | 2 | 3 |
|---|---|---|---|
| Потолок дня | 30 | 60 | 80 |
| Заборы: SL, таканон, зачёт | да | да | да |
| Проба «есть ли промежуточные» | — | да | да |
| Карточки, страницы заплывов | — | в остаток | в остаток |
| Промежуточные, повторная сверка клуба | — | — | в остаток |

Настройки — /Admin/Settings, ключи `Loglig*` и `StartListL1*`, действуют со следующего запроса; справки —
`docs/admin-notes/setting.loglig-*.md`, `job.loglig-*.md`, `dashboard.loglig.md`.
Код — `server/Swimm.Infrastructure/Services/OutboundPace/` и `LogligBudget/`, правила —
`server/Swimm.Application/Mapping/OutboundPaceRules.cs` и `LogligBudget/`.

## 5. Где смотреть

- Дашборд `/Admin`, блок «loglig :2053»; `/Admin/Jobs` → строка loglig → «Подробно» ([admin-pages/jobs.md](admin-pages/jobs.md)).
- Телеметрия (`swimhub-logs`): `AppDependencies | where Target has 'loglig' | summarize n=count(), f429=countif(ResultCode=='429') by AppRoleName, bin(TimeGenerated, 5m)`;
  заголовок отказа — `AppTraces | where Message has 'Retry-After'`.
- **Один запрос с адреса прода** (только по слову Влада; один, не серия): Kudu App Service `swimhub` (группа `swimm-rg`) —
  `POST https://swimhub.scm.azurewebsites.net/api/command`, Bearer из `az account get-access-token`, тело
  `{"command":"sh -c \"curl -s -o /dev/null -D - --max-time 25 https://loglig.com:2053/\"","dir":"/home"}`.

## 6. Что делать

**Пришёл 429.** Ничего не слать. Записать сюда (§3): текст страницы, `Retry-After`, сколько запросов было до отказа.
Сказать Владу.

**«loglig недоступен» у службы.** Сперва проверить, не наш ли это отказ до сети (выключатель, «закрыт до», потолок —
причина в тексте исключения), потом 429 в `AppDependencies`.

**Возврат 31.12.2026 — каждый шаг по слову Влада:**

1. Один запрос пробой: `Loglig2053ProbeEnabled = true`, шаг 24 ч. 429 — стоп, ждать.
2. `Loglig2053ManualEnabled = true`, одно соревнование из ProdAdmin, посмотреть счёт на дашборде.
3. `Loglig2053JobsEnabled = true` на уровне 1; `LogligRowsNightEnabled` остаётся `false`.
4. Несколько дней без 429 — перезатянуть помеченные «затянуто без :2053» (список — /Admin/Jobs, «Подробно»).
5. Уровень 2 — отдельным решением, не раньше недели чистой работы.

**Блокирует снова на уровне 1.** По порядку: меньше `Loglig2053DayCapL1`; реже слоты `StartListL1NearSlots`; больше `LogligRequestGapMs`.

## 7. Подробности

Замеры и история — [plans/prod-auto-pull-plan.md](plans/prod-auto-pull-plan.md) «Темп запросов к loglig»; уровни —
[plans/loglig-request-levels-plan.md](plans/loglig-request-levels-plan.md); потолок и счётчик —
[plans/loglig-week-budget-plan.md](plans/loglig-week-budget-plan.md).
