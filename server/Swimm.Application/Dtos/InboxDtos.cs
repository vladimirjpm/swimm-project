namespace Swimm.Application.Dtos;

/// <summary>
/// Факты об одном соревновании ISR из базы — вход <c>InboxStatusRules.Build</c>
/// (docs/plans/azure-inbox-plan.md §7-бис). Первая версия собирается из того, что уже есть:
/// «Входящие», заявки, журнал заборов старт-листа, затянутые дни. Журнала папки
/// (<c>Sys_InboxFiles</c>, И1) ещё нет.
/// </summary>
public sealed record InboxStatusFacts
{
    public int OrgCompId { get; init; }
    public string Name { get; init; } = "";
    public string? Venue { get; init; }
    public DateOnly Start { get; init; }
    public DateOnly End { get; init; }
    public int? LogligId { get; init; }

    /// <summary>Пропало из списка isr.org.il (<c>MissingSince</c>) — похоже на отмену.</summary>
    public bool Cancelled { get; init; }

    /// <summary>Строк заявок в базе по этому compID.</summary>
    public int Entries { get; init; }

    public DateTime? LastPullAt { get; init; }

    /// <summary>ok | partial | empty | error — у последнего забора старт-листа.</summary>
    public string? LastPullStatus { get; init; }

    /// <summary>Сумма «סה"כ נרשמים» программы loglig (записалось). null — программу ещё не читали.</summary>
    public int? LogligRegistered { get; init; }

    /// <summary>Сумма «סה"כ משתתפים» программы loglig (участвует). 0 — посева ещё нет.</summary>
    public int? LogligParticipants { get; init; }

    /// <summary>Есть затянутые результаты хотя бы за один день.</summary>
    public bool ProtocolPulled { get; init; }

    /// <summary>Затянутый протокол помечен «неполный» и не принят как есть (Р114).</summary>
    public bool ProtocolPartial { get; init; }

    /// <summary>PDF на isr.org.il признан пустым (<c>EmptySourceAt</c>).</summary>
    public bool EmptySource { get; init; }

    /// <summary>
    /// Разбор регламента (תקנון) сохранён: у <c>CompetitionMeetInfos</c> этого compID заполнен
    /// <c>RegulationAnalysisJson</c> (09.12.2026, Р139). Без него results-auto строку не затягивает.
    /// </summary>
    public bool RegulationSaved { get; init; }

    /// <summary>Откуда разбор: <c>loglig</c> | <c>pdf</c> (<c>RegulationSources</c>). null — не сохранён.</summary>
    public string? RegulationSource { get; init; }

    /// <summary>Когда разбор сохранили (<c>RegulationCheckedAt</c>).</summary>
    public DateTime? RegulationCheckedAt { get; init; }

    /// <summary>
    /// Ссылка на регламент loglig (<c>ShowLeagueDoc/{docId}</c>), если забор её уже находил
    /// (<c>CompetitionMeetInfos.RegulationUrl</c>). null — номера документа не знаем (он только на странице :2053).
    /// </summary>
    public string? RegulationUrl { get; init; }

    /// <summary>Наш день с результатами (первый по id) — ссылка «на сайте». null — не затянуто.</summary>
    public int? SiteCompetitionId { get; init; }

    /// <summary>
    /// Какие файлы лежат в папке соревнования в хранилище — ключи <c>InboxDownloadRules</c>
    /// (<c>SL_ALL</c> / <c>REGULATION</c> / <c>RESULTS</c>). null — папку не читали (хранилище не настроено
    /// или не ответило): статусы <c>files</c> тогда по базе.
    /// </summary>
    public IReadOnlySet<string>? FolderFiles { get; init; }

    /// <summary>
    /// Стартовый лист, лежащий в папке, занесение не приняло (И2) — причина; null — отказа нет.
    /// Такой файл за «лежит в папке» не считается: нужен новый.
    /// </summary>
    public string? StartListRejected { get; init; }

