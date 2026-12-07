# Задание (Sonnet): лимит частоты на чтение — этап З1 защиты от выкачки

Контекст: читающий API сайта (`/api/results`, `/api/swimmers/{id}/…`, рекорды, Season best)
открыт без входа и без лимита частоты — базу можно выкачать скриптом за несколько тысяч
запросов. План работ — [`docs/plans/api-scrape-protection-plan.md`](../plans/api-scrape-protection-plan.md),
это его этап **З1**. Замер З0 (там же, §3) показал: один посетитель даёт до 70 запросов в
минуту, весь сайт — максимум 114 в минуту и 2 852 в сутки.

Твоя работа — глобальный лимит частоты на чтение. Никакого видимого изменения для обычного
посетителя быть не должно.

**Где работать:** worktree `C:\_Proj\swimm-wt-read-limit`, ветка `claude/read-api-rate-limit`.
Все пути ниже — от его корня. В основной чекаут `C:\_Proj\swimm-project` не ходи и ничего
там не меняй. Не коммить и не пушь — это сделает ревьюер.

## Решения (зафиксированы, не пересматривать)

1. **Что считаем.** Только `GET` и `HEAD`. Два вида путей:
   - **API:** путь начинается с `/api/`, кроме `/api/admin`, `/api/dev`, `/api/antiforgery`,
     `/api/db-status`.
   - **Страница:** у последнего сегмента пути нет расширения (нет точки), и путь не
     начинается с `/api`, `/auth`, `/admin`, `/signin-`, `/healthz`, `/readyz`, `/version`,
     `/error`, `/.well-known`. Сюда попадают `/`, `/swimmers/123`, `/competitions/57` — их
     HTML содержит те же таблицы (SEO-тело).
   Всё остальное (статика с расширением, `sitemap.xml`, `robots.txt`, POST/PUT/DELETE) —
   мимо лимита. Сравнение префиксов — без учёта регистра.
2. **Ключ.** Вошедший — `u:{userId}` (claim `NameIdentifier`), аноним — `ip:{адрес}`
   (`Connection.RemoteIpAddress`, IPv4-в-IPv6 привести к IPv4, как `VisitorTelemetry.Normalize`);
   адреса нет — `ip:unknown`.
3. **Окна.** Два фиксированных окна цепочкой (`PartitionedRateLimiter.CreateChained`):
   минута и сутки. Аноним: **300 в минуту, 15 000 в сутки**. Вошедший: вдвое больше
   (множитель 2). `QueueLimit = 0`.
4. **Прогрев мимо лимита:** запрос с заголовком `X-Swimm-Warmup`
   (`RequestSource.WarmupHeader`) И с loopback-адреса. Только заголовок или только loopback —
   лимит действует (иначе локально лимит не проверить, а снаружи заголовок ничего не даёт).
5. **Настройки** — раздел конфигурации `ReadApi:RateLimit`: `Enabled` (умолчание `true`),
   `PerMinute` (300), `PerDay` (15000), `SignedInMultiplier` (2). Читаются один раз при
   старте. В `appsettings*.json` ничего не добавлять — умолчания живут в коде.
   Значение ≤ 0 в `PerMinute`/`PerDay`/`SignedInMultiplier` — взять умолчание.
6. **Отказ:** 429, тело прежнее (`{ error }` — существующий `OnRejected`), плюс заголовок
   `Retry-After` в секундах, если лимитер его сообщил (`MetadataName.RetryAfter`).
7. **`app.UseRateLimiter()` переезжает** в `Program.cs` со строки после `app.UseRouting()`
   на строку сразу после `app.UseAuthorization()`. Причина: сейчас лимитер стоит раньше
   `UseAuthentication`, и `httpContext.User` в нём всегда пустой — ключ «по userId» у
   существующих политик (`reactions`, `media`, группы, push) на деле не работает, все
   падают на IP. После переезда заработает и у них — это и было задумано их комментариями.
   Сами существующие политики не трогать.
