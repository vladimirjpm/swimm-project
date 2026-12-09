using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Прогноз обращений расписаний к loglig на сутки вперёд (решение Влада 09.12.2026: «предположительное
/// обращение к loglig и к :2053 при данных параметрах, минимум — если данные доступны сразу, максимум —
/// если обращения были, а данных пока нет»). Чистые функции, без сети и базы — тесты
/// <c>LogligForecastRulesTests</c>.
///
/// Как считается:
/// <list type="bullet">
/// <item>Заходы — по настройкам задачи (включена, интервал) и её последнему успешному прогону, как их
/// назначает <c>ScheduledJob</c>. У results-auto ещё вечернее окно (<see cref="ResultsAutoTickWindow"/>),
/// режим и сами строки «Входящих»: заходы разыгрываются настоящим <see cref="ResultsAutoRules.Pick"/>.</item>
/// <item>Запросов за заход — замер телеметрии за 7 дней (<see cref="LogligPaceJobCost"/>): «данные есть сразу» —
/// как в самом тяжёлом заходе, «данных ещё нет» — как в самом лёгком. Нет замера — запросов не показываем, только заходы.</item>
/// <item>Выключатель :2053 для расписаний выключен — к :2053 ноль: запрос не уходит в сеть.</item>
/// </list>
/// </summary>
public static class LogligForecastRules
{
    /// <summary>Горизонт прогноза.</summary>
    public static readonly TimeSpan Horizon = TimeSpan.FromHours(24);

    /// <summary>
    /// Задачи расписания, которые ходят (или могут ходить) на loglig. discovery и records-check ходят
    /// только на isr.org.il, results-auto-mail — никуда; их в прогнозе нет.
    /// </summary>
    public static readonly IReadOnlyList<string> LogligJobs =
    [
        JobNames.ResultsAuto, JobNames.StartList, JobNames.LogligRowsNight,
        JobNames.SwimmerClubCheck, JobNames.LogligVerify, JobNames.LogligBatch,
    ];

    /// <summary>
    /// Когда задача пойдёт в ближайшие <see cref="Horizon"/>: первый раз — когда «пора» (последний успех +
    /// интервал, не раньше «сейчас»), дальше — через интервал. <paramref name="nextOpen"/> — сдвиг к окну
    /// (results-auto: только вечером); null — окна нет.
    /// </summary>
    public static IReadOnlyList<DateTime> RunTimes(
        DateTime nowUtc, DateTime? lastSuccessUtc, TimeSpan interval, Func<DateTime, DateTime>? nextOpen = null)
    {
        if (interval <= TimeSpan.Zero) return [];
        var end = nowUtc + Horizon;
        var at = lastSuccessUtc is { } last && last + interval > nowUtc ? last + interval : nowUtc;
        var runs = new List<DateTime>();
        while (true)
        {
            if (nextOpen is not null) at = nextOpen(at);
            if (at >= end) break;
            runs.Add(at);
            at += interval;
        }
        return runs;
    }

    /// <summary>
    /// Сколько заходов results-auto возьмут строку (а не уйдут вхолостую): разыгрываем выбор
    /// <see cref="ResultsAutoRules.Pick"/> на каждом заходе. «Данные есть сразу» — взятая строка
    /// решена до следующих суток (затянута или ждёт человека); «данных ещё нет» — «ещё идёт», её
    /// перепроверят через <see cref="ResultsAutoRules.NotFinishedRecheck"/>.
    /// </summary>
    public static int ResultsAutoPulls(
        IReadOnlyList<ResultsAutoCandidate> candidates, IReadOnlyList<DateTime> runTimes, bool dataAvailable)
    {
        var rows = candidates.ToList();
        var pulls = 0;
        foreach (var at in runTimes)
        {
            var next = ResultsAutoRules.Pick(rows, at).Next;
            if (next is null) continue;
            pulls++;
            var verdict = dataAvailable ? ResultsAutoVerdicts.Blocked : ResultsAutoVerdicts.NotFinished;
            rows[rows.FindIndex(r => r.Id == next.Id)] = next with { CheckedAt = at, Verdict = verdict };
        }
        return pulls;
    }

    /// <summary>Запросы сценария: заходы × запросов за заход; :2053 — ноль при выключенном выключателе.</summary>
    public static LogligForecastRequests? Requests(int runs, LogligPaceJobCost? cost, bool heavy, bool port2053On)
    {
        if (cost is null) return null;
        var pdf = runs * (heavy ? cost.MaxPdf : cost.MinPdf);
        var p2053 = port2053On ? runs * (heavy ? cost.Max2053 : cost.Min2053) : 0;
        return new LogligForecastRequests(pdf + p2053, p2053);
    }

    /// <summary>Строка прогноза одной задачи.</summary>
    public static LogligForecastRow Row(
        string job, bool enabled, int runsWithData, int runsNoData, LogligPaceJobCost? cost, bool port2053On, string? note = null)
    {
        var where = cost?.Role switch { "prod" => "прод", "prodadmin" => "ProdAdmin", null => "", var r => r };
        if (!enabled)
            return new LogligForecastRow(job, where, false, 0, 0,
                new LogligForecastRequests(0, 0), new LogligForecastRequests(0, 0), note ?? "выключена настройкой");

        var notes = new List<string>();
        if (note is not null) notes.Add(note);
        if (cost is null) notes.Add("запросы за заход не замерены — только заходы");
        if (!port2053On) notes.Add("к :2053 не ходит — выключено (Loglig2053JobsEnabled)");
        return new LogligForecastRow(job, where, true, runsWithData, runsNoData,
            Requests(runsWithData, cost, heavy: true, port2053On),
            Requests(runsNoData, cost, heavy: false, port2053On),
            string.Join("; ", notes));
    }

    /// <summary>Запросов за заход задачи: у кого больше заходов в замере (обычно один процесс).</summary>
    public static LogligPaceJobCost? CostOf(IEnumerable<LogligPaceJobCost> costs, string job) =>
        costs.Where(c => c.Job == job).OrderByDescending(c => c.Runs).FirstOrDefault();
}