    /// <summary>Дни с результатами в базе; <see cref="SplitsDays"/> — из них с промежуточными (<c>InboxDailyRules</c>).</summary>
    public IReadOnlySet<DateOnly> PulledDays { get; init; } = new HashSet<DateOnly>();
    public IReadOnlySet<DateOnly> SplitsDays { get; init; } = new HashSet<DateOnly>();

    /// <summary>Когда (UTC) в папку положены <c>results.pdf</c> и <c>results-splits.pdf</c>; null — файла нет.</summary>
    public DateTime? ResultsFileAt { get; init; }
    public DateTime? SplitsFileAt { get; init; }

    /// <summary>Попытки скачать PDF с промежуточными — из журнала отчётов.</summary>
    public InboxAttempts? SplitsAttempts { get; init; }

    /// <summary>Ключи разовых образцов (<c>InboxSampleRules</c>), уже лежащих в папке; null — папка не прочитана.</summary>
    public IReadOnlySet<string>? SamplesInFolder { get; init; }

    /// <summary>Попытки скачать образцы из журнала отчётов: ключ образца → попытки.</summary>
    public IReadOnlyDictionary<string, InboxAttempts?> SampleAttempts { get; init; } = new Dictionary<string, InboxAttempts?>();

    /// <summary>
    /// За сколько дней до старта служба start-list уровня 1 берётся за соревнование (настройка
    /// <c>StartListL1WindowDays</c>, умолчание 3). Раньше стартовый лист и таканон в <c>files</c> — <c>waiting</c>.
    /// </summary>
    public int DownloadWindowDays { get; init; } = Mapping.StartListSweepOptions.Default.L1WindowDays;

    /// <summary>Правила слотов уровня 1 — из них число попыток в день (<c>InboxAttemptRules</c>).</summary>
    public Mapping.StartListSweepOptions Sweep { get; init; } = Mapping.StartListSweepOptions.Default;

    /// <summary>Попытки скачать стартовый лист из <c>links.json</c> папки; null — файла или полей нет.</summary>
    public InboxAttempts? StartListAttempts { get; init; }

    /// <summary>Дни, где предварительные уже расставлены, а вечерних финалов ещё нет (<c>StartListEveningRules</c>).</summary>
    public IReadOnlySet<DateOnly> FinalsPendingDays { get; init; } = new HashSet<DateOnly>();

    /// <summary>Попытки по таканону, результатам и поиску loglig-id — из журнала отчётов (<c>Sys_InboxAttempts</c>).</summary>
    public InboxAttempts? RegulationAttempts { get; init; }
    public InboxAttempts? ResultsAttempts { get; init; }
    public InboxAttempts? LogligIdAttempts { get; init; }

    /// <summary>Когда друг последний раз сообщил «таканон найден» (UTC); null — не сообщал.</summary>
    public DateTime? RegulationFoundAt { get; init; }

    /// <summary>Ссылка на таканон из отчёта друга — когда своей (<see cref="RegulationUrl"/>) нет.</summary>
    public string? ReportedRegulationUrl { get; init; }
}

/// <summary>
/// Ссылка в колонке «Ссылки» (<c>InboxLinkRules</c>). <paramref name="Kind"/>: <c>regulation</c> | <c>regulation-page</c>
/// (номера документа нет — страница loglig с кнопкой «תקנון») | <c>start-list</c> (SL одного дня) | <c>results-pdf</c> |
/// <c>site</c> (наша страница, путь от корня сайта).
/// </summary>
public sealed record InboxLinkDto(string Kind, string Text, string Url);

/// <summary>
/// Файл соревнования в поле <c>files</c> (<c>InboxDownloadRules</c>). <paramref name="Url"/> — откуда качать
/// (null у регламента, пока номер документа loglig не знаем); <paramref name="Filename"/> — под каким именем
/// положить в папку; <paramref name="Status"/>: <c>waiting</c> | <c>to_download</c> | <c>downloaded</c> | <c>redownload</c>;
/// <paramref name="StatusDetails"/> — у <c>SL_ALL</c> «записалось/участвует» с loglig (<c>391/0</c>), иначе null.
/// <paramref name="Rejected"/> — файл, что лежит в папке, не подошёл: причина (И2); нужен новый.
/// </summary>
public sealed record InboxFileDto(
    string? Url, string Filename, string Status,
    [property: System.Text.Json.Serialization.JsonPropertyName("status_details")] string? StatusDetails = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    InboxCheckDto? Check = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Rejected = null);

