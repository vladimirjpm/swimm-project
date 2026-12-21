# Прод: как устроен, как выкатывать, что делать, если сломалось

Сайт — **https://swimhub.co.il** (запущен 15.10.2026). Короткая памятка на каждый день. Как его
создавали и почему так — [plans/azure-deploy-plan.md](plans/azure-deploy-plan.md); команды создания с
нуля — [plans/azure-a7-commands.md](plans/azure-a7-commands.md).

## Что где

| | |
|---|---|
| Сайт | Azure App Service `swimhub` (группа `swimm-rg`, Israel Central), 1 инстанс B1 Linux |
| База | Azure PostgreSQL `swimhub-pg` (PG 16, B1ms), база `swimm`; бэкапы — 14 дней |
| Домен, DNS, почта входящая | Cloudflare (все записи сайта — DNS only, серое облако) |
| Письма с сайта | Resend, `noreply@swimhub.co.il` |
| Вход | Google OAuth: прод-клиент `SwimHub prod`, dev-клиент `SwimProjectOAuth2` (localhost) |
| Админка | **на проде нет** (решение В17). Кнопка **swimm-api-prodadmin** — локальная админка против прод-базы, красная полоса «PRODUCTION DATABASE». Для долгих работ (прогон по странам, пакетный импорт) — **swimm-api-prodadmin-window**: то же, но в отдельном окне Windows, которое приложение Claude не погасит (`server/run-prodadmin-window.ps1`) |
| Телеметрия | Application Insights `swimhub-ai` на рабочей области `swimhub-logs` (та же группа и регион): запросы, исключения, Postgres, логи Warning+ сайта (`swimhub-web`) и ProdAdmin (`swimhub-prodadmin`). Хранение 90 дней, дневной лимит приёма 0,15 ГБ. Оповещения — группа `swimhub-alerts` на почту владельца. План — [plans/application-insights-plan.md](plans/application-insights-plan.md) |
| Папка «inbox» | Хранилище `swimhubinbox` (Blob, Israel Central), контейнер `inbox`: PDF, скачанные другом Влада руками с loglig `:2053`. Версии + мягкое удаление год (файлы и контейнер). Доступ друга — политика `friend2` (без удаления), отзыв и всё остальное — [plans/azure-inbox-plan.md](plans/azure-inbox-plan.md) §1-бис |
| Секреты | менеджер паролей Google; на машине — `server/Swimm.API/appsettings.ProdAdmin.Local.json` (в git не попадает) |

**Главная база — прод.** Всё, что должно оказаться на сайте, делается в ProdAdmin. Локальная база —
копия, обновляется синхронизацией **прод → локально** (`/db-sync-from-prod`). **Обратно, локальная →
прод, данные не возят никогда:** заливка стёрла бы аккаунты, избранное, группы и медиа пользователей.

## Выкатить код

1. Изменения влиты в `master` (CI зелёный).
2. Если в изменениях есть миграции — **сначала** накатить их на прод: кнопка `swimm-api-prodadmin`
   останови, затем из master `dotnet run --project server/Swimm.API --launch-profile ProdAdmin -- --migrate`.
3. GitHub → Actions → «Деплой на Azure App Service» → Run workflow (`master`), или
   `gh workflow run azure-deploy.yml --ref master`.
4. Проверка: `https://swimhub.co.il/version` показывает новый SHA (подменяется через 1–3 минуты после
   зелёного прогона), `/readyz` — `"database":"up"`.

**Кэш браузера после деплоя.** Страницы (`*.html`, чистые URL) и входные скрипты без хэша в имени
(`results_main.js` и соседи, `sw.js`, `data/filter-data.js`) отдаются с `Cache-Control: no-cache` —
браузер сверяет ETag перед каждым использованием, и новая сборка видна сразу (304, если файл не
менялся). Чанки `/assets/*-<хэш>.js` идут без заголовка: новая сборка = новые имена. Правило —
`Hosting/StaticFileCaching.cs`. До 21.10.2026 заголовка не было, и после деплоя `0461851b` браузер
держал прошлый `results_main.js`: починка ссылки `?plan=` не доезжала без Ctrl+F5.

## Работа с данными

- **Обычное** (импорт соревнования, правка пловца, склейка пары, модерация) — сразу в ProdAdmin.
  Мост кэша показывает правку на сайте сразу.