8. **Числа и предикат — в слое Application** (`ReadApiRules`), сборка лимитера — в API.

## Что уже готово (не переделывать)

- `server/Swimm.API/Program.cs`: `builder.Services.AddRateLimiter(options => { … })` с
  именованными политиками и `options.OnRejected`; `app.UseForwardedHeaders()` стоит раньше
  всего — `RemoteIpAddress` уже настоящий адрес клиента.
- `server/Swimm.Application/Mapping/CheerRules.cs` — образец «числа лимита с объяснением в
  одном месте»; `server/Swimm.Tests/CheerRulesTests.cs` — образец тестов (интеграционного
  хоста в тестах нет; `Swimm.Tests` ссылается на `Swimm.API`).
- `server/Swimm.API/Telemetry/RequestSource.cs` — `WarmupHeader`;
  `server/Swimm.API/Telemetry/VisitorTelemetry.cs` — `Normalize(IPAddress?)` (internal;
  если из нового файла не достать — продублируй две строки, не меняй видимость).

## Шаги

### 1. `server/Swimm.Application/Mapping/ReadApiRules.cs` (новый)

`public static class ReadApiRules` с XML-комментарием по-русски в стиле `CheerRules`
(зачем, откуда числа — замер З0 07.12.2026, ссылка на план):

- `public const string ConfigSection = "ReadApi:RateLimit";`
- `public const int PerMinute = 300; public const int PerDay = 15_000;`
  `public const int SignedInMultiplier = 2;`
- `public const int HeaviestPagePerMinute = 70;` — самая тяжёлая страница по замеру (для
  теста бюджета).
- `public enum ReadKind { None, Api, Page }`
- `public static ReadKind Classify(string method, string? path)` — решение 1. Чистая функция,
  без ASP.NET-типов (слой Application не ссылается на ASP.NET).

### 2. `server/Swimm.API/Hosting/ReadApiRateLimiter.cs` (новый)

- `public sealed record ReadApiLimits(bool Enabled, int PerMinute, int PerDay, int SignedInMultiplier)`
  + `public static ReadApiLimits FromConfiguration(IConfiguration config)` (решение 5).
- `public static string? PartitionKey(HttpContext http)` — `null`, если запрос мимо лимита
  (выключено решается не здесь; `Classify == None`; прогрев по решению 4), иначе ключ по
  решению 2.
- `public static PartitionedRateLimiter<HttpContext> Create(ReadApiLimits limits)` —
  `Enabled == false` → лимитер, который всем отдаёт `RateLimitPartition.GetNoLimiter`.
  Иначе `CreateChained` из двух `PartitionedRateLimiter.Create<HttpContext, string>`:
  ключ `null` → `GetNoLimiter("none")`; ключ `u:` → лимиты × множитель; иначе базовые.
  `AutoReplenishment = true`.

### 3. `server/Swimm.API/Program.cs`

- В `AddRateLimiter`: `options.GlobalLimiter = ReadApiRateLimiter.Create(ReadApiLimits.FromConfiguration(builder.Configuration));`
  с коротким русским комментарием и ссылкой на план.
- `OnRejected`: перед записью тела — `Retry-After` (решение 6). Тело не менять.
- Перенести `app.UseRateLimiter();` (решение 7); комментарий рядом — почему после
  авторизации. Больше порядок middleware не трогать.

## Тесты (обязательно)

`server/Swimm.Tests/ReadApiRulesTests.cs` и `server/Swimm.Tests/ReadApiRateLimiterTests.cs`
(xUnit, `DefaultHttpContext`):

