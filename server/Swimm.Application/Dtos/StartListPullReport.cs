namespace Swimm.Application.Dtos;

/// <summary>
/// Итог одного забора стартового протокола (docs/plans/start-list-plan.md, шаг С4).
/// Он же ложится строкой в журнал <c>Sys_StartListPulls</c>.
/// </summary>
/// <param name="Status">ok | partial | empty | error.</param>
/// <param name="Events">Заплывов в программе соревнования.</param>
/// <param name="EventsFetched">Из них удалось прочитать (при <c>partial</c> меньше, чем <see cref="Events"/>).</param>
/// <param name="Entries">Строк заявок прочитано из источника.</param>
/// <param name="Moved">
/// Пересев: тот же пловец в той же дисциплине сменил заплыв или дорожку. Отдельно от
/// <see cref="Added"/>/<see cref="Removed"/> сознательно — иначе каждое снятие в раннем
/// заплыве выглядело бы как массовая перезапись половины протокола.
/// </param>
/// <param name="SwimmersCreated">Заведено новых пловцов (новички, которых ещё нет в базе).</param>
/// <param name="SwimmersStamped">Существующим пловцам проставлен <c>LogligId</c>, которого не было.</param>
/// <param name="ClubsUnmatched">
/// Строк, у которых клуб не нашёлся в справочнике. Клубы из стартового протокола НЕ заводятся:
/// именно переимпорт по имени плодил клубы-дубли (docs/data-integrity.md, инцидент И-13).
/// Такие заявки привязаны к псевдоклубу «No club» и ждут импорта протокола.
/// </param>
/// <param name="SourceHash">
/// Отпечаток общих стартовых листов дней («SL», <c>StartListSheetRules.Combine</c>). В журнал ложится
/// только у забора <c>ok</c>, который этот отпечаток видел. null — SL не спрашивали или он не прочитался.
/// </param>
/// <param name="Sheet">Что дал SL в режиме «сначала SL» (фоновый обход); <see cref="StartListSheetOutcome.NotAsked"/> — кнопка и CLI.</param>
/// <remarks>Итог ПЛАНОВОГО обхода нескольких соревнований — <see cref="StartListSweepReport"/>.</remarks>
public sealed record StartListPullReport(
    int OrgCompId,
    int? LogligId,
    string Status,
    string? Error,
    int Events,
    int EventsFetched,
    int Entries,
    int Added,
    int Moved,
    int Removed,
    int Unchanged,
    int SwimmersCreated,
    int SwimmersStamped,
    int ClubsUnmatched,
    DateTime PulledAt,
    string? SourceHash = null,
    StartListSheetOutcome Sheet = StartListSheetOutcome.NotAsked);

/// <summary>Как забирать стартовый протокол. Кнопка и CLI — умолчание: полный обход всех заплывов.</summary>
/// <param name="StopEarlyIfNoSeed">
/// Ранняя остановка (07.12.2026): первыми спрашиваются <c>StartListSweepRules.ProbeDisciplines</c> личных
/// заплыва; все пусты — остальные не запрашиваются. Дальние старты фонового обхода.
/// </param>
/// <param name="SheetFirst">
/// «Сначала SL» (08.12.2026): общий стартовый лист каждого дня программы — один запрос на день.
/// Все пусты — посева нет, заплывы не спрашиваем; отпечаток тот же, что у прошлого удачного забора, —
/// ничего не менялось, заплывы не спрашиваем; иначе полный обход. Только фоновый обход.
/// </param>
/// <param name="SheetOnly">
/// «One SL» (<c>StartListModes.Sheet</c>, 09.12.2026): посев изменился — заявки берутся из самого листа, как
/// при ручной загрузке PDF, заплывы не спрашиваются. Действует только вместе с <paramref name="SheetFirst"/>.
/// </param>
/// <param name="SheetDaysFromFederation">
/// Уровень 1 (docs/plans/loglig-request-levels-plan.md §2.7, 10.12.2026): программу (<c>AthleticsDisciplines</c>) и
/// регламент не запрашивать; SL — за даты федерации из «Входящих» (<c>StartListSheetRules.FederationDays</c>);
/// изменился — заявки из листа, как в One SL; SL не прочитался — <c>error</c>, обхода заплывов нет. Только фон.
/// </param>
public sealed record StartListPullOptions(
    bool StopEarlyIfNoSeed = false, bool SheetFirst = false, bool SheetOnly = false, bool SheetDaysFromFederation = false)
{
    public static readonly StartListPullOptions Full = new();
}

