# Задание (Sonnet): учёт читающих клиентов и запись «подозрительный» — этап З2а

Контекст: защита читающего API от выкачки, план —
[`docs/plans/api-scrape-protection-plan.md`](../plans/api-scrape-protection-plan.md).
Этап З1 (лимит частоты) уже на проде: `ReadApiRules` + `ReadApiRateLimiter`. Но мы не видим,
КТО упирается в лимит и кто качает медленно: в телеметрии нет адреса клиента, строка запроса
вычищена, User-Agent не пишется (замер З0 в плане).

Твоя работа — этап **З2а**: сервер сам считает запросы каждого клиента за час и пишет в лог
(он уходит в Azure) две записи: «подозрительный клиент» и сводку раз в 5 минут. Страница
админки, правило оповещения в Azure, тихая деградация — НЕ твои (З2б, З3).

**Где работать:** worktree `C:\_Proj\swimm-wt-read-watch`, ветка `claude/read-api-watch`.
Все пути ниже — от его корня. В основной чекаут `C:\_Proj\swimm-project` не ходи. Не коммить
и не пушь.

> ⚠ **Изменено после выполнения (07.12.2026, решение Влада):** в записи `scrape-suspect` теперь
> есть сырой адрес и id вошедшего — в конец шаблона добавлено `user={UserId} ip={Ip}`. Решение 2
> ниже верно только для сводки.

## Решения (зафиксированы, не пересматривать)

1. **Кого считаем** — ровно те запросы, у которых `ReadApiRateLimiter.PartitionKey(http)`
   не `null` (GET/HEAD читающего API и страниц, без прогрева). Ключ клиента — тот же.
2. **Наружу уходит только хэш ключа.** `HMACSHA256(соль, ключ)`, первые 12 символов Base64;
   соль — 32 случайных байта в памяти процесса, меняется каждые сутки по времени Израиля
   (образец — `DailyVisitors` в `Telemetry/VisitorTelemetry.cs`). Сырой IP и userId в лог не
   попадают никогда. Вошедший или аноним — отдельным признаком `SignedIn`.
3. **Окно — календарный час** (UTC) на ключ. Состояние ключа за час: запросов всего, из них
   API и страниц, отказов 429, множество id пловцов, множество id соревнований, счётчики по
   шаблонам пути, класс User-Agent (первого запроса часа), признак «запись уже сделана».
   С началом нового часа состояние ключа обнуляется.
4. **Что такое id.**
   - пловец: число сразу после сегмента `swimmers` в пути (`/api/swimmers/123/swims`,
     `/swimmers/123`);
   - соревнование: число сразу после сегмента `competitions`, `start-list` или `upcoming` в
     пути, а также значения параметров строки запроса `competitionId`, `eventId`,
     `orgCompId` (если это число).
   Множества ограничены 1 000 элементов на ключ (дальше не растут).
5. **Шаблон пути** — путь, где каждый сегмент из одних цифр заменён на `N`
   (`/api/swimmers/N/swims`), без строки запроса. Не больше 50 шаблонов на ключ.
6. **Класс User-Agent:** `empty`, если заголовка нет; иначе результат
   `RequestSource.Classify(userAgent, false, null)` — `visitor` / `bot` / `uptime`.
7. **«Подозрительный»** — в текущем часе у ключа выполнено любое из условий:
   запросов ≥ `SuspectPerHour` (1 500), разных пловцов ≥ `SuspectSwimmersPerHour` (200),
   разных соревнований ≥ `SuspectCompetitionsPerHour` (100). Запись делается ОДИН раз на
   ключ в час — в момент первого пересечения. `Reason` — `requests` / `swimmers` /
   `competitions` (первое сработавшее).
8. **Сводка** — раз в `SummaryEveryMinutes` (5): пишется при первом учтённом запросе после
   истечения интервала (никакой фоновой службы и таймера — `AddHostedService` НЕ добавлять).
   Запросов за интервал не было — сводки нет. В сводке — итоги интервала и до 10 самых
   активных ключей интервала.
9. **Память.** Не больше 50 000 ключей; новый ключ сверх потолка не учитывается. При каждой
   сводке выбрасываются ключи, не появлявшиеся 2 часа.
10. **Настройки** — раздел `ReadApi:Watch`: `Enabled` (true), `SuspectPerHour`,
    `SuspectSwimmersPerHour`, `SuspectCompetitionsPerHour`, `SummaryEveryMinutes`. Значение
    ≤ 0 — умолчание. В `appsettings*.json` ничего не добавлять. Умолчания — константы в
    `ReadApiRules` (слой Application).
