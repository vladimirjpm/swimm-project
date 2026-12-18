namespace Swimm.Application.Mapping;

/// <summary>Старт окна start-list глазами прогноза по дням: первый день, запросов за проверку, начался ли, последний забор.</summary>
/// <param name="DateStart">Первый день старта (календарная дата, полночь).</param>
/// <param name="RequestsPerCheck">Запросов за проверку — общий SL за все дни одним запросом (до 18.12.2026 — за каждую дату федерации).</param>
/// <param name="Started">Сегодня день старта и первый заплыв уже начался — больше не трогаем.</param>
/// <param name="LastPullAt">Последний забор (UTC); null — не тянули.</param>
public sealed record LogligDayForecastStart(DateTime DateStart, int RequestsPerCheck, bool Started, DateTime? LastPullAt);

/// <summary>Строка «Входящих» глазами results-auto и сохранён ли у неё регламент (тогда заход дешевле).</summary>
public sealed record LogligDayForecastRow(ResultsAutoCandidate Candidate, bool RegulationStored);

/// <summary>Вход прогноза обязательных запросов к :2053 по дням (docs/plans/loglig-week-budget-plan.md §6).</summary>
/// <param name="Options">Настройки обхода старт-листов (слоты, окно).</param>
/// <param name="DaysAhead">Окно вперёд start-list (<c>StartListDaysAhead</c>).</param>
/// <param name="StartListOn">start-list пойдёт: включена и фону открыт :2053.</param>
/// <param name="ResultsAutoOn">results-auto пойдёт: включена, режим не off и фону открыт :2053.</param>
/// <param name="ResultsAutoImports">Режим import: взятая строка затягивается и уходит из окна; report — «взяла бы», перепроверка раз в сутки.</param>
/// <param name="ResultsLastAttemptAt">Последний заход results-auto: пропущенный сегодняшний слот догоняется (как в службе).</param>
/// <param name="Level">Уровень :2053 (<see cref="LogligLevels"/>): от него зависит, сколько дисциплин спрашивает проба.</param>
/// <param name="ProbePending">Сколько соревнований ждёт пробы сейчас (<c>ILogligSplitProbeService.PendingCountAsync</c>).</param>
/// <param name="ProbeQuota">Число вида «проба» таблицы на уровне — запросов в сутки.</param>
public sealed record LogligDayForecastInput(
    StartListSweepOptions Options,
    int DaysAhead,
    bool StartListOn,
    IReadOnlyList<LogligDayForecastStart> Starts,
    bool ResultsAutoOn,
    bool ResultsAutoImports,
    IReadOnlyList<int> ResultsSlots,
    int RowsPerSlot,
    DateTime? ResultsLastAttemptAt,
    IReadOnlyList<LogligDayForecastRow> Rows,
    int Level = LogligLevels.Level1,
    int ProbePending = 0,
    int ProbeQuota = 0);

/// <summary>Прогноз одного дня (дата по Израилю): обязательные запросы по видам и сумма (<see cref="LogligMandatory.Total"/>).</summary>
public sealed record LogligDayForecastDay(DateOnly Day, LogligMandatory Mandatory);

/// <summary>
/// Прогноз по дням от сегодня. Сегодняшний день — только то, что ещё впереди (слоты после «сейчас» и пропущенный слот,
/// которому пора сейчас): он же резерв заборам у потолка дня (§3).
/// </summary>
public sealed record LogligDaysForecast(DateTime At, IReadOnlyList<LogligDayForecastDay> Days)
{
    /// <summary>Обязательные запросы, которые расписание ещё сделает сегодня.</summary>
    public LogligMandatory RemainingToday => Days.Count > 0 ? Days[0].Mandatory : default;
}
