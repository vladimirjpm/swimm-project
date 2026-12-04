namespace Swimm.Application.Dtos;

/// <summary>
/// Привязка импортируемого файла к многодневному событию.
/// EventId задан → дописываем день к существующему событию.
/// NewEventName задан (без EventId) → создаём новое событие с этим именем.
/// Оба null → обычное однодневное соревнование (поведение по умолчанию).
/// </summary>
/// <param name="OverwriteExisting">
/// Upsert-режим переимпорта (docs/plans/import-upsert-plan.md, Р6). По умолчанию false —
/// поведение не меняется: повторный импорт соревнования с уже загруженными результатами
/// отбивается ошибкой «Дубль». true → результаты матчатся по ключу заплыва/дорожки:
/// сматченные обновляются на месте, новые вставляются. НИКОГДА не удаляет — удаление
/// исчезнувших результатов включается отдельно флагом <see cref="DeleteMissing"/>.
/// </param>
/// <param name="DeleteMissing">
/// Опционально включает удаление «исчезнувших» результатов (есть в БД, нет в переимпортируемом
/// файле) при <see cref="OverwriteExisting"/>=true. По умолчанию false — переимпорт частичного
/// файла больше не сносит молча остальные результаты соревнования (инцидент 2026-07-20: 915 → 254
/// строк при переимпорте partial-файла с OverwriteExisting). Игнорируется, если OverwriteExisting=false.
/// Как и раньше, действует существующая защита медиа: строки с UserMedia/HubGroupMedia не
/// удаляются, а идут в счётчик SkippedWithMedia.
/// </param>
/// <param name="PointRuleClubsId">
/// Правило клубных очков для создаваемых соревнований (Э5). null — «Авто»: правило
/// подберётся по дате и типу (<c>CompetitionRuleResolver</c>), как и раньше. Проставляется
/// КАЖДОМУ созданному дню: правило хранится у соревнования, а не у события.
/// Существующие соревнования при переимпорте не трогаются — привязка меняется только
/// осознанно, на /Admin/Competitions.
/// </param>
/// <param name="PointRuleSwimmersId">То же для правила High Point.</param>
public sealed record ImportEventOptions(
    int? EventId,
    string? NewEventName,
    bool OverwriteExisting = false,
    bool DeleteMissing = false,
    int? PointRuleClubsId = null,
    int? PointRuleSwimmersId = null,

    /// <summary>
    /// При <c>DeleteMissing</c> НЕ удалять эстафетные строки, даже если их нет в файле.
    /// Нужно источникам, которые физически не несут эстафет: пособытийные страницы loglig
    /// печатают команду, но не её состав, поэтому эстафеты такого соревнования остаются
    /// от PDF-импорта (решение Влада, docs/data-integrity.md §10). Без флага «удалить
    /// лишнее» снесло бы их вместе со старыми личными строками.
    /// </summary>
    bool PreserveRelays = false,

    /// <summary>
    /// Зеркало <see cref="PreserveRelays"/>: при <c>DeleteMissing</c> НЕ удалять ЛИЧНЫЕ строки.
    /// Файл несёт одни эстафеты (пособытийные страницы loglig с составом, <c>--pull-events
    /// --relays-only</c>, Р107) — их и заменяем, а личные строки соревнования остаются как есть.
    /// </summary>
    bool PreserveIndividuals = false,

    // ── Флаги соревнования из превью затягивания ──────────────────────────────
    // Все nullable: null = «не трогать» (парсер/существующая запись решают сами),
    // значение = решение человека в превью, оно главнее. Раньше их проставляли РУКАМИ
    // после импорта, в панели строки, и про них забывали.

    /// <summary>Вручают медали (Awards). Предлагается по регламенту (מדליות).</summary>
    bool? IsAward = null,

    /// <summary>Чемпионат Израиля (🏆). Предлагается по названию и по регламенту.</summary>
    bool? IsChampionship = null,

    /// <summary>Мастерс-соревнование. Предлагается по разобранному файлу.</summary>
    bool? IsMasters = null,

    /// <summary>Клубный зачёт не ведётся. Предлагается, когда loglig показал «зачёта нет».</summary>
    bool? ClubPointsDisabled = null,

    /// <summary>
    /// КУРС соревнования: длина бассейна («25m»/«50m») или «openwater» (<c>WaterKinds</c>) —
    /// один токен на площадку и длину. Переопределяет и то, что распознал парсер, и догадку
    /// по названию, ДО построения ключа соревнования — курс входит в ключ идентичности
    /// (Name|Date|курс), и менять его после импорта значит плодить дубль.
    /// </summary>
    string? PoolType = null,

    /// <summary>
    /// Р119: импортировать файл одной датой, даже если у этого compID в базе уже есть дни с
    /// другими датами и файл покрывает их строки (<c>CollapsedProtocolRule</c>). По умолчанию
    /// false — такой импорт откатывается: свёрнутый протокол положил бы те же результаты дублем
    /// (e62). Взводит его ТОЛЬКО одиночный импорт из превью /Admin/Competitions — галочка
    /// «Я проверил — импортировать всё равно» (решение Влада 23.11): правило может ошибиться
    /// (день соседнего compID без штампа в общем событии). Пачка, results-auto, эстафеты
    /// loglig и CLI <c>--repull</c> флаг не ставят никогда.
    /// </summary>
    bool AllowCollapsedProtocol = false,

    /// <summary>
    /// Р124: импорт дня, который лежит на loglig отдельным соревнованием («Затянуть этот день»).
    /// Сам импорт поле не читает — его читает фон после импорта: собрать дни в событие, аудит,
    /// промежуточные и id игроков loglig по номеру СОСЕДА (у записи федерации — номер другого дня).
    /// Ставит только <c>ISiblingDayPullService.ImportAsync</c>.
    /// </summary>
    SiblingDayTarget? SiblingDay = null);