11. **Контракт записей лога** (его читает будущая страница — имена НЕ менять). Категория
    логгера — строка `"Swimm.ReadApiWatch"` (`ILoggerFactory.CreateLogger`).

    Подозрительный — `LogWarning`, `EventId(4101, "scrape-suspect")`, шаблон сообщения:

    ```
    scrape-suspect {Key} reason={Reason} requests={Requests} rejected={Rejected} swimmers={Swimmers} competitions={Competitions} ua={UserAgentClass} signedIn={SignedIn} paths={TopPaths}
    ```

    `TopPaths` — до 5 самых частых шаблонов: `"/api/results=812;/api/swimmers/N/swims=140"`.

    Сводка — `LogInformation`, `EventId(4102, "read-api-summary")`, шаблон:

    ```
    read-api-summary minutes={Minutes} requests={Requests} api={ApiRequests} pages={PageRequests} rejected={Rejected} keys={Keys} suspects={Suspects} perMinute={PerMinute} perDay={PerDay} top={Top}
    ```

    `Keys` — сколько разных ключей было в интервале; `Suspects` — сколько записей
    scrape-suspect сделано за интервал; `PerMinute` / `PerDay` — действующие лимиты З1
    (из `ReadApiLimits`); `Top` — JSON-строка, массив до 10 объектов по убыванию `n`:
    `{"k":"<хэш>","n":<запросов за интервал>,"r":<отказов>,"h":<запросов за час>,"ua":"visitor","s":<вошедший: true|false>,"f":<уже помечен подозрительным за час: true|false>,"sw":<пловцов за час>,"c":<соревнований за час>}`.
12. **Сводка должна доехать до Azure, хотя она Information.** В
    `Telemetry/SwimmTelemetryExtensions.cs` сразу после существующего
    `AddFilter<OpenTelemetryLoggerProvider>(null, LogLevel.Warning)` добавить
    `AddFilter<OpenTelemetryLoggerProvider>("Swimm.ReadApiWatch", LogLevel.Information)` с
    комментарием (правило с категорией точнее общего).
13. **Отказы 429** считаются в `OnRejected` (`Program.cs`): запрос, отбитый лимитером, до
    middleware после него не доходит. Отказ — это и запрос (`Requests` растёт), и `Rejected`.

## Что уже готово (не переделывать)

- `server/Swimm.Application/Mapping/ReadApiRules.cs` — числа и `Classify`; сюда же новые
  константы (решение 10).
- `server/Swimm.API/Hosting/ReadApiRateLimiter.cs` — `ReadApiLimits`, `PartitionKey`.
- `server/Swimm.API/Program.cs` — `AddRateLimiter` (в нём `OnRejected`), `app.UseRateLimiter()`
  стоит после `app.UseAuthorization()`.
- `server/Swimm.API/Telemetry/VisitorTelemetry.cs` — `DailyVisitors`: образец соли на сутки,
  `TimeProvider`, `IsraelTime`; `server/Swimm.Tests/VisitorTelemetryTests.cs` — образец
  тестов со своим временем.
- `server/Swimm.API/Telemetry/RequestSource.cs` — `Classify`.

## Шаги

### 1. `ReadApiRules` — новые константы

`WatchConfigSection = "ReadApi:Watch"`, `SuspectPerHour = 1500`,
`SuspectSwimmersPerHour = 200`, `SuspectCompetitionsPerHour = 100`,
`SummaryEveryMinutes = 5`, `MaxWatchedKeys = 50_000`, `MaxIdsPerKey = 1000`,
`MaxPathTemplatesPerKey = 50`. К каждой — строка «почему столько» (числа — из замера З0:
обычный пик ВСЕГО сайта 300–400 запросов в час).

Туда же две чистые функции (без ASP.NET):
- `public static string PathTemplate(string path)` — решение 5;
- `public static void CollectIds(string path, string? query, ICollection<int> swimmers, ICollection<int> competitions)`
  — решение 4 (`query` — строка запроса с `?` или без, может быть `null`).

### 2. `server/Swimm.API/Hosting/ReadApiWatch.cs` (новый)

- `public sealed record ReadApiWatchOptions(bool Enabled, int SuspectPerHour, int SuspectSwimmersPerHour, int SuspectCompetitionsPerHour, int SummaryEveryMinutes)`
  + `FromConfiguration(IConfiguration)`.
- `public sealed class ReadApiWatch(ReadApiWatchOptions options, ReadApiLimits limits, TimeProvider time, ILoggerFactory loggers)`:
  - `public void Record(HttpContext http, bool rejected)` — берёт ключ через
    `ReadApiRateLimiter.PartitionKey`; `null` или `Enabled == false` — выход. Иначе учёт по
    решениям 2–9 и, если пора, сводка.
  - Потокобезопасность: `ConcurrentDictionary<string, …>` + `lock` на состоянии ключа;
    сводку пишет один поток (проверка «пора» через `Interlocked`/общий замок, без гонки
    «две сводки подряд»).
  - Путь «не считается» — без аллокаций.
- Регистрация в `Program.cs`: singleton `ReadApiWatch` (опции из конфигурации, тот же
  `ReadApiLimits`, что отдан лимитеру, `TimeProvider.System`).

### 3. `Program.cs`

- Сразу после `app.UseRateLimiter();` — middleware:
  `app.Use(async (context, next) => { context.RequestServices.GetRequiredService<ReadApiWatch>().Record(context, rejected: false); await next(); });`
  с коротким комментарием.
- В `OnRejected` — `Record(context.HttpContext, rejected: true)` до записи тела.
- `ReadApiLimits.FromConfiguration(builder.Configuration)` вычислить один раз в переменную и
  отдать и лимитеру, и `ReadApiWatch`.

