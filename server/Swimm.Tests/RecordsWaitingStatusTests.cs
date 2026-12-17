using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Строка состояния дашборда «ждём национальные / можно брать» (просьба Влада 11.12.2026):
/// все ветки правила <see cref="RecordsWaitingStatus"/> и хвост итога прогона records-check.
/// </summary>
public class RecordsWaitingStatusTests
{
    private static readonly DateTime At = new(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc);

    private static CountryRecordBehindWorldDto Row(int id, string country, string national = "22.75") =>
        new(id, country, "F", "25m", "Freestyle", "50", national, "Holder", "2025-01-01",
            "22.57", "Holder", "2026-12-05", "0.18");

    private static RecordsWaitingProbeResult Probe(
        IReadOnlyList<RecordsWaitingUpdatedRow>? updated = null, IReadOnlyList<string>? failed = null,
        string? error = null) =>
        new(At, 3, 2, updated ?? [], failed ?? [], error);

    [Fact]
    public void Nothing_waiting_is_ok_without_text()
    {
        var status = RecordsWaitingStatus.Evaluate([], Probe());

        Assert.Equal(RecordsWaitingStates.Ok, status.State);
        Assert.Null(status.Text);
        Assert.Null(status.Link);
    }

    [Fact]
    public void Israel_alone_is_not_waiting()
    {
        // Израиль прогон по странам не трогает (И-13) — ждать от него нечего.
        var status = RecordsWaitingStatus.Evaluate([Row(1, "ISR")], null);

        Assert.Equal(RecordsWaitingStates.Ok, status.State);
    }

    [Fact]
    public void Waiting_when_source_has_not_updated_any_row()
    {
        var status = RecordsWaitingStatus.Evaluate([Row(1, "USA"), Row(2, "USA"), Row(3, "AUS")], Probe());

        Assert.Equal(RecordsWaitingStates.Waiting, status.State);
        Assert.Equal("Ждём национальные: 3 рекорда у 2 стран — источник ещё не обновил", status.Text);
        Assert.Equal((3, 2, 0), (status.Waiting, status.Countries, status.Updated));
        Assert.Equal(At, status.CheckedAt);
        Assert.Null(status.Link);
    }

    [Fact]
    public void Waiting_text_declines_single_record_and_country()
    {
        var status = RecordsWaitingStatus.Evaluate([Row(1, "USA")], Probe());

        Assert.Equal("Ждём национальные: 1 рекорд у 1 страны — источник ещё не обновил", status.Text);
    }

    [Fact]
    public void Waiting_names_countries_that_failed_to_download()
    {
        var status = RecordsWaitingStatus.Evaluate([Row(1, "USA"), Row(3, "AUS")], Probe(failed: ["AUS"]));

        Assert.Equal(RecordsWaitingStates.Waiting, status.State);
        Assert.EndsWith("источник ещё не обновил, не скачались: AUS", status.Text);
    }

    [Fact]
    public void Ready_counts_rows_the_source_already_updated()
    {
        var status = RecordsWaitingStatus.Evaluate(
            [Row(1, "USA"), Row(2, "USA"), Row(3, "AUS")],
            Probe(updated: [new(2, "22.57")]));

        Assert.Equal(RecordsWaitingStates.Ready, status.State);
        Assert.Equal("Национальные обновились: 1 из 3 — можно брать", status.Text);
        Assert.Equal(1, status.Updated);
        Assert.Equal("/Admin/Import?diff=records", status.Link);
    }

    [Fact]
    public void Old_probe_does_not_say_ready_after_the_row_was_applied()
    {
        // Строку применили (наше время стало 22.57), потом она снова ждёт уже другой мировой:
        // старая проба с тем же временем «можно брать» говорить не должна.
        var status = RecordsWaitingStatus.Evaluate(
            [Row(2, "USA", national: "22.57")], Probe(updated: [new(2, "22.57")]));

        Assert.Equal(RecordsWaitingStates.Waiting, status.State);
    }

