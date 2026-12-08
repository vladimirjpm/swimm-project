using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// П6 (docs/plans/prod-auto-pull-plan.md §4.4): режим import — чистые правила <see cref="ResultsAutoRules"/>:
/// импортировать ли, «сошлось ли» после импорта, «импорт не удался» липкий, длина превью против длины задачи;
/// «ждёт тебя» с новыми вердиктами; опции импорта — как у пачки.
/// </summary>
public class ResultsAutoImportRulesTests
{
    private static readonly DateTime Day = new(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);

    private static VenuePoolLookup Found(string pool = "25m") =>
        new(VenuePoolLookupStatus.Found, "בריכת אפק", "אפק", pool,
            new VenuePoolEntry(1, "בריכת אפק", pool, false, null, "Vlad", Day));

    private static ResultsAutoGateInput Green(string? previewPool = null, BulkPullVerdict verdict = BulkPullVerdict.Clean,
        IReadOnlyList<string>? reasons = null, bool champ = false) =>
        new(verdict, reasons ?? [], champ, 1, new([new EventProgress("50 חופשי", false, 10, 10, true)]), null, Found(),
            PreviewPoolType: previewPool);

    private static ResultsAutoImportCheck Ok() => new(
        Written: true, Message: "Import complete: 176 created", FirstError: null, RowErrors: 0,
        Reconciliation: "Сверка с файлом: сошлось (176 строк)", ReconciliationMismatches: 0,
        DataChecks: "Проверки данных: чисто.", OpenErrorsBefore: 0, OpenErrorsAfter: 0, Days: 1);

    // ── импортировать ли ──────────────────────────────────────────────────────

    [Fact]
    public void Import_only_in_import_mode_and_only_would_take()
    {
        var take = ResultsAutoRules.Decide(Green());
        Assert.Equal(ResultsAutoVerdicts.WouldTake, take.Verdict);

        Assert.True(ResultsAutoRules.ShouldImport(ResultsAutoModes.Import, take));
        Assert.False(ResultsAutoRules.ShouldImport(ResultsAutoModes.Report, take));
        Assert.False(ResultsAutoRules.ShouldImport(ResultsAutoModes.Off, take));
    }

    [Fact]
    public void Records_never_imported_by_task()
    {
        // Рекорды классификатор ставит в «нужна проверка» — Decide превращает это в «ждёт тебя».
        var d = ResultsAutoRules.Decide(Green(verdict: BulkPullVerdict.NeedsReview,
            reasons: ["бьёт рекордов: 2 — нужна ручная проверка"]));
        Assert.Equal(ResultsAutoVerdicts.Blocked, d.Verdict);
        Assert.False(ResultsAutoRules.ShouldImport(ResultsAutoModes.Import, d));
    }

    [Fact]
    public void Championship_never_imported_by_task()
    {
        var d = ResultsAutoRules.Decide(Green(champ: true));
        Assert.Equal(ResultsAutoVerdicts.Blocked, d.Verdict);
        Assert.False(ResultsAutoRules.ShouldImport(ResultsAutoModes.Import, d));
        // …и до разбора, по имени.
        var pre = ResultsAutoRules.PreGate(new ResultsAutoCandidate(1, "אליפות ישראל לנוער", "new", "swimming", 1,
            Day, Day, false, false, null, null, null));
        Assert.Equal(ResultsAutoVerdicts.Blocked, pre?.Verdict);
    }

    [Fact]
    public void No_regulation_orange_is_not_imported()
    {
        var d = ResultsAutoRules.Decide(Green(verdict: BulkPullVerdict.NoRegulation, reasons: ["регламент не найден"]));
        Assert.Equal(ResultsAutoVerdicts.Blocked, d.Verdict);
        Assert.False(ResultsAutoRules.ShouldImport(ResultsAutoModes.Import, d));
    }

    [Fact]
    public void Preview_pool_differs_from_task_pool_blocks()
    {
        // Превью считало рекорды для 50m, а задача пошла бы с 25m из справочника — «рекордов нет» не про ту длину.
        var d = ResultsAutoRules.Decide(Green(previewPool: "50m"));
        Assert.Equal(ResultsAutoVerdicts.Blocked, d.Verdict);
        Assert.Contains(d.Reasons, r => r.Contains("длина бассейна у превью (50m) и у задачи (25m) разная"));

        Assert.Equal(ResultsAutoVerdicts.WouldTake, ResultsAutoRules.Decide(Green(previewPool: "25m")).Verdict);
        Assert.Equal(ResultsAutoVerdicts.WouldTake, ResultsAutoRules.Decide(Green(previewPool: null)).Verdict);
    }

    // ── после импорта ─────────────────────────────────────────────────────────

    [Fact]
    public void After_import_clean_is_imported()
    {
        var d = ResultsAutoRules.AfterImport(Ok());
        Assert.Equal(ResultsAutoVerdicts.Imported, d.Verdict);
        Assert.Empty(d.Reasons);
    }

    [Fact]
    public void After_import_nothing_written_is_failed_with_reason()
    {
        var d = ResultsAutoRules.AfterImport(Ok() with
        {
            Written = false, Message = "Import failed and was rolled back",
            FirstError = "Дубль: соревнование уже содержит результаты\n--- DEBUG LOG ---\nстрока",
        });
        Assert.Equal(ResultsAutoVerdicts.ImportFailed, d.Verdict);
        Assert.Equal(["импорт ничего не записал: Дубль: соревнование уже содержит результаты"], d.Reasons);
    }

