using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>
/// Прогноз обязательных запросов к <c>loglig.com:2053</c> по календарным дням (по Израилю) —
/// docs/plans/loglig-week-budget-plan.md §6. Чистые функции: вход собирает <c>LogligDayForecastService</c> из базы,
/// время приходит параметром. Прогноз на 24 часа для /Admin/Jobs (<see cref="LogligForecastRules"/>) — отдельно.
/// <list type="bullet">
/// <item><b>SL</b>: каждый старт окна проверяется в слоты своей полосы (<see cref="StartListSweepRules.SlotsFor"/>, окно
/// <see cref="StartListSweepOptions.Window"/>), проверка — общий SL за все дни одним запросом (до 18.12.2026 — за каждую дату федерации). Сегодня — слоты после «сейчас»
/// и пропущенный слот, после которого забора не было (служба возьмёт его в ближайший тик, как <c>Decide</c>).</item>
/// <item><b>Регламент, зачёт, программа</b>: заходы results-auto разыгрываются настоящим <see cref="ResultsAutoRules.Pick"/>
/// по слотам <see cref="ResultsAutoLevelRules"/>; заход стоит <see cref="ResultsAutoRowCost"/>, у чемпионата и
/// многодневки (<see cref="ResultsAutoRules.PreGate"/>) — 0.</item>
/// <item><b>Проба</b> (этап 2а, <see cref="LogligDayForecastProbe"/>): сегодня — ждущие пробы, не больше числа вида на уровне, если у results-auto остался слот; на будущие дни — однодневные не-чемпионаты «Входящих», что кончаются в этот день и ещё не затянуты. Уровень 1 — 0.</item>
/// </list>
/// </summary>
public static class LogligDayForecastRules
{
    /// <summary>Прогноз на <paramref name="days"/> дней от сегодняшнего (1..31).</summary>
    public static LogligDaysForecast Days(LogligDayForecastInput input, DateTime nowUtc, int days)
    {
        days = Math.Clamp(days, 1, 31);
        var today = IsraelTime.ToLocal(nowUtc).Date;
        var byDay = new LogligMandatory[days];

        if (input.StartListOn)
            foreach (var start in input.Starts)
                for (var d = 0; d < days; d++)
                    byDay[d] += new LogligMandatory(Sl: StartListChecks(start, today.AddDays(d), today, nowUtc, input) * start.RequestsPerCheck);

        if (input.ResultsAutoOn)
            ResultsAuto(input, nowUtc, today, byDay);

        LogligDayForecastProbe.Add(input, nowUtc, today, byDay);

        return new LogligDaysForecast(nowUtc,
            byDay.Select((m, d) => new LogligDayForecastDay(DateOnly.FromDateTime(today.AddDays(d)), m)).ToList());
    }

    /// <summary>Сколько проверок старта в день <paramref name="day"/> (сегодня — только впереди).</summary>
    public static int StartListChecks(LogligDayForecastStart start, DateTime day, DateTime today, DateTime nowUtc,
        LogligDayForecastInput input)
    {
        var o = input.Options;
        var daysTo = (start.DateStart.Date - day.Date).Days;
        if (daysTo < 0 || daysTo > o.Window(input.DaysAhead)) return 0;
        var isToday = day.Date == today.Date;
        if (isToday && daysTo == 0 && start.Started) return 0;

        var slots = StartListSweepRules.SlotsFor(daysTo, o);
        var checks = LocalHourSlots.OfDay(day, slots).Count(t => !isToday || t > nowUtc);
        // Слот уже наступил, а забора после него не было — «пора»: служба сходит в ближайший тик (после тихих часов).
        if (isToday && LocalHourSlots.LastTodayAt(nowUtc, slots) is { } passed
                    && (start.LastPullAt is not { } last || last < passed))
            checks++;
        return checks;
    }

    /// <summary>Заходы results-auto по дням: слоты × строк за слот, выбор строки — <see cref="ResultsAutoRules.Pick"/>.</summary>
    private static void ResultsAuto(LogligDayForecastInput input, DateTime nowUtc, DateTime today, LogligMandatory[] byDay)
    {
        var rows = input.Rows.Select(r => r.Candidate).ToList();
        var stored = input.Rows.ToDictionary(r => r.Candidate.Id, r => r.RegulationStored);
        for (var d = 0; d < byDay.Length; d++)
        {
            foreach (var slot in LocalHourSlots.OfDay(today.AddDays(d), input.ResultsSlots))
            {
                DateTime at;
                if (slot > nowUtc) at = slot;
                // Сегодняшний пропущенный слот догоняется сейчас, если после него захода не было (ResultsAutoLevelRules.IsDue).
                else if (d == 0 && slot == LocalHourSlots.LastTodayAt(nowUtc, input.ResultsSlots)
                         && ResultsAutoLevelRules.IsDue(input.ResultsLastAttemptAt, nowUtc, input.ResultsSlots)) at = nowUtc;
                else continue;

                for (var i = 0; i < Math.Max(1, input.RowsPerSlot); i++)
                {
                    var next = ResultsAutoRules.Pick(rows, at + ResultsAutoLevelRules.PickAhead).Next;
                    if (next is null) break; // брать больше нечего — как в службе
                    var preGated = ResultsAutoRules.PreGate(next) is not null;
                    if (!preGated)
                    {
                        byDay[d] += ResultsAutoRowCost.For(stored.GetValueOrDefault(next.Id));
                        stored[next.Id] = true; // заход сохранил регламент (IRegulationStore)
                    }
                    rows[rows.FindIndex(r => r.Id == next.Id)] = After(next, at, preGated, input.ResultsAutoImports);
                }
            }
        }
    }

    /// <summary>
    /// Строка после захода. Чемпионат/многодневка — «ждёт тебя» (перепроверка раз в сутки, без сети). Уже решённая
    /// («ждёт тебя», «взяла бы», «протокола нет») — тот же вердикт, своя перепроверка. Остальное: import — затянута
    /// (из окна уходит), report — «взяла бы сама».
    /// </summary>
    private static ResultsAutoCandidate After(ResultsAutoCandidate c, DateTime at, bool preGated, bool imports)
    {
        if (preGated) return c with { CheckedAt = at, Verdict = ResultsAutoVerdicts.Blocked };
        if (c.Verdict is ResultsAutoVerdicts.Blocked or ResultsAutoVerdicts.WouldTake or ResultsAutoVerdicts.Empty)
            return c with { CheckedAt = at };
        return imports
            ? c with { CheckedAt = at, AlreadyInDb = true, Verdict = ResultsAutoVerdicts.Imported }
            : c with { CheckedAt = at, Verdict = ResultsAutoVerdicts.WouldTake };
    }
}
