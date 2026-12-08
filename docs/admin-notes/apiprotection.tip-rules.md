# Какой параметр крутить

Проверено: 08.12.2026

| Хочу | Параметр | Где |
|---|---|---|
| Выключить ступень по разнообразию | `ReadApiDiversityStage2` = false | /Admin/Settings |
| Реже срабатывать на обход списков | поднять `ReadApiDiversityCompetitionsPerHour` (100), `ReadApiDiversitySwimmersPerHour` (200) | /Admin/Settings |
| Остановить конкретного вора | `ReadApi__Degrade__ForceStage3__0` = его адрес | App Service |
| Пустить своих без ступеней | `ReadApi__Degrade__AlwaysAllow__0` = адрес / подсеть / `u:<id>` | App Service |
| Мягче или жёстче по числу запросов | `ReadApi__Degrade__Stage1PerHour` / `Stage2PerHour` / `Stage3PerHour` | App Service |
| Ступень 2 без урезания выводов | `ReadApi__Degrade__StripDerived` = false | App Service |
| Выключить все ступени | `ReadApi__Degrade__Enabled` = false | App Service |

/Admin/Settings действует сразу (правка из ProdAdmin доходит до прода мостом кэша, не позже 5 минут).
App Service — Azure Portal → swimhub-web → Environment variables; сохранение перезапускает сайт и
обнуляет счётчики часа. Полный список с умолчаниями — блок «Параметры защиты» внизу страницы.
