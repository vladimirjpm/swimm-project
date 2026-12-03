# /Admin/Swimmers/Loglig — привязка к loglig.com

Файлы: `Pages/Admin/Swimmers/Loglig.cshtml(.cs — прокидывает Loglig:SeasonId)`, скрипт
`wwwroot/js/admin/swimmers-loglig.js` (сезон — `window.__LOGLIG_SEASON` inline перед ним);
API `LogligAdminController` (`/api/admin/loglig`): list (query/status/take),
config (searchConfigured), find, set, unlink, batch (take≤200).
Сервисы: `LogligLinkService` (оркестрация), `SerperCandidateSearchProvider` (поиск),
`LogligClient` (карточка), `LogligMatchService` (сверка). План: `docs/loglig-id-plan.md`.

Логика: «Find loglig ID» — поиск по имени через serper.dev → карточки → сверка
(дата+дистанция+стиль+время ±20мс, год рождения); ровно один AutoVerify → привязка
Verified/auto, иначе список кандидатов с кнопкой «Привязать». Ручная привязка ссылкой
(ID извлекает JS, на сервер только int — анти-SSRF). Verified залочен до «Отвязать».
«Батч ×20» — платные Serper-запросы (подтверждение). Ссылки на карточки — с
`?seasonId=` из конфига `Loglig:SeasonId` (без него loglig отдаёт 500!).
Краудсорс-предложения пользователей (Suggested/Rejected) видны в статусах; ночные
джобы: LogligSuggestionVerification (вкл по умолчанию), LogligBatch (выкл).

**Не единственный вход.** Тем же `POST /api/admin/loglig/set` привязывают из двух других
мест: находки `/Admin/Health` и **превью затягивания** (карточка «Файл побьёт рекордов» —
см. [competitions.md](competitions.md), «Рекорды в превью»). Логика привязки живёт только
здесь; те экраны лишь зовут этот эндпоинт. «Найти» в находке Health зовёт `find`.

**Источник `row-player` (Р132, 03.12.2026).** Без поиска и сети: шаг игроков после импорта
привязывает карточку без loglig-id к игроку её строк протокола, если игрок у всех строк один, а
имя и год совпали (`ILogligLinkService.LinkFromRowPlayersAsync`). Прошлые старты —
`--link-row-players [--competition <id>] [--apply]`. В таблице такие привязки — `Verified` с источником `row-player`.

## Ожидание — колесико (03.12.2026)

«Загрузка…» списка и «Батч идёт (до пары минут)…» — с колесиком, кнопка батча занята (`adminBusy`) до ответа; сбой подпись снимает. Общий компонент — [uipreview.md](uipreview.md).
