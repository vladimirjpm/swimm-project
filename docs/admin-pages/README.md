| /Admin/ApiProtection | [apiprotection.md](apiprotection.md) | **Защита читающего API от выкачки** (З2б): плитки (запросы, отказы 429, подозрительные, клиентов в пике), лимит и пороги, график запросов/429, топ клиентов (суточные хэши), подозрительные клиенты; только просмотр, читает записи сайта из Log Analytics; три состояния «нет данных» |
# docs/admin-pages — карта админки

**Конвенция:** один MD на страницу админки. Имя файла = маршрут без `/Admin/`,
в нижнем регистре, `/` → `-`: `/Admin/Swimmers/Loglig` → `swimmers-loglig.md`,
дашборд `/Admin` → `index.md`. Новая страница в `Pages/Admin/**` = новый MD здесь
(и строка в списке ниже) — это часть definition of done.

Каждый MD отвечает на: что делает страница, какие файлы (cshtml/контроллер/сервис),
какие API дергает, ключевые особенности/грабли.

| Маршрут | MD | Суть |
|---|---|---|
| /Admin | [index.md](index.md) | Дашборд: пользователи, роли, статистика, «требует внимания» |
| /Admin/Health | [health.md](health.md) | **Здоровье данных**: единый реестр проверок целостности, находки со статусами, история прогонов |
| /Admin/Swimmers | [swimmers.md](swimmers.md) | Дубли пловцов: кандидаты, dry-run, склейка, сироты; клуб пловца (правка, закрепление, журнал смен) |
| /Admin/Swimmers/Loglig | [swimmers-loglig.md](swimmers-loglig.md) | Привязка пловцов к loglig.com |
| /Admin/Clubs | [clubs.md](clubs.md) | Дубли клубов: кандидаты, dry-run, склейка |
| /Admin/Competitions | [competitions.md](competitions.md) | Соревнования: справочник БД + входящие isr.org.il одним списком (CRUD + импорт) |
| /Admin/Results | [results.md](results.md) | Ручная правка отдельного результата (опечатки протокола) |
| /Admin/Competitions/MoveResults | [competitions-moveresults.md](competitions-moveresults.md) | Массовый перенос результатов между соревнованиями (склейка дублей) |
| /Admin/Competitions/AssignRules | [competitions.md](competitions.md#привязка-правил-очков-э4) | Массовая привязка правил очков к соревнованиям |
| /Admin/Categories | [categories.md](categories.md) | Категории соревнований (бейджи) |
| /Admin/Styles | [styles.md](styles.md) | Справочник стилей плавания (CRUD, посевные защищены) |
| /Admin/VenuePools | [venuepools.md](venuepools.md) | Справочник «место → длина бассейна» (П4): места, написания, двусмысленные; неизвестные места «Входящих» |
| /Admin/Records | [records.md](records.md) | Рекорды и нормативы уровней |
| /Admin/PointsRules | [pointsrules.md](pointsrules.md) | Правила начисления очков: клубный зачёт и High Point (CRUD, шкалы, клонирование версий) |
| /Admin/Series | [series.md](series.md) | **Серии турниров**: повторяющиеся соревнования, их части, версии регламента и награды («Official awards»), привязка выпусков; **значок серии** (загрузка, предпросмотр) |
| /Admin/HubGroups | [hubgroups.md](hubgroups.md) | Группы SwimHub |
| /Admin/HubGroupClubRequests | [hubgroupclubrequests.md](hubgroupclubrequests.md) | Заявки групп на статус клуба |
| /Admin/MediaReports | [mediareports.md](mediareports.md) | Жалобы «Report» на фото/видео: кто, почему; «Оставить» / «Снять» |
| /Admin/Import | [import.md](import.md) | Импорт соревнований (JSON/PDF) и рекордов |
| /Admin/ImportHistory | [importhistory.md](importhistory.md) | История импортов |
| /Admin/Media | [media.md](media.md) | Проверка живости ссылок UserMedia (битые 404) |
| /Admin/Users | [users.md](users.md) | Пользователи и сессии |
| /Admin/Audit | [audit.md](audit.md) | Журнал ручных мутаций (аудит «кто/что/когда») |
| /Admin/Db | [db.md](db.md) | Схема БД |
| /Admin/Api | [api.md](api.md) | Каталог эндпоинтов + браузер данных |
| /Admin/Cache | [cache.md](cache.md) | Как устроен кэш: кто сколько держит в браузере и на сервере (таблица из кода), как сбрасывается, правила под Redis, кнопка сброса |
| /Admin/Jobs | [jobs.md](jobs.md) | **Фоновые службы** (мониторинг, 20.11.2026): шесть счётчиков, зоны «где выполняется», виды «Таймлайн» и «Стена» с переключателем, панели «Требует внимания / Идёт сейчас / Ближайшие запуски», панель деталей службы (ошибка, факты, настройки, история прогонов, «Что изменилось»); рисуется на клиенте из `GET /api/admin/jobs/monitor`, опрос 30 с |
| /Admin/AppInsights | [appinsights.md](appinsights.md) | **Телеметрия прод-сайта** из Azure Application Insights: плитки (запросы, 5xx, p95, исключения, Postgres, приём), частые исключения, медленные операции, ошибки по маршруту, сбои фона; период и роль; три состояния «нет данных» |
| /Admin/Settings | [settings.md](settings.md) | Параметры приложения (in-memory settings) |
| /Admin/Services | [services.md](services.md) | **Сайты и кабинеты проекта**: Azure, GitHub, Cloudflare, Resend, Google, источники данных — зачем каждый и ссылки |
| /Admin/Docs/{section} | [docs.md](docs.md) | **Документация** репозитория в админке: Important / Rules / Decisions / Admin notes, MD читается с диска |
| (на любой странице) | [admin-notes.md](admin-notes.md) | **Справки админки** «ⓘ»: MD-файлы `docs/admin-notes/`, значок по ключу `data-note` с попапом; `GET /api/admin/notes`; список — `/Admin/Docs/notes` |
| /Admin/UiPreview | [uipreview.md](uipreview.md) | Витрина компонентов админки |

Общее для всех страниц: Razor Pages в `server/Swimm.API/Pages/Admin/**`,
layout `_Layout.cshtml`, сайдбар — `Shared/AdminUi.cs` (массив `AdminNavItem`).
Все admin-API — `[Authorize(Roles="Admin")]` + `[AutoValidateAntiforgeryToken]`
(JS шлёт заголовок `X-XSRF-TOKEN` из `_csrfToken`). В Development работает
DevAdminBypass (синтетический админ без логина). CSS — общий Tailwind-бандл
`wwwroot/css/admin.min.css` (`npm run css:build` при новых классах).

Большой скрипт страницы — отдельным файлом `wwwroot/js/admin/<страница>.js` (09.10.2026 —
Competitions, Import, Dashboard; 10.10.2026 — Api, Health, Clubs, Swimmers, Swimmers/Loglig, Db,
Settings, Records, Results, ImportHistory, PointsRules; имя файла — как у MD страницы). Inline
остались скрипты короче ~60 строк и общие партиалы (`_Layout`, `_ConfirmDialog`, `_CacheReset`,
HubGroups) — выносить их незачем. Вынос — `server/tools/refactor/extract_admin_js.py`, сверка —
`admin_page_snapshot.py` там же (что браузер исполнял до и после). Подключение —
`<script src="~/js/admin/….js" asp-append-version="true">` в `@section Scripts`; значения из
Razor (`@Model…`) — маленьким inline-скриптом ПЕРЕД ним или data-атрибутами. Классический
скрипт, не модуль: функции из `onclick` разметки остаются глобальными. Tailwind видит классы
в этих файлах через `@source` в `Styles/admin.css`; CI (job «Бандл админки пересобран»)
прогоняет по ним `node --check` — синтаксическая ошибка гасит весь скрипт страницы молча.

Пагинация списков — общий партиал `Shared/_Pagination.cshtml` (модель
`PaginationModel(Page, TotalPages, PrevUrl, NextUrl)`; URL соседних страниц
считает сам список, т.к. параметры фильтров у всех разные). Используется на
Competitions, Records, Audit.
