namespace Swimm.API.Pages.Admin.Shared;

/// <summary>Документ раздела Docs: путь от корня репозитория (прямые слэши), заголовок, о чём он.</summary>
public sealed record DocEntry(string Path, string Title, string About);

/// <summary>Подкатегория раздела Docs — пункт сайдбара <c>/Admin/Docs/{Key}</c>.</summary>
public sealed record DocSection(string Key, string Title, string Subtitle, IReadOnlyList<DocEntry> Docs);

/// <summary>
/// Раздел админки «Документация» (решение Влада 11.09.2026): какие MD из репозитория
/// показывать и в какой подкатегории. Добавить документ = строка здесь — как ApiCatalog
/// для /Admin/Api. Сами тексты живут в репозитории и правятся там; админка их только
/// показывает, копий нет — поэтому и устареть отдельно от репозитория им нечему.
/// </summary>
public static class DocsCatalog
{
    public static readonly IReadOnlyList<DocSection> Sections =
    [
        new("important", "Самое важное", "выжимка правил и решений, которые нельзя потерять",
        [
            new("docs/important.md", "Самое важное", "одна страница: имена, медали, сезон, качество данных, кэш, как работаем"),
            new("README.md", "Что это за проект", "обзор и быстрый старт"),
            new("docs/ROADMAP.md", "Роадмап", "фазы, этапы и их статусы"),
            new("docs/plans/README.md", "Рабочие планы", "активные планы и открытые решения, ждущие ответа"),
            new("docs/deploy.md", "Прод: выкатка и аварии", "что где, как выкатить, импорт и данные, что делать, если сломалось (бэкапы 14 дней)"),
            new("docs/pull-to-prod.md", "Затянуть соревнование в прод", "пути А–Г, идущее соревнование по дням, эстафеты, сшивка старт-листа, журнал (скилл /pull-to-prod)"),
            new("docs/inbox-status-guide.md", "«Что качать» — страница для друга", "/api/inbox/status с ключом: что значит каждая колонка и метка, что качать руками, JSON для программ"),
            new("docs/loglig-429.md", "loglig и 429", "loglig закрывает нам доступ: состояние, правила Влада, порядок возврата — единственное место по теме"),
            new("docs/dashboard-check.md", "Проверка дашборда", "что агент чинит сам, что несёт Владу; команды против прода, журнал прогонов (скилл /myswimm-dashboard-check)"),
            new("docs/workouts/README.md", "Занести тренировку с листа", "лист тренера → workout занятия на проде, посещение по картинке, уровни по цвету, журнал толкований"),
        ]),
        new("rules", "Правила", "как устроена работа с кодом и что обязано держаться",
        [
            new("CLAUDE.md", "Правила репозитория", "сборка, база, миграции, auth, грабли — главный гайд"),
            new("docs/pre-push-rules.md", "Перед push", "«поменял X → обнови Y»"),
            new("client/CLAUDE.md", "Фронтенд", "стек, маршруты, компоненты, темы, время заплыва"),
            new("server/Swimm.Application/CLAUDE.md", "Граница Clean Architecture", "что можно слою Application"),
            new(".github/copilot-instructions.md", "Архитектура и конвенции кода", "где какой код и как называть"),
            new("docs/season-boundary-rule.md", "Сезон", "календарный и витринный сезон"),
            new("docs/ui-components.md", "Реестр UI-компонентов", "что уже есть — перед тем, как верстать своё"),
            new("docs/design-colors.md", "Цвета сайта", "обе палитры (Deep / Results) в светлой и тёмной теме, медали, рекорды, метки — справочник для дизайна"),
            new("docs/admin-pages/README.md", "Карта админки", "одна справка на страницу"),
        ]),
        new("decisions", "Решения", "что решено, почему, и журналы решений",
        [
            new("docs/ARCHITECTURE.md", "Архитектура", "принципиальные решения, швы, кэш"),
            new("docs/data-integrity.md", "Целостность данных", "инварианты, журнал решений и инцидентов"),
            new("docs/investigations/README.md", "Разборы багов данных", "большие разборы «в источнике одно, у нас другое»: корень, цифры, решения, как повторить проверку"),
            new("docs/competition-overview-cards.md", "Места, медали, очки", "два набора мест, что считается медалью"),
            new("docs/masters-records-rules.md", "Мастерс-рекорды: как признают", "MSW 5.3: какой старт годится, хронометраж, заявка за 60 дней"),
            new("docs/relays.md", "Эстафеты", "модель RelayMembers, журнал фиксов"),
            new("docs/media-page.md", "Медиа", "My media, публикации, видимость"),
            new("docs/plans/cache-tags-plan.md", "Кэш", "сброс по меткам, готовность к Redis"),
            new("docs/plans/cache-row-precision-plan.md", "Кэш: точность до строки", "метки строк и служебных колонок, правило сужения"),
            new("docs/plans/club-subscribers-plan.md", "Клуб — не группа", "почему у клуба нет подписчиков"),
            new("docs/plans/records-world-compare-plan.md", "Рекорды против мирового", "карточки вместо строк; у немастерских правая часть пока пуста"),
            new("docs/plans/world-junior-records-plan.md", "Мировые юниорские (WJR)", "World Junior: источник wa-junior (JSON WA), матч по полосе, таб на /records — сделано"),
            new("docs/plans/records-freshness-plan.md", "Свежесть рекордов", "журнал проверок источников и дата «checked» на витрине — сделано"),
            new("docs/plans/records-relays-plan.md", "Эстафеты в рекордах", "пол mixed ≠ none, WJR-эстафеты, метки рекордов у эстафет, Mixed на /records — сделано"),
            new("docs/plans/en-names-handoff.md", "Английские имена пловцов", "проверка EN ↔ иврит, сторож импорта, --fix-en-names по карточке loglig"),
            new("docs/plans/loglig-request-levels-plan.md", "Уровни обращений к loglig :2053", "уровень 1 / 2 для фоновых служб: слоты, окно, сколько запросов на соревнование"),
            new("docs/plans/data-sources-plan.md", "Источники данных кроме loglig", "другие страны, другие PDF/CSV: что уже общее, что привязано к loglig, шаги И1–И6"),
            new("docs/plans/test-personas-plan.md", "Тестовые персонажи", "utest-аккаунты, тест-группы IsTest, сидер и dev-переключатель"),
            new("docs/plans/family-favorites-plan.md", "Семья в избранном", "родителю без прав; семья — пометка избранного, страница My favorites"),
            new("docs/plans/lane-plans-plan.md", "Уровни и дорожки", "уровни пловцов группы и план дорожек на дату; видят только участники"),
            new("docs/plans/entity-hero-roles-plan.md", "Шапка, роли, RSVP (8.15)", "табы по ролям, «иду на тренировку», дорожки 3b, «On break»; доверие Trusted и жалобы Report — в data-integrity"),
            new("docs/plans/series-emblem-plan.md", "Значок серии турнира", "картинка байтами в базе, уменьшение в браузере, публичный адрес с хэшем; на витрине пока не показан"),
            new("docs/plans/account-deletion-plan.md", "Удаление аккаунта", "кнопка Delete account и /Admin/Users: что уходит, что остаётся, решения Р1–Р7, ревью безопасности"),
        ]),
    ];

    /// <summary>
    /// Файлы вне <c>docs/</c>, которые можно открыть по ссылке из документа. Остальное вне
    /// <c>docs/</c> админка не показывает: страница читает файлы с диска, и белый список —
    /// граница того, что она вообще может прочитать.
    /// </summary>
    private static readonly HashSet<string> ExtraAllowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "README.md",
        "CLAUDE.md",
        "AGENTS.md",
        "client/CLAUDE.md",
        "server/Swimm.Application/CLAUDE.md",
        ".github/copilot-instructions.md",
    };

    /// <summary>Можно ли показать файл: MD под <c>docs/</c> или из белого списка, без выхода вверх.</summary>
    public static bool IsAllowed(string path) =>
        path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
        && !path.Contains("..")
        && !path.StartsWith('/')
        && !path.Contains('\\')
        && (path.StartsWith("docs/", StringComparison.OrdinalIgnoreCase) || ExtraAllowed.Contains(path));
}
