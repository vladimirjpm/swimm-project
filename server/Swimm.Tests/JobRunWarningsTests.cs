using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Тревога прогона на /Admin/Jobs (решение Влада 17.12.2026): проба :2053 с 429 — жёлтая метка, не зелёная —
/// <see cref="JobRunWarnings"/>, <see cref="Loglig2053ProbeRules.IsWarningSummary"/>.
/// </summary>
public class JobRunWarningsTests
{
    private static readonly DateTime Now = new(2026, 12, 17, 10, 18, 0, DateTimeKind.Utc);

    private static JobRunLogRow Row(string name, string? summary, bool success = true) =>
        new(1, name, JobTriggers.Schedule, Now, Now.AddSeconds(11), success, summary, success ? null : "упало");

    private static JobRunLogRow Probe(Loglig2053ProbeOutcome o) => Row(JobNames.Loglig2053Probe, Loglig2053ProbeRules.Summary(o));

    private static Loglig2053ProbeOutcome Series(int? first429, string? error = null) =>
        new("series", Now, "prod", first429 is null ? 200 : 429, ErrorMessage: error,
            Series: new Loglig2053ProbeSeries(5, first429 is null ? 5 : 4, first429, 30, 6, 60, true));

    [Fact]
    public void Probe_429_blocked_error_and_bad_series_are_warnings()
    {
        Assert.True(JobRunWarnings.Is(Probe(new("429", Now, "prod", 429, 1822447, Now.AddDays(14)))));
        Assert.True(JobRunWarnings.Is(Probe(new("blocked", Now, "prod", BlockedUntilUtc: Now.AddDays(14)))));
        Assert.True(JobRunWarnings.Is(Probe(new("blocked", Now, "prod"))));
        Assert.True(JobRunWarnings.Is(Probe(new("error", Now, "prod", ErrorMessage: "timeout"))));
        Assert.True(JobRunWarnings.Is(Probe(new("still", Now, "prod", 429))));
        Assert.True(JobRunWarnings.Is(Probe(Series(4))));
        Assert.True(JobRunWarnings.Is(Probe(Series(null, "timeout"))));
    }

    [Fact]
    public void Probe_answer_without_429_and_clean_series_are_success()
    {
        Assert.False(JobRunWarnings.Is(Probe(new("ok", Now, "prod", 200, ProbesSinceLast429: 1, RequestsTodayProcess: 1))));
        Assert.False(JobRunWarnings.Is(Probe(Series(null))));
        Assert.Equal(JobRunOutcomes.Success, JobRunWarnings.Outcome(Probe(new("ok", Now, "prod", 200))));
    }

    [Fact]
    public void Old_rows_of_the_removed_block_measurement_are_warnings()
    {
        // Строки прода 17.12.2026 до PR #493 — в журнале так и лежат.
        Assert.True(JobRunWarnings.Is(Row(JobNames.Loglig2053Probe,
            "всё ещё 429 · блок длится ≥ 2 ч 16 мин (проверка 9) · UA: neutral")));
    }

    [Fact]
    public void Outcome_failed_beats_warning_and_other_jobs_never_warn()
    {
        Assert.Equal(JobRunOutcomes.Failed, JobRunWarnings.Outcome(Row(JobNames.Loglig2053Probe, "429 · Retry-After 60 с", success: false)));
        Assert.Equal(JobRunOutcomes.Warning, JobRunWarnings.Outcome(Row(JobNames.Loglig2053Probe, "429 · Retry-After 60 с")));
        Assert.Equal(JobRunOutcomes.Success, JobRunWarnings.Outcome(Row("discovery", "429 · что-то")));
        Assert.False(JobRunWarnings.Is(Row(JobNames.Loglig2053Probe, null)));
    }

    // ── results-auto ───────────────────────────────────────────────────────────

    private static JobRunLogRow Auto(string summary) => Row(JobNames.ResultsAuto, summary);

    [Fact]
    public void ResultsAuto_failed_row_is_warning()
    {
        // Строки прода 08.12 и 11.12.2026: сбой разбора при 429 и при выключенном :2053 — были зелёными.
        Assert.True(JobRunWarnings.Is(Auto(
            "import: в окне 3, пора 1 — «ליגה דולפין נתניה» #16914: сбой разбора — loglig: запросы остановлены до 2026-12-08 18:33:32Z после ответа 429 (loglig.com)")));
        Assert.True(JobRunWarnings.Is(Auto(
            "import: в окне 6, пора 6 — «ליגה א» #16935: затянула сама → #1948, 170 строк, 25m (regulation) | import: в окне 4, пора 2 — «ליגה ב» #16921: сбой разбора — регламент не проверить")));
        Assert.True(JobRunWarnings.Is(Auto("import: в окне 1, пора 1 — «ליגה» #1: импорт не удался — Дубль")));
    }

    [Fact]
    public void ResultsAuto_split_probe_failure_or_unanswered_is_warning()
    {
        Assert.True(JobRunWarnings.Is(Auto("import: в окне 0, пора 0 — прошедших стартов без результатов нет" + LogligSplitProbeRules.FailedTail)));
        Assert.True(JobRunWarnings.Is(Auto("import: в окне 0, пора 0 — …" + LogligSplitProbeRules.Tail(1, 0, 2, 0))));
        Assert.False(JobRunWarnings.Is(Auto("import: в окне 0, пора 0 — …" + LogligSplitProbeRules.Tail(1, 2, 0, 3))));
    }

    [Fact]
    public void ResultsAuto_waiting_not_finished_and_imported_stay_green()
    {
        Assert.False(JobRunWarnings.Is(Auto("import: в окне 6, пора 6 — «ליגה» #16912: ждёт тебя — предупреждение парсера: сбой разбора строки 925")));
        Assert.False(JobRunWarnings.Is(Auto("report: в окне 2, пора 1 — «ליגה» #5: ещё идёт — 3 события не проплыты")));
        Assert.False(JobRunWarnings.Is(Auto("import: в окне 1, пора 1 — «ליגה» #5: затянула сама → #1950, 120 строк, 25m (venue)")));
        Assert.False(JobRunWarnings.Is(Auto("import: в окне 4, пора 0 — все проверены недавно")));
    }

    [Fact]
    public void Monitor_builder_marks_warning_in_outcomes_and_history()
    {
        var rows = new[]
        {
            Row(JobNames.Loglig2053Probe, "429 · Retry-After 60 с"),
            Row(JobNames.Loglig2053Probe, "200 · проб подряд без 429: 1"),
        };
        Assert.Equal([JobRunOutcomes.Warning, JobRunOutcomes.Success], JobsMonitorBuilder.Outcomes(rows, running: false));
        Assert.True(JobsMonitorBuilder.History(rows[0]).Warning);
        Assert.False(JobsMonitorBuilder.History(rows[1]).Warning);
    }
}