### 4. `SwimmTelemetryExtensions.cs` — решение 12.

## Тесты (обязательно)

`server/Swimm.Tests/ReadApiWatchTests.cs` (+ дополнить `ReadApiRulesTests.cs`), xUnit,
`DefaultHttpContext`, своё время (как в `VisitorTelemetryTests`), логгер-сборщик записей
(свой `ILoggerProvider`/`ILoggerFactory`, сохраняющий `EventId`, уровень и пары
«имя → значение» из состояния):

- `PathTemplate`: `/api/swimmers/123/swims` → `/api/swimmers/N/swims`; `/competitions/57` →
  `/competitions/N`; `/api/results` не меняется; `/h2h` не меняется (цифра внутри слова).
- `CollectIds`: пловец из `/api/swimmers/5/swims` и `/swimmers/5`; соревнование из
  `/competitions/57`, `/api/start-list/1875`, `/competitions/upcoming/12`,
  `?competitionId=7&page=2`, `?eventId=9`, `?orgCompId=3`; нечисловое значение игнорируется;
  `page=2` соревнованием не считается.
- Порог по запросам: ровно на `SuspectPerHour`-м запросе — одна запись 4101 с
  `Reason=requests`; дальнейшие запросы того же часа второй записи не дают; в новом часе —
  снова можно.
- Порог по пловцам и по соревнованиям — свои `Reason`.
- В записи нет сырого ключа: `Key` не содержит IP и userId; у вошедшего `SignedIn=true`.
- Один и тот же ключ в пределах суток даёт один и тот же хэш; после смены суток — другой.
- Отказ (`rejected: true`) увеличивает и `Requests`, и `Rejected`.
- Сводка: до истечения интервала записей 4102 нет; после — одна, с верными `Requests`,
  `ApiRequests`, `PageRequests`, `Rejected`, `Keys`, `PerMinute`, `PerDay`; `Top` — валидный
  JSON, не больше 10 элементов, по убыванию `n`; следующая сводка считает только свой интервал.
- Запросы мимо лимита (POST, статика, `/healthz`, прогрев) не учитываются и сводку не вызывают.
- `Enabled = false` — ни одной записи.
- Потолок ключей (в тесте — малый, если сделаешь его параметром внутреннего конструктора)
  и очистка ключей старше 2 часов.
- `FromConfiguration`: умолчания, свои значения, нули → умолчания.

## Проверка

```bash
cd /c/_Proj/swimm-wt-read-watch
dotnet build server/Swimm.sln
dotnet test server/Swimm.Tests          # весь набор зелёный
```

Живая проверка. Для запуска нужны gitignored-конфиги: скопируй
`C:\_Proj\swimm-project\server\Swimm.API\appsettings.Local.json` и
`appsettings.Development.json` в `server/Swimm.API/` этого worktree (в коммит они не
попадут; содержимое не печатай). Запуск — из каталога `server/Swimm.API`:

```bash
cd server/Swimm.API
ASPNETCORE_ENVIRONMENT=Development ReadApi__Watch__SuspectPerHour=30 ReadApi__Watch__SummaryEveryMinutes=1 \
  dotnet bin/Debug/net10.0/Swimm.API.dll --urls http://localhost:5079 > /tmp/watch.log 2>&1 &
# дождаться 200 на http://127.0.0.1:5079/auth/me
for i in $(seq 1 40); do curl -s -o /dev/null http://127.0.0.1:5079/api/competitions; done
# подождать > 60 с, сделать ещё один запрос, затем:
grep -E "scrape-suspect|read-api-summary" /tmp/watch.log
```

Ожидание: одна строка `scrape-suspect … reason=requests requests=30 …` и строка
`read-api-summary …` с `top=[…]`; в строках нет `127.0.0.1`. Процесс после проверки
останови (порт 5079 свободен).

## Footguns

- Процессы `dotnet` из `C:\_Proj\swimm-project` — чужие, не останавливай.
- `Swimm.Application` не ссылается на ASP.NET: `PathTemplate`/`CollectIds` — на строках.
- `Record` вызывается на КАЖДЫЙ запрос сайта, включая статику: ранний выход обязан быть
  дешёвым; разбор пути и строки запроса — без regex и без `Split` (span-проход).
- Сообщение лога — через шаблон с именованными параметрами (не интерполяция строки):
  иначе в Azure не будет свойств.
- В тестах не полагайся на реальные часы и на порядок элементов `ConcurrentDictionary`.
- `admin.min.css` меняться не должен (`node_modules` в worktree нет — так и надо).

## Вне скоупа (не делать)

- Страница админки, KQL, чтение Log Analytics, правило оповещения Azure.
- Замедление ответа, урезание полей, блокировки, проверка роботов по DNS.
- Изменение чисел и поведения лимитера З1, существующих политик.
- Фоновые службы, таблицы базы, миграции, клиент, документы.
- Коммиты, push, PR.

## Отчёт

Что сделано по шагам, число пройденных тестов, вывод живой проверки (строки лога), раздел
**«Отклонения»** — где отступил от задания или не смог, и почему.
