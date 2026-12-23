# Какой параметр крутить

Проверено: 22.12.2026

| Хочу | Параметр | Где |
|---|---|---|
| Выключить ступень по разнообразию | `ReadApiDiversityStage2` = false | /Admin/Settings |
| Реже срабатывать на обход списков | поднять `ReadApiDiversityCompetitionsPerHour` (100), `ReadApiDiversitySwimmersPerHour` (200) | /Admin/Settings |
| Мягче или жёстче к ботам (curl, ClaudeBot, GPTBot…) | `ReadApiBotStage1PerHour` (60) / `ReadApiBotStage2PerHour` (120) / `ReadApiBotStage3PerHour` (300), `ReadApiBotDiversityPerHour` (30); выключить — `ReadApiBotLimits` = false | /Admin/Settings |
| Сколько запросов ботов выполнять одновременно | `ReadApiBotConcurrentPerClient` (2), `ReadApiBotConcurrentTotal` (4), ожидание места `ReadApiBotConcurrentWaitSeconds` (15) | /Admin/Settings |
| Страницы клубов занимают подключения к базе | `ClubOverviewConcurrent` (3) — сколько обзоров клубов считается разом; меньше — бережнее к базе, дольше очередь | /Admin/Settings |
| Ловить «робота под видом браузера» реже или чаще | `ReadApiPagePacePerMinute` (20 страниц в минуту); выключить — `ReadApiPagePaceStage2` = false | /Admin/Settings |
| Остановить клиента, который грузит сайт | `ReadApi__Degrade__ForceStage3__0` = его адрес | App Service |
| Пустить своих без ступеней | `ReadApi__Degrade__AlwaysAllow__0` = адрес / подсеть / `u:<id>` | App Service |
| Мягче или жёстче по числу запросов | `ReadApi__Degrade__Stage1PerHour` / `Stage2PerHour` / `Stage3PerHour` | App Service |
| Ступень 2 без урезания выводов | `ReadApi__Degrade__StripDerived` = false | App Service |
| Выключить все ступени | `ReadApi__Degrade__Enabled` = false | App Service |

/Admin/Settings действует сразу (правка из ProdAdmin доходит до прода мостом кэша, не позже 5 минут).
App Service — Azure Portal → swimhub-web → Environment variables; сохранение перезапускает сайт и
обнуляет счётчики часа. Полный список с умолчаниями — блок «Параметры защиты» внизу страницы.