/// <summary>
/// Попытки друга из <c>links.json</c> (<c>InboxAttemptRules</c>): когда пробовал последний раз, за какой день
/// счётчик и сколько раз пробовал в тот день.
/// </summary>
public sealed record InboxAttempts(DateTimeOffset? CheckedAt, DateOnly? AttemptDate, int AttemptsToday);

/// <summary>
/// Блок <c>check</c> у файла, который ещё не скачан: сколько попыток в день положено, сколько сделано сегодня,
/// когда была последняя и когда следующая (время — по Израилю; null — можно сейчас).
/// </summary>
public sealed record InboxCheckDto(int ChecksPerDay, int AttemptsToday, DateTimeOffset? LastCheckedAt, DateTimeOffset? NextCheckAt);

/// <summary>Ответ <c>GET /api/inbox/status</c> (JSON) — он же модель HTML-таблицы.</summary>
public sealed record InboxStatusDto
{
    public DateTime GeneratedAt { get; init; }

    /// <summary>Сегодня по Израилю.</summary>
    public DateOnly Today { get; init; }

    public DateOnly From { get; init; }
    public DateOnly To { get; init; }
    public IReadOnlyList<InboxCompetitionStatusDto> Competitions { get; init; } = [];

    /// <summary>Карточки пловцов loglig, которые нужны, чтобы что-то выяснить (<c>InboxCardRules</c>).</summary>
    public IReadOnlyList<InboxCardDto> Cards { get; init; } = [];

    /// <summary>Что делать сейчас, в порядке выполнения (<c>InboxTaskRules</c>). Пусто — заданий нет.</summary>
    public IReadOnlyList<InboxTaskDto> Tasks { get; init; } = [];
}

/// <summary>
/// Задание из списка <c>tasks</c>: <paramref name="Id"/> — его шлют в отчёте; <paramref name="Kind"/> —
/// <c>regulation</c> | <c>start_list</c> | <c>results</c> | <c>card</c> | <c>loglig_id</c> | <c>sample</c>; <paramref name="Priority"/> —
/// номер по порядку с 1; <paramref name="Title"/> — соревнование или пловец; <paramref name="What"/> — что сделать, словами;
/// <paramref name="Url"/> — откуда качать; <paramref name="Folder"/> + <paramref name="Filename"/> — куда положить
/// (у <c>loglig_id</c> файла нет); <paramref name="Status"/> — <c>to_download</c> | <c>redownload</c>.
/// </summary>
public sealed record InboxTaskDto(
    string Id, string Kind, int Priority, string Title, string What,
    string? Url, string? Folder, string? Filename, string Status,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? OrgCompId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? LogligId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    InboxCheckDto? Check = null);

/// <summary>
/// Отчёт о попытке — тело <c>POST /api/inbox/report</c>: <paramref name="Id"/> задания из <c>tasks</c>,
/// <paramref name="Result"/> — <c>found</c> | <c>not_found</c>; по желанию <paramref name="Url"/> (где нашёлся файл)
/// и <paramref name="LogligId"/> (id соревнования на loglig — обязателен у найденного задания <c>loglig_id</c>).
/// У карточки пловца вместо файла можно прислать сам ответ (Влад, 19.12.2026): <paramref name="Club"/> — клуб
/// с карточки, <paramref name="Gender"/> — пол как на loglig (<c>נקבה</c> / <c>זכר</c>); сверка клуба идёт сразу.
/// </summary>
public sealed record InboxReportRequest(
    string? Id, string? Result, string? Url = null, int? LogligId = null, string? Club = null, string? Gender = null);