    [Fact]
    public void After_import_exception_is_failed()
    {
        var d = ResultsAutoRules.AfterImport(Ok() with { Written = false, Exception = "connection reset" });
        Assert.Equal(ResultsAutoVerdicts.ImportFailed, d.Verdict);
        Assert.Equal(["импорт упал: connection reset"], d.Reasons);
    }

    [Fact]
    public void After_import_reconciliation_mismatch_is_mismatch_not_rollback()
    {
        var d = ResultsAutoRules.AfterImport(Ok() with
        {
            ReconciliationMismatches = 2, Reconciliation = "Сверка с файлом: РАСХОЖДЕНИЕ в 2 заплывах",
        });
        Assert.Equal(ResultsAutoVerdicts.ImportMismatch, d.Verdict);
        Assert.Contains("сверка с файлом: не сошлось заплывов — 2", d.Reasons[0]);
    }

    [Fact]
    public void After_import_lists_every_issue()
    {
        var d = ResultsAutoRules.AfterImport(Ok() with
        {
            Reconciliation = "", DataChecks = "", Days = 2,
        });
        Assert.Equal(ResultsAutoVerdicts.ImportMismatch, d.Verdict);
        Assert.Equal(
            ["сверка с файлом не выполнилась", "импорт лёг в дней: 2, ожидался один", "проверки данных после импорта не выполнились"],
            d.Reasons);
    }

    [Theory]
    [InlineData(3, 3, false)]
    [InlineData(3, 4, true)]
    [InlineData(3, 2, false)] // кто-то закрыл находку — не повод
    public void After_import_new_check_errors_are_mismatch(int before, int after, bool mismatch)
    {
        var d = ResultsAutoRules.AfterImport(Ok() with { OpenErrorsBefore = before, OpenErrorsAfter = after });
        Assert.Equal(mismatch ? ResultsAutoVerdicts.ImportMismatch : ResultsAutoVerdicts.Imported, d.Verdict);
        if (mismatch) Assert.Equal([$"открытых ошибок проверок данных стало больше: {before} → {after}"], d.Reasons);
    }

    [Fact]
    public void After_import_unknown_errors_before_does_not_block()
    {
        Assert.Equal(ResultsAutoVerdicts.Imported,
            ResultsAutoRules.AfterImport(Ok() with { OpenErrorsBefore = null, OpenErrorsAfter = 5 }).Verdict);
    }

    // ── липкость и «ждёт тебя» ─────────────────────────────────────────────────

    [Fact]
    public void Import_failed_is_never_due_again()
    {
        var c = new ResultsAutoCandidate(1, "ליגה", "new", "swimming", 16000, Day, Day, false, false, null,
            Day.AddHours(10), ResultsAutoVerdicts.ImportFailed);
        Assert.False(ResultsAutoRules.IsDue(c, Day.AddDays(5)));
        Assert.True(ResultsAutoRules.InWindow(c, Day.AddDays(1))); // в окне — но «пора» никогда
        Assert.Null(ResultsAutoRules.Pick([c], Day.AddDays(1)).Next);
    }

    [Fact]
    public void Import_failed_waits_without_24h_window()
    {
        var now = Day.AddDays(4);
        Assert.True(ResultsAutoWaiting.IsWaiting(ResultsAutoVerdicts.ImportFailed, Day, DiscoveredCompetitionStatus.New, false, now));
        Assert.False(ResultsAutoWaiting.IsWaiting(ResultsAutoVerdicts.ImportFailed, Day, DiscoveredCompetitionStatus.New, true, now));
        Assert.False(ResultsAutoWaiting.IsWaiting(ResultsAutoVerdicts.Blocked, Day, DiscoveredCompetitionStatus.New, false, now));
        Assert.False(ResultsAutoWaiting.IsWaiting(ResultsAutoVerdicts.Imported, now, DiscoveredCompetitionStatus.New, false, now));
    }

    [Fact]
    public void New_verdicts_have_labels()
    {
        Assert.Equal("затянула сама", ResultsAutoVerdicts.Label(ResultsAutoVerdicts.Imported));
        Assert.Equal("затянула, не сошлось", ResultsAutoVerdicts.Label(ResultsAutoVerdicts.ImportMismatch));
        Assert.Equal("импорт не удался", ResultsAutoVerdicts.Label(ResultsAutoVerdicts.ImportFailed));
        Assert.Equal(8, ResultsAutoVerdicts.All.Count);
    }

    // ── опции импорта — как у пачки ───────────────────────────────────────────

    [Fact]
    public void Import_options_never_overwrite_or_delete()
    {
        var row = new BulkPullRowDto(1, 17001, "ליגה", "20/11/2026", BulkPullVerdict.Clean, [], Guid.NewGuid(),
            176, 0, 1, null, null, [], HasMedals: true, HasClubStanding: false, IsChampionship: false,
            PointRuleClubsId: 12, PoolType: "25m");
        var o = BulkPullImportOptions.For(row, "25m");

        Assert.False(o.OverwriteExisting);
        Assert.False(o.DeleteMissing);
        Assert.Null(o.EventId);
        Assert.Null(o.NewEventName);
        Assert.Equal("25m", o.PoolType);
        Assert.Equal(12, o.PointRuleClubsId);
        Assert.True(o.IsAward);
        Assert.Equal("results-8-99", BulkPullImportOptions.CategoryKey);
    }
}