- **Рискованное** (`--repull`, массовые склейки и чистки, странный протокол) — сначала
  `/db-sync-from-prod`, сделать операцию **локально**, посмотреть сайт локально; потом повторить в
  ProdAdmin.
- Решения по находкам `/Admin/Health` («принять как есть») — только в ProdAdmin: служебные таблицы
  `Sys_*` не синхронизируются, у каждой базы свои.
- **Разовый SQL на проде** (перенос строк из локальной, точечная правка) — `node server/db/prod-sql.mjs`:
  `read -c "SELECT …"` смотрит (только чтение); запись — файл `BEGIN … COMMIT` в `server/db/private/`,
  сначала `local <file>`, потом `apply <file>` (без репетиции того же файла откажет). Роль рабочая,
  схему не меняет; журнал — `server/db/private/prod-sql-journal.jsonl`. Агент запускает его сам, но
  запись — только по твоей просьбе. Пример: перенос медиа и избранного 16.10.2026.

## Если сломалось

От лёгкого к тяжёлому — бери первый подходящий.

### 1. Неудачный импорт соревнования
В ProdAdmin: `/Admin/Competitions` → удалить соревнование (результаты, эстафеты, промежуточные уходят
с ним, действие пишется в журнал) → `/Admin/Swimmers` → «Сироты» → «Удалить всех сирот» (пловцы,
которых создал только этот импорт) → затянуть заново. Сайт увидит исправленное сразу (мост кэша).

### 2. Выкатили плохой код
Перезапустить деплой на предыдущем коммите:
`gh workflow run azure-deploy.yml --ref <прошлый SHA или тег>`. Пакет подменяется целиком.
⚠ Миграции так не откатываются — если новая миграция уже на проде, старый код может с ней не
работать; тогда чинить вперёд (новым коммитом), а не назад.

### 3. Испорчены данные (массовая операция удалила или склеила не то)
Восстановление базы **на любую минуту за последние 14 дней** — в **новый** сервер, текущий не трогается:

```powershell
# время — UTC, на минуту ДО поломки (Израиль летом UTC+3, зимой UTC+2)
az postgres flexible-server restore -g swimm-rg --name swimhub-pg-restore `
  --source-server swimhub-pg --restore-time "2026-10-20T09:30:00Z"
```

10–30 минут. Восстановленный сервер — копия на ту минуту, с теми же логинами и паролями. Дальше:

- **Точечно (обычно правильно):** забрать с `swimhub-pg-restore` только пострадавшие таблицы/строки и
  вернуть их в `swimhub-pg` (через контейнер `swimm-postgres`: `pg_dump --data-only -t …` с
  восстановленного → `psql` в прод). Пользовательские действия после той минуты сохраняются.
- **Целиком (если испорчено всё):** переключить сайт и ProdAdmin на восстановленный сервер —
  `ConnectionStrings__*` в App Service и в `appsettings.ProdAdmin.Local.json` (хост
  `swimhub-pg-restore.postgres.database.azure.com`); перед этим — firewall восстановленного сервера
  (правила не копируются: домашний IP и адреса сайта, как в runbook §3.3). Всё, что пользователи
  сделали после той минуты, теряется.

После — **удалить временный сервер** (`az postgres flexible-server delete -g swimm-rg -n
swimhub-pg-restore --yes`), он стоит денег. Самая ранняя доступная точка —
`az postgres flexible-server show -g swimm-rg -n swimhub-pg --query backup.earliestRestoreDate`.

### 4. Сайт не открывается
`https://swimhub.co.il/healthz` (жив ли процесс) и `/readyz` (видит ли базу). Лог старта:
`az webapp log download -g swimm-rg -n swimhub --log-file logs.zip` → `LogFiles/*_default_docker.log`.
Перезапуск: `az webapp restart -g swimm-rg -n swimhub`.

### 5. Ошибки и медленные ответы: куда смотреть

Сайт работает, но что-то не так (пришло письмо, пользователь пишет «не открывается страница»):

- **`/Admin/AppInsights`** в локальной админке (Development или ProdAdmin) — 5xx, исключения,
  медленные операции, ошибки по маршруту, сбои фона, сколько принято за сутки. Читает под входом `az`;
  нужны ключи `AppInsights:WorkspaceId` / `ResourceId` в `appsettings.*.Local.json` (команды — в
  `.example`). Страница сама скажет «не настроено» / «нет входа az». Справка — [admin-pages/appinsights.md](admin-pages/appinsights.md).