/// <summary>Ответ на отчёт: принят или почему нет (<paramref name="Error"/>).</summary>
public sealed record InboxReportResultDto(
    bool Accepted,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Error = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Id = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Verdict = null);

/// <summary>
/// Карточка пловца loglig в секции <c>cards</c>: кого открыть (<paramref name="Url"/>), зачем
/// (<paramref name="Reason"/> — <c>club</c>, <paramref name="Question"/> — словами) и куда положить сохранённую
/// страницу (<paramref name="Folder"/> + <paramref name="Filename"/>). <paramref name="Status"/> — как у файлов
/// соревнования: <c>to_download</c>; <c>redownload</c> — файл лежит, но не подошёл.
/// </summary>
public sealed record InboxCardDto(
    int LogligId, string Name, int? BirthYear, string Reason, string Question,
    string Url, string Filename, string Folder, string Status,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    InboxCheckDto? Check = null);

public sealed record InboxCompetitionStatusDto
{
    public int OrgCompId { get; init; }
    public string Name { get; init; } = "";
    public string? Venue { get; init; }
    public DateOnly DateStart { get; init; }
    public DateOnly DateEnd { get; init; }
    public int? LogligId { get; init; }

    /// <summary>Страница соревнования на loglig — там друг и качает. null — loglig-id ещё не знаем.</summary>
    public string? LogligUrl { get; init; }

    public string IsrUrl { get; init; } = "";

    /// <summary>Полный путь папки в Blob по плану §2, с контейнером и «/» в конце:
    /// <c>inbox/ISR/20261210_comp16929_loglig16322_…/</c> (хранилища ещё нет — путь заранее).</summary>
    public string Folder { get; init; } = "";

    public bool Cancelled { get; init; }

    /// <summary>have | needed | not-needed (см. <c>InboxStatusRules</c>).</summary>
    public string StartListState { get; init; } = "";

    public int StartListEntries { get; init; }
    public DateTime? StartListPulledAt { get; init; }
    public string? StartListPullStatus { get; init; }

    /// <summary>have | partial | needed | today | after-start | cancelled.</summary>
    public string ProtocolState { get; init; } = "";

    public bool EmptySource { get; init; }

    /// <summary>Регламент (תקנון): have | needed | not-needed (см. <c>InboxStatusRules</c>).</summary>
    public string RegulationState { get; init; } = "";

    /// <summary>Откуда сохранённый разбор: <c>loglig</c> | <c>pdf</c>. null — разбора нет.</summary>
    public string? RegulationSource { get; init; }

    /// <summary>Когда разбор сохранили. null — разбора нет.</summary>
    public DateTime? RegulationCheckedAt { get; init; }

    /// <summary>Чего не хватает: коды <c>start-list</c>, <c>regulation</c>, <c>protocol</c>. Пусто — всё есть или рано.</summary>
    public IReadOnlyList<string> Needs { get; init; } = [];

    /// <summary>Готовые ссылки: регламент, SL по дням, PDF результатов, наша страница (<c>InboxLinkRules</c>).</summary>
    public IReadOnlyList<InboxLinkDto> Links { get; init; } = [];

    /// <summary>Файлы по ключам <c>SL_ALL</c> / <c>REGULATION</c> / <c>RESULTS</c>: адрес, имя, статус (<c>InboxDownloadRules</c>).</summary>
    public IReadOnlyDictionary<string, InboxFileDto> Files { get; init; } = new Dictionary<string, InboxFileDto>();
}

/// <summary>Строка списка ключей для CLI. Отпечаток наружу не отдаём.</summary>
public sealed record InboxKeyInfoDto(
    int Id, string Name, DateTime CreatedAt, DateTime ExpiresAt, DateTime? RevokedAt, DateTime? LastUsedAt);

/// <summary>Только что выданный ключ: <see cref="Key"/> показывается один раз и больше нигде не хранится.</summary>
public sealed record InboxKeyCreatedDto(int Id, string Name, string Key, DateTime ExpiresAt);