public class ImportResult
{
    public int TotalRows { get; set; }
    public int Created { get; set; }
    public int Skipped { get; set; }
    public int Errors { get; set; }
    public List<string> ErrorMessages { get; set; } = [];
    public List<string> DiagnosticLog { get; set; } = [];
    public string Message { get; set; } = string.Empty;

    /* === Upsert-счётчики (OverwriteExisting=true); нули в обычном режиме === */

    /// <summary>Сматченные результаты, обновлённые на месте (Id сохранён).</summary>
    public int Updated { get; set; }
    /// <summary>Новые результаты, вставленные при upsert-переимпорте (подмножество Created).</summary>
    public int Inserted { get; set; }
    /// <summary>Исчезнувшие результаты, реально удалённые (без медиа).</summary>
    public int Deleted { get; set; }
    /// <summary>Исчезнувшие результаты, НЕ удалённые из-за навешанного UserMedia/HubGroupMedia — разберитесь руками.</summary>
    public int SkippedWithMedia { get; set; }

    /* === Сверка с файлом (Д1, docs/data-integrity.md) === */

    /// <summary>Человекочитаемый итог сверки «файл против БД» — показывается в панели затягивания.</summary>
    public string Reconciliation { get; set; } = string.Empty;

    /// <summary>Заплывов, где число строк в файле и в БД не совпало. &gt;0 — разбираться.</summary>
    public int ReconciliationMismatches { get; set; }

    /* === Прогон реестра проверок (Д5, решение Р13) === */

    /// <summary>Человекочитаемый итог прогона всех проверок данных; пусто — прогон не делался.</summary>
    public string DataChecks { get; set; } = string.Empty;

    /// <summary>Открытых находок уровня Error после импорта.</summary>
    public int DataCheckErrors { get; set; }

    /// <summary>Открытых находок уровня Warning после импорта.</summary>
    public int DataCheckWarnings { get; set; }

    /// <summary>
    /// Сколько строк легло сразу с РУЧНОЙ пометкой «недостоверно» — галочка в превью
    /// у заплыва, который бьёт рекорд. 0 — обычный случай.
    /// </summary>
    public int SuspectFlagged { get; set; }

    /// <summary>Соревнования (дни), которых коснулся импорт, — по ним фон находит новый день (Р124).</summary>
    public List<int> CompetitionIds { get; set; } = [];

    /// <summary>Итог шага фона сразу после импорта (Р124: день собран в событие) — строкой в панели; null — шага не было.</summary>
    public string? FollowUp { get; set; }

    /// <summary>Событие, в которое лёг день (Р124), — панель выбирает его строку после перезагрузки.</summary>
    public int? FollowUpEventId { get; set; }
}

/// <summary>Существующее (по ключу (Name|SubName)|Date|PoolType) соревнование, найденное для дня из превью.</summary>
/// <param name="ExistingResultCount">
/// Кол-во строк Results у сматченного соревнования (0/null — если матча нет). Используется UI
/// для предупреждения о потенциальном массовом удалении при OverwriteExisting=true с неполным файлом.
/// </param>
/// <param name="MatchWarning">Р118: ключ и compID указали на разные соревнования либо дата compID
/// неоднозначна — текст для предупреждения в превью; null — всё однозначно.</param>
public sealed record ExistingCompetitionMatch(
    string Competition,
    string Date,
    int? ExistingCompetitionId,
    string? ExistingCompetitionName,
    int? ExistingResultCount = null,
    string? MatchWarning = null);

public class ClearResult
{
    public int Total { get; set; }
    public int Results { get; set; }
    public int Competitions { get; set; }
    public int CompetitionEvents { get; set; }
    public int Clubs { get; set; }
    public int Swimmers { get; set; }
    public int Relays { get; set; }
    public int Galleries { get; set; }
    public int GalleryItems { get; set; }
    public int Countries { get; set; }
    public int ImportHistory { get; set; }
}

public class DeleteCompetitionResult
{
    public int CompetitionId { get; set; }
    public string CompetitionName { get; set; } = string.Empty;
    public int Results { get; set; }
    public int Relays { get; set; }
    public int GalleryItems { get; set; }
    public int Galleries { get; set; }
    public int ImportHistory { get; set; }
    /// <summary>Удалённые URL-ы результатов (по OrgCompId), если этот OrgCompId больше нигде не использовался.</summary>
    public int ResultUrls { get; set; }
    /// <summary>Пловцы-сироты, удалённые вместе с соревнованием (не осталось результатов и связей).</summary>
    public int Swimmers { get; set; }
}
