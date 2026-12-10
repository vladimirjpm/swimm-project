using Swimm.Application.Constants;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Прогноз обязательных запросов к :2053 по дням (docs/plans/loglig-week-budget-plan.md §6, §12): SL по слотам полос,
/// заходы results-auto по своим слотам и цене <see cref="ResultsAutoRowCost"/>, сегодня — только то, что впереди
/// (резерв заборам у потолка дня). Декабрь: Израиль UTC+2.
/// </summary>
public class LogligDayForecastRulesTests
{
    private static DateTime Utc(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);
    private static DateTime Date(int day) => new(2026, 12, day, 0, 0, 0, DateTimeKind.Utc);

    private static ResultsAutoCandidate Row(int id, int dayStart, int? dayEnd = null, string name = "גביע", DateTime? checkedAt = null,
        string? verdict = null) =>
        new(id, name, "new", Disciplines.Swimming, 100 + id, Date(dayStart), Date(dayEnd ?? dayStart),
            AlreadyInDb: false, ManualEmpty: false, MissingSince: null, checkedAt, verdict);

    private static LogligDayForecastInput Input(
        IReadOnlyList<LogligDayForecastStart>? starts = null, IReadOnlyList<LogligDayForecastRow>? rows = null,
        bool startListOn = true, bool resultsOn = true, DateTime? lastAttempt = null) =>
        new(StartListSweepOptions.Default, 14, startListOn, starts ?? [], resultsOn, ResultsAutoImports: true,
            [20, 22], 1, lastAttempt, rows ?? []);

    [Fact]
    public void One_day_meet_in_five_days_sl_by_day_then_evening_results()
    {
        var now = Utc(10, 10); // 12:00 по Израилю
        var input = Input(
            [new LogligDayForecastStart(Date(15), 1, false, null)],
            [new LogligDayForecastRow(Row(1, 15), RegulationStored: false)]);

        var f = LogligDayForecastRules.Days(input, now, 6);

        Assert.Equal(new DateOnly(2026, 12, 10), f.Days[0].Day);
        Assert.Equal(new[] { 0, 0, 1, 2, 2, 1 }, f.Days.Select(d => d.Mandatory.Sl));
        // Вечер 15.12: заход results-auto — программа, регламент, зачёт по одному запросу (шаг 1д).
        Assert.Equal(new LogligMandatory(Sl: 1, Regulation: 1, Standings: 1, Programme: 1), f.Days[5].Mandatory);
        Assert.Equal(4, f.Days[5].Mandatory.Total);
        Assert.All(f.Days, d => Assert.Equal(0, d.Mandatory.Probe));
    }

    [Fact]
    public void Stored_regulation_spends_no_extra_requests()
    {
        var input = Input(rows: [new LogligDayForecastRow(Row(1, 12), RegulationStored: true)]);
        var day = LogligDayForecastRules.Days(input, Utc(10, 10), 3).Days[2].Mandatory;
        Assert.Equal(new LogligMandatory(Regulation: 1, Standings: 1, Programme: 1), day);
    }

    [Fact]
    public void Multi_day_and_championship_cost_nothing_on_results_auto()
    {
        var input = Input(rows:
        [
            new LogligDayForecastRow(Row(1, 11, dayEnd: 12), false),
            new LogligDayForecastRow(Row(2, 12, name: "אליפות ישראל לנוער"), false),
        ]);
        var f = LogligDayForecastRules.Days(input, Utc(10, 10), 4);
        Assert.All(f.Days, d => Assert.Equal(0, d.Mandatory.Total));
    }

    [Fact]
    public void Today_counts_only_what_is_ahead()
    {
        // 19:00 по Израилю. Старт завтра (полоса 06:00 и 20:00): сегодняшний 06:00 уже забран — впереди только 20:00.
        var now = Utc(10, 17);
        var input = Input(
            [new LogligDayForecastStart(Date(11), 2, false, Utc(10, 4, 5))],
            [new LogligDayForecastRow(Row(1, 10), RegulationStored: false)],
            lastAttempt: Utc(9, 20, 1));

        var today = LogligDayForecastRules.Days(input, now, 1).RemainingToday;

        Assert.Equal(2, today.Sl);                 // одна проверка × 2 даты федерации
        Assert.Equal(3, today.Programme + today.Regulation + today.Standings);
        Assert.Equal(5, today.Total);
    }

    [Fact]
    public void Passed_slot_without_pull_is_due_now()
    {
        // 12:00: слот 06:00 прошёл, забора не было — служба сходит в ближайший тик; плюс 20:00.
        var start = new LogligDayForecastStart(Date(11), 1, false, null);
        Assert.Equal(2, LogligDayForecastRules.Days(Input([start], resultsOn: false), Utc(10, 10), 1).RemainingToday.Sl);
        // Забор после 06:00 был — впереди только 20:00.
        Assert.Equal(1, LogligDayForecastRules.Days(Input([start with { LastPullAt = Utc(10, 5) }], resultsOn: false),
            Utc(10, 10), 1).RemainingToday.Sl);
        // 23:00 — всё сегодняшнее позади.
        Assert.Equal(0, LogligDayForecastRules.Days(Input([start with { LastPullAt = Utc(10, 18, 5) }], resultsOn: false),
            Utc(10, 21), 1).RemainingToday.Sl);
    }

