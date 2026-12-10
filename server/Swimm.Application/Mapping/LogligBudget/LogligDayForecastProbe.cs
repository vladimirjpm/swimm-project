using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>
/// Часть прогноза по дням: запросы пробы «есть ли промежуточные» (этап 2а, docs/plans/loglig-2a-probe-spec.md §7). Проба —
/// забор: резерв под неё держится. Число вида «проба» — запросы в сутки; на соревнование уходит до
/// <see cref="LogligSplitProbeRules.DisciplinesFor"/> запросов (верхняя оценка) плюс запрос сетки дисциплин (вид «программа»).
/// </summary>
public static class LogligDayForecastProbe
{
    /// <summary>Добавить пробу к <paramref name="byDay"/> (результат не мутирует вход прогноза).</summary>
    public static void Add(LogligDayForecastInput input, DateTime nowUtc, DateTime today, LogligMandatory[] byDay)
    {
        var per = LogligSplitProbeRules.DisciplinesFor(input.Level);
        if (!input.ResultsAutoOn || per == 0 || input.ProbeQuota <= 0) return;

        for (var d = 0; d < byDay.Length; d++)
        {
            var day = today.AddDays(d);
            int waiting;
            if (d == 0)
                // Сегодня — только если у results-auto остался слот (проба идёт после обычной работы слота).
                waiting = HasSlotLeft(input, nowUtc, today) ? input.ProbePending : 0;
            else
                waiting = input.Rows.Count(r => r.Candidate.DateEnd.Date == day.Date
                                                && r.Candidate.DateStart.Date == r.Candidate.DateEnd.Date
                                                && !r.Candidate.AlreadyInDb
                                                && ResultsAutoRules.PreGate(r.Candidate) is null);
            var probe = Math.Min(input.ProbeQuota, waiting * per);
            if (probe <= 0) continue;
            // Сетка дисциплин — запрос вида «программа» на каждое соревнование.
            byDay[d] += new LogligMandatory(Probe: probe, Programme: (probe + per - 1) / per);
        }
    }

    private static bool HasSlotLeft(LogligDayForecastInput input, DateTime nowUtc, DateTime today) =>
        LocalHourSlots.OfDay(today, input.ResultsSlots).Any(s => s > nowUtc)
        || (LocalHourSlots.LastTodayAt(nowUtc, input.ResultsSlots) is not null
            && ResultsAutoLevelRules.IsDue(input.ResultsLastAttemptAt, nowUtc, input.ResultsSlots));
}