- `Classify`: `GET /api/results` → Api; `HEAD /api/swimmers/5/swims` → Api;
  `POST /api/results` → None; `/api/admin/jobs/monitor`, `/api/dev/persona`,
  `/api/antiforgery/token`, `/api/db-status` → None; `/API/Results` (регистр) → Api;
  `/`, `/swimmers/123`, `/competitions/57` → Page; `/Admin/Jobs`, `/auth/me`,
  `/signin-google`, `/healthz`, `/readyz`, `/version`, `/error` → None;
  `/assets/app.js`, `/sitemap.xml`, `/results_main.html` → None; `null`/пустой путь → None.
- Бюджет: `PerMinute >= 4 * HeaviestPagePerMinute`; `PerDay > PerMinute`.
- Лимитер (маленькие лимиты, например 3/мин и 5/сутки, чтобы тест был быстрым):
  после `PerMinute` удачных `AcquireAsync` следующий — отказ; другой IP — проходит;
  вошедший (ClaimsPrincipal с `NameIdentifier`, `AuthenticationType` задан) имеет ключ `u:…`
  и вдвое больший бюджет, и не зависит от IP; `POST` и статика не расходуют бюджет;
  прогрев (заголовок + loopback) не ограничен, только заголовок с внешнего адреса — ограничен;
  `Enabled = false` — не ограничен никто; суточное окно срабатывает раньше минутного, если
  `PerDay < PerMinute`.
- `FromConfiguration`: пустой конфиг → умолчания; свои значения читаются; нули и минусы →
  умолчания; `Enabled=false` читается.
- Порядок в `Program.cs` не тестируем.

## Проверка

```bash
cd /c/_Proj/swimm-wt-read-limit
dotnet build server/Swimm.sln
dotnet test server/Swimm.Tests --filter "FullyQualifiedName~ReadApi|FullyQualifiedName~CheerRules"
dotnet test server/Swimm.Tests          # весь набор обязан остаться зелёным
```

Живая проверка (локальная база, порт 5079, чтобы не мешать чужому `dotnet run` на 5078):

```bash
ASPNETCORE_ENVIRONMENT=Development ReadApi__RateLimit__PerMinute=20 \
  dotnet run --project server/Swimm.API --no-build --urls http://localhost:5079 &
# дождаться 200 на /auth/me, затем:
for i in $(seq 1 25); do curl -s -o /dev/null -w "%{http_code} " http://localhost:5079/api/competitions; done
# ожидание: 20 раз 200, потом 429; у 429 есть заголовок Retry-After (curl -i)
curl -s -o /dev/null -w "%{http_code}\n" http://localhost:5079/healthz   # 200 и после исчерпания
```

После проверки **останови процесс** (иначе следующая сборка упрётся в занятый dll).

## Footguns

- Build-lock: `MSB3027 … Swimm.API.dll is locked` — жив чей-то `dotnet run` из ЭТОГО worktree;
  останови его. Процессы из `C:\_Proj\swimm-project` не трогай — они чужие.
- `dotnet build` сам запускает `css:build`, только если есть `node_modules`; в этом worktree
  их нет — так и надо, `admin.min.css` не должен измениться (`git status` это покажет).
- `Swimm.Application` не ссылается на ASP.NET — `ReadApiRules` только на строках.
- Глобальный лимитер срабатывает на КАЖДЫЙ запрос, включая статику: `PartitionKey` должен
  быть дешёвым (без аллокаций на пути «мимо лимита», без regex).
- `HttpContext.User` у анонима не `null`, а пустой principal: проверяй
  `Identity?.IsAuthenticated == true`.

## Вне скоупа (не делать)

- Оповещения, счётчики «за час», записи в телеметрию, страница админки — это З2.
- Тихая деградация, проверка поисковых роботов по DNS — это З3.
- Изменение `pageSize`/глубины `/api/results`, существующих именованных политик и их чисел.
- Правки клиента (`client/`), документов (кроме комментариев в коде), миграции.
- Коммиты, push, PR.

## Отчёт

Что сделано по шагам, вывод тестов (число пройденных), вывод живой проверки, раздел
**«Отклонения»** — всё, где ты отступил от задания или не смог выполнить, и почему.
