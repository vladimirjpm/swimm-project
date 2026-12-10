namespace Swimm.Application.Abstractions;

/// <summary>
/// Ночная очередь :2053 <c>Sys_LogligNightQueue</c> (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §5): постановка
/// (только база, без сети — идёт каждую ночь и на уровне 1), показ на /Admin/Jobs и единственная правка из админки —
/// «вернуть в очередь». Сами шаги ночи (сеть) — <see cref="ILogligNightStep"/>.
/// </summary>
public interface ILogligNightQueue
{
    /// <summary>
    /// Постановка: дни, которых ждёт шаг страниц (<see cref="ILogligRowsNightService.PendingDaysAsync"/>) → элементы
    /// <c>heat-pages</c> и <c>gender-card</c>; соревнования с зачётом без правила очков → <c>scale</c>. Поставленное не
    /// дублируется; сделанный элемент после переимпорта дня возвращается в очередь; закрытые старше 30 дней удаляются.
    /// </summary>
    Task<LogligNightEnqueueReport> EnqueueAsync(DateTime nowUtc, CancellationToken ct = default);

    /// <summary>Элементы для /Admin/Jobs: живые и сдавшиеся первыми, затем сделанные; старые первыми.</summary>
    Task<IReadOnlyList<LogligNightItemDto>> ListAsync(CancellationToken ct = default);

    /// <summary>Счёт по состояниям — факты карточки службы и итог ночи.</summary>
    Task<LogligNightQueueCounts> CountsAsync(CancellationToken ct = default);

    /// <summary>Кнопка «вернуть в очередь»: <c>gave-up</c> → <c>pending</c>. false — элемента нет или он не сдавшийся.</summary>
    Task<bool> ReturnAsync(int id, CancellationToken ct = default);
}

/// <summary>Итог постановки.</summary>
/// <param name="Added">Новых элементов.</param>
/// <param name="Reopened">Сделанных, возвращённых переимпортом.</param>
/// <param name="Pruned">Удалено закрытых старше 30 дней.</param>
/// <param name="NoLoglig">Дней без игрока, у которых loglig-id взять неоткуда — их не поставить.</param>
public sealed record LogligNightEnqueueReport(int Added, int Reopened, int Pruned, int NoLoglig);

/// <summary>Счёт очереди: живые (<c>pending</c> + <c>partial</c>), из них частично, сдавшиеся, сделанные; страниц в планах.</summary>
/// <param name="Unplanned">Живых <c>heat-pages</c> без плана — прогноз оценивает их страницами по умолчанию.</param>
/// <param name="Candidates">Кандидатов смены клуба без вердикта — работа шага <c>club-new</c>.</param>
/// <param name="Suggestions">Предложенных loglig-id (Suggested) — работа шага <c>verify</c>.</param>
/// <param name="SplitsPlanned">Дисциплин в планах живых элементов <c>splits</c> (этап 3).</param>
/// <param name="SplitsUnplanned">Живых <c>splits</c> без плана — оценка <see cref="Swimm.Application.Mapping.LogligSplitsNightRules.UnplannedEstimate"/> дисциплин.</param>
/// <param name="RepeatDue">Кандидатов, которых пора сверить заново (этап 3, шаг <c>club-repeat</c>).</param>
public sealed record LogligNightQueueCounts(int Live, int Partial, int GaveUp, int Done, int PagesPlanned, int Unplanned,
    int LiveScale = 0, int LiveGender = 0, int Candidates = 0, int Suggestions = 0,
    int SplitsPlanned = 0, int SplitsUnplanned = 0, int RepeatDue = 0);

/// <summary>Строка раскрывашки «Ночная очередь :2053».</summary>
/// <param name="CompetitionId">Первый день соревнования у нас — для ссылки; null — дня нет.</param>
/// <param name="PagesLeft">Страниц осталось; null — плана нет.</param>
public sealed record LogligNightItemDto(
    int Id, string Kind, int OrgCompId, int? DayId, int? LogligId, string State, DateTime QueuedAt,
    int? PagesLeft, int PagesTotal, int Requests, int Nights, int IdleNights, DateTime? LastRunAt, string? LastNote,
    int? CompetitionId, string? CompetitionName);