    [Fact]
    public void Updated_rows_that_no_longer_wait_are_ignored()
    {
        var status = RecordsWaitingStatus.Evaluate([Row(1, "USA")], Probe(updated: [new(99, "22.00")]));

        Assert.Equal(RecordsWaitingStates.Waiting, status.State);
    }

    [Fact]
    public void Probe_never_ran_is_unknown_not_waiting()
    {
        var status = RecordsWaitingStatus.Evaluate([Row(1, "USA")], null);

        Assert.Equal(RecordsWaitingStates.Unknown, status.State);
        Assert.Contains("источник ещё не проверяли", status.Text);
        Assert.Null(status.CheckedAt);
    }

    [Fact]
    public void Failed_probe_is_said_honestly()
    {
        var status = RecordsWaitingStatus.Evaluate([Row(1, "USA")], Probe(error: "504 Gateway Timeout"));

        Assert.Equal(RecordsWaitingStates.Failed, status.State);
        Assert.Equal(
            "Ждём национальные: 1 рекорд у 1 страны — проверить источник не удалось: 504 Gateway Timeout",
            status.Text);
        Assert.Equal(At, status.CheckedAt);
    }

    [Fact]
    public void Probe_summary_covers_every_outcome()
    {
        Assert.Null(RecordsWaitingStatus.ProbeSummary(RecordsWaitingProbeOutcome.NotNeeded));
        Assert.Equal("ожидающие: проба пропущена — идёт прогон стран",
            RecordsWaitingStatus.ProbeSummary(new(null, "идёт прогон стран")));
        Assert.Equal("ожидающие: источник обновил 1 из 3",
            RecordsWaitingStatus.ProbeSummary(new(Probe(updated: [new(2, "22.57")]))));
        Assert.Equal("ожидающие: источник обновил 0 из 3, не скачались: AUS",
            RecordsWaitingStatus.ProbeSummary(new(Probe(failed: ["AUS"]))));
        Assert.Equal("ожидающие: проба упала — сеть",
            RecordsWaitingStatus.ProbeSummary(new(Probe(error: "сеть"))));
    }

    [Fact]
    public void Details_round_trip_and_reject_foreign_json()
    {
        var json = RecordsWaitingProbeDetails.Serialize(Probe(updated: [new(2, "22.57")], failed: ["AUS"]));
        var back = RecordsWaitingProbeDetails.Parse(json);

        Assert.NotNull(back);
        Assert.Equal(At, back!.CheckedAt);
        Assert.Equal(new RecordsWaitingUpdatedRow(2, "22.57"), Assert.Single(back.Updated));
        Assert.Equal(["AUS"], back.FailedCountries);

        Assert.Null(RecordsWaitingProbeDetails.Serialize(null));
        Assert.Null(RecordsWaitingProbeDetails.Parse(null));
        Assert.Null(RecordsWaitingProbeDetails.Parse("{\"changes\":[]}"));   // подробности discovery
        Assert.Null(RecordsWaitingProbeDetails.Parse("не json"));
    }

    // ── автозапуск прогона всех стран (17.12.2026) ──

    [Fact]
    public void New_finding_is_a_row_or_time_the_previous_probe_did_not_have()
    {
        var before = Probe(updated: [new(2, "22.57"), new(3, "50.10")]);

        Assert.True(RecordsWaitingAutoRun.IsNewFinding(null, Probe(updated: [new(2, "22.57")])));
        Assert.True(RecordsWaitingAutoRun.IsNewFinding(Probe(), Probe(updated: [new(2, "22.57")])));
        Assert.True(RecordsWaitingAutoRun.IsNewFinding(before, Probe(updated: [new(2, "22.57"), new(5, "01:02.17")])));
        Assert.True(RecordsWaitingAutoRun.IsNewFinding(before, Probe(updated: [new(2, "22.40")])));

        // Строка остаётся «обновлённой» до Apply — та же находка новой не считается.
        Assert.False(RecordsWaitingAutoRun.IsNewFinding(before, Probe(updated: [new(3, "50.10"), new(2, "22.57")])));
        Assert.False(RecordsWaitingAutoRun.IsNewFinding(before, Probe(updated: [new(3, "50.10")])));
        Assert.False(RecordsWaitingAutoRun.IsNewFinding(null, null));
        Assert.False(RecordsWaitingAutoRun.IsNewFinding(null, Probe()));
        Assert.False(RecordsWaitingAutoRun.IsNewFinding(null, Probe(updated: [new(2, "22.57")], error: "сеть")));
    }