- **Портал Azure** → ресурс `swimhub-ai`: **Failures** (ошибки и исключения со стеком), **Performance**
  (медленные запросы), **Logs** (KQL по таблицам `AppRequests`, `AppExceptions`, `AppDependencies`,
  `AppTraces`). Ссылки прямо на ресурс есть в шапке `/Admin/AppInsights`.
  ⚠ Ответы 5xx видны как `GET /error`: обработчик ошибок перезапускает запрос, исходный маршрут в имени
  теряется — смотри исключение с тем же временем (Failures → Exceptions).
- **Письма группы `swimhub-alerts`** (оповещения Azure Monitor):
  - `swimhub-5xx` — больше 5 ответов 5xx за 15 минут: сайт падает на запросах. Смотри Failures.
  - `swimhub-bg-errors` — исключение или лог Error за час у ProdAdmin или у фона сайта (вне запроса:
    пинг базы, мост кэша, напоминания). Смотри таблицу «Сбои фоновых служб» на `/Admin/AppInsights`.
  - `swimhub-ingestion-80` — принято больше 80 % дневного лимита (120 из 150 МБ). На 100 % Azure
    перестаёт принимать телеметрию до сброса в 10:00 UTC — сайт работает, но «слепнет». Причина —
    обычно шумный лог или цикл ошибок; смотри, какая таблица выросла (плитка «Принято сегодня»).
  - «Failure Anomalies - swimhub-ai» — бесплатное умное обнаружение Azure: необычный рост доли ошибок.
- **UptimeRobot** — письмо «down», когда `/readyz` не отвечает 5 минут (сайт или база лежат) — тогда
  это пункт 4, а не этот.

**Аварийно выключить телеметрию** (например, если она тормозит сайт или съела лимит не по делу):
`az webapp config appsettings set -g swimm-rg -n swimhub --settings Telemetry__Enabled=false -o none` —
сайт перезапустится и перестанет слать что-либо, строку подключения удалять не надо. Включить обратно —
то же с `true` (или удалить ключ). В ProdAdmin — `"Telemetry": { "Enabled": false }` в
`appsettings.ProdAdmin.Local.json`.

## Частые мелочи

- **ProdAdmin или `prodpsql` не подключаются к базе** («Connection refused», «no pg_hba.conf entry») —
  сменился домашний IP. Добавить правило firewall (старое потом удалить):
  `az postgres flexible-server firewall-rule create -g swimm-rg -s swimhub-pg -n home-<дата> --start-ip-address <ip> --end-ip-address <ip>`;
  текущий IP — `(Invoke-RestMethod https://api.ipify.org)`.
  **С 20.10.2026 это делает кнопка `swimm-api-prodadmin` сама** (`server/run-prodadmin.ps1` →
  `server/db/prodadmin-firewall.ps1`): IP не покрыт ни одним правилом — заводит или обновляет одно
  правило `auto-<имя машины>`, правила не копятся. Руками — тот же скрипт. Нужен `az login`.
  Диапазоном провайдера не открываем: рабочий IP — из пула частных клиентов Bezeq
  (147.235.192.0/19, ~8 тыс. чужих адресов), и завтрашний может прийти из другого блока.
  **С 21.12.2026 у машины Влада три правила** (решение Влада): постоянные `vladdell-work`
  (`79.177.135.198` — работа, по словам Влада адрес не меняется) и `vladdell-home`
  (`147.235.195.113` — дом) плюс плавающее `auto-vladdell` — его скрипт перезаписывает только при
  запуске с третьего адреса (телефон), дом и работа при этом остаются открыты. Если постоянный адрес
  всё-таки сменится, скрипт пустит через `auto-vladdell`, а устаревшее правило надо поправить руками
  (`firewall-rule update -n vladdell-home …`). ⚠ Абзац выше называет пул 147.235.x «рабочим» —
  запись от 20.10.2026; какой адрес чей, сверять с Владом, а не с этим абзацем.
- **`az` — только из PowerShell.** Git Bash переписывает аргументы `/home/...` в Windows-пути
  (так однажды сломался путь ключей Data Protection); если всё-таки bash — `MSYS_NO_PATHCONV=1`.
- **Секреты в чат и в git не попадают** — значения вводятся `Read-Host -AsSecureString` (вставка правой
  кнопкой мыши), проверяется только длина.
