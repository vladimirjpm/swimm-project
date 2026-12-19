namespace Swimm.Application.Abstractions;

/// <summary>
/// Шаг «игрок loglig у строки» (Р122, И-69): обходит страницы дисциплин соревнования на loglig и
/// пишет <c>Results.LogligPlayerId</c> тем нашим личным строкам, что совпали со строкой страницы
/// однозначно (дисциплина + заплыв + дорожка + время; без времени — дисциплина + пол + заплыв +
/// дорожка). По этим id проверка Health <c>swimmers.two-loglig-players</c> находит карточку, в
/// которой слиты два человека.
///
/// Что НЕ делает: пловцов не создаёт, не склеивает и не разделяет, строк не переносит,
/// <c>Swimmers.LogligId</c> не трогает, эстафеты пропускает. Запрос на дисциплину, с паузой
/// провайдера; итог каждого прогона — строка аудита <c>competition.loglig-row-players</c>.
/// </summary>
public interface ILogligRowPlayerService
{
    /// <summary>
    /// Прогон одного соревнования по compID isr.org.il. Не бросает (кроме отмены): сбой — в отчёте
    /// и в аудите, чтобы импорт и очередь шагов от него не зависели.
    /// </summary>
    /// <param name="trigger">Кто запустил: <c>import</c> (сам после импорта) или <c>cli</c>.</param>
    /// <param name="readBudget">
    /// Сколько времени читать страницы; null — без ограничения (CLI). Истёк — чтение
    /// останавливается, прочитанное сопоставляется и записывается, отчёт говорит, сколько осталось.
    /// </param>
    Task<LogligRowPlayerReport> StampAsync(
        int orgCompId, string trigger, CancellationToken ct = default, TimeSpan? readBudget = null);

    /// <summary>
    /// Р124: один день <paramref name="competitionId"/> со страницами соревнования loglig <paramref name="logligId"/> —
    /// день, который лежит на loglig отдельным соревнованием (у записи федерации номер другого дня).
    /// </summary>
    Task<LogligRowPlayerReport> StampDayAsync(
        int competitionId, int logligId, string trigger, CancellationToken ct = default, TimeSpan? readBudget = null);

    /// <summary>
    /// Ночь (этап 2б, П2): какие дисциплины читать. Кого ищем — из базы, до запроса: личные строки дней без
    /// <c>Results.LogligPlayerId</c> у пловцов без подтверждённого loglig-id. Таких нет — 0 запросов, делать нечего.
    /// Иначе сетка дисциплин (1 запрос) → <see cref="Swimm.Application.Mapping.LogligRowPlayerPagePlanRules.Plan"/>.
    /// Не бросает (кроме отмены).
    /// </summary>
    Task<LogligRowPlayerPagePlan> PlanPagesAsync(Swimm.Application.Mapping.LogligRowsNightTarget target, CancellationToken ct = default);

    /// <summary>
    /// Ночь (этап 2б): прочитать не больше <paramref name="maxRequests"/> запросов из <paramref name="pages"/> (номера
    /// дисциплин loglig; полная страница как запасной источник ссылок — второй запрос, тоже в счёте) и записать найденное.
    /// Сопоставление всегда без строк без времени (<c>allowUntimed: false</c>): страницы прочитаны не все по построению.
    /// Запись, Р132, Р137 и аудит — как у <see cref="StampAsync"/>. Отказ потолка / 429 — стоп, остаток в
    /// <see cref="LogligRowPlayerPagesReport.PagesLeft"/>. Не бросает (кроме отмены).
    /// </summary>
    Task<LogligRowPlayerPagesReport> StampPagesAsync(Swimm.Application.Mapping.LogligRowsNightTarget target,
        IReadOnlyList<int> pages, int maxRequests, string trigger, CancellationToken ct = default);