    [Fact]
    public void Fresh_mark_is_set_on_new_finding_and_carried_while_it_stays()
    {
        var day1 = Probe(updated: [new(2, "22.57")]);
        var mark1 = RecordsWaitingAutoRun.FreshAt(null, day1);
        Assert.Equal(At, mark1);

        // Сутки спустя находка та же — отметка прежняя, а не время новой пробы.
        var day2 = Probe(updated: [new(2, "22.57")]) with { CheckedAt = At.AddDays(1) };
        Assert.Equal(At, RecordsWaitingAutoRun.FreshAt(day1 with { FreshAt = mark1 }, day2));

        // Появилась ещё одна — отметка сдвигается на эту пробу.
        var day3 = Probe(updated: [new(2, "22.57"), new(5, "01:02.17")]) with { CheckedAt = At.AddDays(2) };
        Assert.Equal(At.AddDays(2), RecordsWaitingAutoRun.FreshAt(day2 with { FreshAt = At }, day3));

        // Обновлённых нет или проба упала — отметки нет.
        Assert.Null(RecordsWaitingAutoRun.FreshAt(day1 with { FreshAt = mark1 }, Probe()));
        Assert.Null(RecordsWaitingAutoRun.FreshAt(day1 with { FreshAt = mark1 }, Probe(updated: [new(2, "22.57")], error: "сеть")));
    }

    [Fact]
    public void Auto_run_starts_once_per_mark_and_not_after_a_full_run()
    {
        var probe = Probe(updated: [new(2, "22.57")]) with { FreshAt = At };

        // Полного прогона не было или он старше отметки — ставим.
        Assert.True(RecordsWaitingAutoRun.ShouldRun(probe, null, null));
        Assert.True(RecordsWaitingAutoRun.ShouldRun(probe, At.AddDays(-3), null));

        // Прогон после отметки уже был (дифф ждёт Apply) — не повторяем.
        Assert.False(RecordsWaitingAutoRun.ShouldRun(probe, At.AddHours(2), null));
        // Этот процесс отметку уже отрабатывал (прогон упал, не дойдя до журнала) — круга нет.
        Assert.False(RecordsWaitingAutoRun.ShouldRun(probe, null, At));

        // Проба без отметки (старый формат), пустая или упавшая — не ставим.
        Assert.False(RecordsWaitingAutoRun.ShouldRun(Probe(updated: [new(2, "22.57")]), null, null));
        Assert.False(RecordsWaitingAutoRun.ShouldRun(Probe() with { FreshAt = At }, null, null));
        Assert.False(RecordsWaitingAutoRun.ShouldRun(null, null, null));
    }

    [Fact]
    public void Fresh_mark_survives_the_details_round_trip()
    {
        var probe = Probe(updated: [new(2, "22.57")]) with { FreshAt = At };
        Assert.Equal(At, RecordsWaitingProbeDetails.Parse(RecordsWaitingProbeDetails.Serialize(probe))!.FreshAt);
        // Подробности до 17.12.2026 отметки не несут.
        Assert.Null(RecordsWaitingProbeDetails.Parse(RecordsWaitingProbeDetails.Serialize(Probe()))!.FreshAt);
    }
}