/// <summary>Чем кончилась проверка общего стартового листа («SL») в режиме «сначала SL».</summary>
public enum StartListSheetOutcome
{
    /// <summary>SL не спрашивали (кнопка, CLI, или до SL дело не дошло).</summary>
    NotAsked,
    /// <summary>SL всех дней пуст — посева нет, заплывы не спрашивали.</summary>
    Empty,
    /// <summary>Отпечаток совпал с прошлым удачным забором — заплывы не спрашивали.</summary>
    Unchanged,
    /// <summary>SL есть и отличается (или сравнивать не с чем) — шёл полный обход.</summary>
    Changed,
    /// <summary>SL не прочитался — обход шёл как без него.</summary>
    Failed,
}

/// <summary>
/// Итог одного планового обхода стартовых протоколов (шаг С10; частота по близости старта —
/// П3, <c>StartListSweepRules</c>).
/// </summary>
/// <param name="DetailsChecked">Стартов без <c>logligId</c> проверено суточной догрузкой (0, если её в этот тик не было).</param>
/// <param name="DetailsResolved">Из них <c>logligId</c> добыт.</param>
/// <param name="Total">Стартов окна, которые обход рассматривал (с loglig-id или ближайшие два дня).</param>
/// <param name="Pulled">Из взятых в этот тик забор прошёл без исключения.</param>
/// <param name="Due">Взято в этот тик — по правилу частоты пора.</param>
/// <param name="TooEarly">Пропущено: смотрели недавно, по правилу ещё рано.</param>
/// <param name="Started">Пропущено: день старта, первый заплыв уже начался.</param>
/// <param name="DetailsRan">В этот тик шла суточная догрузка loglig-id.</param>
/// <param name="SheetEmpty">Из взятых: SL пуст — посева нет, заплывы не спрашивали.</param>
/// <param name="SheetUnchanged">Из взятых: SL без изменений — заплывы не спрашивали.</param>
/// <param name="SheetFailed">Из взятых: SL не прочитался — обход шёл как без него.</param>
public sealed record StartListSweepReport(
    int DetailsChecked,
    int DetailsResolved,
    int Total,
    int Pulled,
    int Due,
    int TooEarly,
    int Started,
    bool DetailsRan,
    int SheetEmpty = 0,
    int SheetUnchanged = 0,
    int SheetFailed = 0,
    int Failed = 0,
    string? Skipped = null);

/// <summary>
/// Старт окна глазами обхода — строка таблицы «Старты окна» на /Admin/Jobs и вход «ворот» тика
/// (docs/plans/loglig-request-levels-plan.md §2.4, §6.4).
/// </summary>
/// <param name="Verdict">Решение правила сейчас: due / tooEarly / started / waitingLogligId / outOfLevelWindow.</param>
/// <param name="NextDueAt">Когда посмотрят в следующий раз (UTC); null — не посмотрят.</param>
/// <param name="RequestsPerCheck">Запросов к :2053 за одну проверку: уровень 1 — SL за каждую дату федерации, уровень 2 — программа + SL.</param>
/// <param name="SheetEmptyOnStartDay">Уровень 1: сегодня день старта, слот прошёл, а SL пуст — у loglig может быть другая дата.</param>
public sealed record StartListSweepPlanRow(
    int OrgCompId,
    string Name,
    DateTime DateStart,
    DateTime DateEnd,
    int DaysToStart,
    bool HasLogligId,
    bool Seeded,
    string Verdict,
    DateTime? LastPullAt,
    string? LastPullStatus,
    int? LastEntries,
    DateTime? NextDueAt,
    int RequestsPerCheck,
    bool SheetEmptyOnStartDay);

/// <summary>Все старты окна StartListDaysAhead с решением правила; <see cref="AnyDue"/> — «ворота» тика.</summary>
public sealed record StartListSweepPlan(
    DateTime Now,
    int Level,
    int DaysAhead,
    int Window,
    bool AnyDue,
    IReadOnlyList<StartListSweepPlanRow> Rows);