    /// <summary>
    /// Страницы дисциплин уже прочитаны кем-то другим (папка «Входящих», <c>InboxPageRules</c>): сопоставить и записать
    /// ровно как <see cref="StampPagesAsync"/>, без единого запроса к loglig. Не бросает (кроме отмены).
    /// </summary>
    Task<LogligRowPlayerPagesReport> StampSuppliedPagesAsync(Swimm.Application.Mapping.LogligRowsNightTarget target,
        IReadOnlyList<LogligSuppliedPage> pages, string trigger, CancellationToken ct = default);
}

/// <summary>Разобранная страница результатов дисциплины loglig, принесённая извне.</summary>
public sealed record LogligSuppliedPage(int EventId, Swimm.Application.Dtos.LogligEventResultsDto Page);

/// <summary>План ночного шага страниц.</summary>
/// <param name="Ok">false — план не составлен (нет loglig-id, сетка не прочиталась); элемент ждёт следующей ночи.</param>
/// <param name="Wanted">Наших строк без игрока у пловцов без loglig-id. 0 — делать нечего.</param>
/// <param name="Pages">Дисциплины loglig к чтению, порядок программы.</param>
/// <param name="Requests">Запросов (0 или 1 — сетка).</param>
/// <param name="Stopped">Сетку не дал отказ потолка / 429 — стоп ночи.</param>
public sealed record LogligRowPlayerPagePlan(
    bool Ok, string Message, int Wanted, IReadOnlyList<int> Pages, int Requests, bool Stopped = false);

/// <summary>Итог ночного чтения страниц.</summary>
/// <param name="PagesRead">Страниц прочитано (продвижение элемента).</param>
/// <param name="PagesLeft">Что осталось из плана: не дошли, не прочиталась, остановлены.</param>
/// <param name="Stopped">Отказ потолка / 429 — стоп ночи.</param>
public sealed record LogligRowPlayerPagesReport(
    bool Ok, string Message, int PagesRead, int Requests, IReadOnlyList<int> PagesLeft,
    int Written = 0, int LinkedCards = 0, int MergedTwins = 0, bool Stopped = false);

/// <summary>Итог прогона шага «игрок loglig у строки».</summary>
/// <param name="Ok">false — прогон не состоялся (нет loglig-id, нет дней в базе, сайт не ответил).</param>
/// <param name="Events">Личных дисциплин прочитано.</param>
/// <param name="Requests">Запросов к loglig за прогон (список дисциплин + страницы).</param>
/// <param name="SourceRows">Личных строк на страницах; из них <paramref name="NoLink"/> — без ссылки на игрока.</param>
/// <param name="OurRows">Наших личных строк в днях соревнования.</param>
/// <param name="Matched">Пар доказано; из них <paramref name="Written"/> записано сейчас (остальные уже стояли).</param>
/// <param name="Ambiguous">Строк страницы с неединственным ключом — не писали.</param>
/// <param name="SourceUnmatched">Строк страницы, которым нашей строки не нашлось.</param>
/// <param name="TwoPlayerCards">Карточек, у которых в этом соревновании строки двух и более игроков.</param>
/// <param name="Unreadable">Дисциплины loglig, страница которых не прочиталась (ошибка или таймаут запроса).</param>
/// <param name="NotReached">Дисциплин, до которых чтение не дошло: истёк бюджет времени.</param>
/// <param name="LinkedCards">Р132: карточек, привязанных к loglig по игроку их строк.</param>
/// <param name="MergedTwins">Р137: дублей пловца, склеенных по игроку loglig.</param>
public sealed record LogligRowPlayerReport(
    bool Ok, string Message, int Events = 0, int Requests = 0, int SourceRows = 0, int NoLink = 0,
    int OurRows = 0, int Matched = 0, int Written = 0, int Ambiguous = 0, int SourceUnmatched = 0,
    int TwoPlayerCards = 0, IReadOnlyList<int>? Unreadable = null, int NotReached = 0, int LinkedCards = 0, int MergedTwins = 0)
{
    /// <summary>Прочитаны не все страницы: строки без времени не сопоставлялись, прогон стоит повторить.</summary>
    public bool Incomplete => NotReached > 0 || Unreadable is { Count: > 0 };
}