    [Fact]
    public void Started_start_day_is_not_checked_today()
    {
        var start = new LogligDayForecastStart(Date(10), 1, Started: true, null);
        Assert.Equal(0, LogligDayForecastRules.Days(Input([start], resultsOn: false), Utc(10, 3), 1).RemainingToday.Sl);
    }

    [Fact]
    public void Missed_results_slot_is_caught_up_today()
    {
        // 23:00, сегодня results-auto не заходил (процесс лежал) — догонит сейчас один раз.
        var input = Input(rows: [new LogligDayForecastRow(Row(1, 10), true)], lastAttempt: Utc(9, 20, 1));
        Assert.Equal(3, LogligDayForecastRules.Days(input, Utc(10, 21), 1).RemainingToday.Total);
        // Заход в 22:00 был — до завтра ничего.
        var done = input with { ResultsLastAttemptAt = Utc(10, 20, 1) };
        Assert.Equal(0, LogligDayForecastRules.Days(done, Utc(10, 21), 1).RemainingToday.Total);
    }

    [Fact]
    public void Switched_off_jobs_forecast_nothing()
    {
        var input = Input(
            [new LogligDayForecastStart(Date(11), 1, false, null)],
            [new LogligDayForecastRow(Row(1, 10), false)],
            startListOn: false, resultsOn: false);
        Assert.All(LogligDayForecastRules.Days(input, Utc(10, 10), 3).Days, d => Assert.Equal(0, d.Mandatory.Total));
    }

    [Fact]
    public void Waiting_verdict_is_rechecked_daily_in_report_mode()
    {
        // report: «взяла бы сама» перепроверяется раз в сутки — каждый вечер заход, пока строка в окне.
        var input = Input(rows: [new LogligDayForecastRow(Row(1, 10), true)]) with { ResultsAutoImports = false };
        var f = LogligDayForecastRules.Days(input, Utc(10, 10), 3);
        Assert.Equal(new[] { 3, 3, 3 }, f.Days.Select(d => d.Mandatory.Total));
    }

    // ── Этап 2а: проба ──────────────────────────────────────────────────────

    [Fact]
    public void Probe_today_is_min_of_quota_and_waiting_and_costs_a_programme_request_each()
    {
        var input = Input(startListOn: false) with { Level = 2, ProbePending = 3, ProbeQuota = 5 };
        var today = LogligDayForecastRules.Days(input, Utc(10, 10), 2).Days[0].Mandatory;
        Assert.Equal((3, 3), (today.Probe, today.Programme));

        // Уровень 3: до двух запросов на соревнование, но не больше числа вида.
        var l3 = LogligDayForecastRules.Days(input with { Level = 3, ProbePending = 4 }, Utc(10, 10), 1).Days[0].Mandatory;
        Assert.Equal((5, 3), (l3.Probe, l3.Programme));
    }

    [Fact]
    public void Probe_is_zero_on_level1_when_results_auto_is_off_or_no_slot_left_today()
    {
        var probing = Input(startListOn: false) with { Level = 2, ProbePending = 3, ProbeQuota = 5 };
        Assert.Equal(0, LogligDayForecastRules.Days(probing with { Level = 1 }, Utc(10, 10), 1).Days[0].Mandatory.Probe);
        Assert.Equal(0, LogligDayForecastRules.Days(probing with { ResultsAutoOn = false }, Utc(10, 10), 1).Days[0].Mandatory.Probe);
        // 23:30 по Израилю: слоты 20:00 и 22:00 прошли, заход после них был — сегодня проба уже не пойдёт.
        Assert.Equal(0, LogligDayForecastRules.Days(probing with { ResultsLastAttemptAt = Utc(10, 20) }, Utc(10, 21, 30), 1).Days[0].Mandatory.Probe);
    }

    [Fact]
    public void Probe_future_day_counts_one_day_non_championships_ending_that_day()
    {
        var input = Input(startListOn: false, rows:
        [
            new LogligDayForecastRow(Row(1, 12), false),
            new LogligDayForecastRow(Row(2, 12, name: "אליפות ישראל"), false),   // чемпионат — без пробы в прогнозе
            new LogligDayForecastRow(Row(3, 11, dayEnd: 12), false),             // многодневка
        ]) with { Level = 2, ProbePending = 0, ProbeQuota = 5 };

        var days = LogligDayForecastRules.Days(input, Utc(10, 10), 3).Days;

        Assert.Equal(0, days[0].Mandatory.Probe);
        Assert.Equal(1, days[2].Mandatory.Probe);
    }
}
