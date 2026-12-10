using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Уровень 1 старт-листов (docs/plans/loglig-request-levels-plan.md §2.3, В7, В14): окно 3 дня, слоты по Израилю
/// (дальше 2 дней — 06:00; за 2 и 1 день — 06:00 и 20:00; день старта — 06:00), ошибка повтора не даёт.
/// Декабрь: Израиль UTC+2, 06:00 местного = 04:00 UTC, 20:00 = 18:00 UTC.
/// </summary>
public class StartListSweepLevel1Tests
{
    private static readonly DateTime Today = new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
    private static readonly StartListSweepOptions L1 = StartListSweepOptions.Default;

    private static DateTime Utc(int day, int hour, int minute = 0) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

    private static StartListSweepCandidate Comp(int daysFromToday, bool logligId = true, DateTime? firstHeat = null,
        params StartListPullFact[] pulls) =>
        new(1, Today.AddDays(daysFromToday), logligId, pulls, firstHeat);

    private static StartListPullFact PullAt(DateTime at, string status = StartListPullStatus.Ok) =>
        new(at, status, 30, status == StartListPullStatus.Ok ? 120 : 0, 0, 0, 0);

    private static StartListSweepVerdict Decide(StartListSweepCandidate c, DateTime now) =>
        StartListSweepRules.Decide(c, now, daysAhead: 14, L1);

    [Fact]
    public void Default_is_level_one_and_standard_is_level_two()
    {
        Assert.True(StartListSweepOptions.Default.IsGentle);
        Assert.False(StartListSweepOptions.Standard.IsGentle);
        Assert.Equal(3, L1.L1WindowDays);
        Assert.Equal([6], L1.FarSlots);
        Assert.Equal([6, 20], L1.NearSlots);
        Assert.Equal([6], L1.StartDaySlots);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(14)]
    public void Beyond_three_days_is_out_of_level_window(int days) =>
        Assert.Equal(StartListSweepVerdict.OutOfLevelWindow, Decide(Comp(days), Utc(10, 10)));

    [Fact]
    public void Three_days_before_one_check_at_six()
    {
        // 05:59 местного — слота сегодня ещё не было.
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(Comp(3), Utc(10, 3, 59)));
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(3), Utc(10, 4)));
        // Забрали в 06:05 — до завтра больше нечего, 20:00 на третьем дне нет.
        var pulled = Comp(3, pulls: PullAt(Utc(10, 4, 5)));
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(pulled, Utc(10, 19)));
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(pulled, Utc(10, 21)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void One_and_two_days_before_check_at_six_and_twenty(int days)
    {
        var morning = Comp(days, pulls: PullAt(Utc(10, 4, 5)));
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(morning, Utc(10, 17, 59)));
        Assert.Equal(StartListSweepVerdict.Due, Decide(morning, Utc(10, 18)));
        var evening = Comp(days, pulls: [PullAt(Utc(10, 4, 5)), PullAt(Utc(10, 18, 3))]);
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(evening, Utc(10, 21)));
    }

    [Fact]
    public void Start_day_one_check_at_six_and_nothing_after()
    {
        var pulled = Comp(0, pulls: PullAt(Utc(10, 4, 2)));
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(pulled, Utc(10, 18, 30)));
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(0), Utc(10, 5)));
    }

    [Fact]
    public void Error_waits_for_the_next_slot_no_retry()
    {
        // В7: в 06:00 упало — в 09:00 (через 3 ч) повтора нет, следующий заход — 20:00.
        var failed = Comp(1, pulls: PullAt(Utc(10, 4, 1), StartListPullStatus.Error));
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(failed, Utc(10, 7, 30)));
        Assert.Equal(StartListSweepVerdict.Due, Decide(failed, Utc(10, 18)));
    }

    [Fact]
    public void Yesterdays_missed_slot_is_not_caught_up_at_night()
    {
        // Вчера в 20:00 не тянули (процесс лежал). В 02:00 сегодня сегодняшнего слота ещё нет — ждём 06:00.
        var c = Comp(1, pulls: PullAt(Utc(9, 4, 5)));
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(c, Utc(10, 0)));
        Assert.Equal(StartListSweepVerdict.Due, Decide(c, Utc(10, 4)));
    }

    [Fact]
    public void Without_loglig_id_far_start_waits_near_start_goes()
    {
        Assert.Equal(StartListSweepVerdict.WaitingLogligId, Decide(Comp(3, logligId: false), Utc(10, 10)));
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(2, logligId: false), Utc(10, 10)));
    }

    [Fact]
    public void Window_and_slots_are_settings()
    {
        var o = L1 with { L1WindowDays = 5, L1FarSlots = "8", L1NearSlots = "7,13", L1StartDaySlots = "5" };
        Assert.Equal(StartListSweepVerdict.Due, StartListSweepRules.Decide(Comp(5), Utc(10, 6), 14, o));       // 08:00
        Assert.Equal(StartListSweepVerdict.TooEarly, StartListSweepRules.Decide(Comp(5), Utc(10, 5), 14, o));  // 07:00
        Assert.Equal(StartListSweepVerdict.OutOfLevelWindow, StartListSweepRules.Decide(Comp(6), Utc(10, 6), 14, o));
        var near = Comp(1, pulls: PullAt(Utc(10, 5, 1)));
        Assert.Equal(StartListSweepVerdict.Due, StartListSweepRules.Decide(near, Utc(10, 11), 14, o));         // 13:00
    }

    [Fact]
    public void Level_window_never_exceeds_days_ahead()
    {
        // StartListDaysAhead = 2 короче окна уровня — правит он.
        Assert.Equal(StartListSweepVerdict.OutOfWindow, StartListSweepRules.Decide(Comp(3), Utc(10, 10), 2, L1));
    }

    [Fact]
    public void AnyDue_is_the_tick_gate()
    {
        var done = Comp(3, pulls: PullAt(Utc(10, 4, 5)));
        var far = Comp(10);
        Assert.False(StartListSweepRules.AnyDue([done, far], Utc(10, 10), 14, L1));
        Assert.True(StartListSweepRules.AnyDue([done, far, Comp(2)], Utc(10, 10), 14, L1));
    }

    [Fact]
    public void NextDueAt_walks_the_slots_across_days()
    {
        // За 3 дня, забрали в 06:05 → следующий заход завтра в 06:00 (уже за 2 дня).
        var c = Comp(3, pulls: PullAt(Utc(10, 4, 5)));
        Assert.Equal(Utc(11, 4), StartListSweepRules.NextDueAt(c, Utc(10, 10), 14, L1));
        // За 1 день, после утра → сегодня 20:00.
        var near = Comp(1, pulls: PullAt(Utc(10, 4, 5)));
        Assert.Equal(Utc(10, 18), StartListSweepRules.NextDueAt(near, Utc(10, 10), 14, L1));
        // За окном (5 дней) → первый слот, когда войдёт в окно: через 2 дня в 06:00.
        Assert.Equal(Utc(12, 4), StartListSweepRules.NextDueAt(Comp(5), Utc(10, 10), 14, L1));
    }

    [Fact]
    public void NextDueAt_stops_at_first_heat()
    {
        // Завтрашний старт, первый заплыв в 05:30 местного — слот 06:00 дня старта уже не нужен.
        var c = Comp(1, firstHeat: Utc(11, 3, 30), pulls: [PullAt(Utc(10, 4, 5)), PullAt(Utc(10, 18, 2))]);
        Assert.Null(StartListSweepRules.NextDueAt(c, Utc(10, 20), 14, L1));
    }

    [Fact]
    public void Due_now_is_now()
    {
        Assert.Equal(Utc(10, 10), StartListSweepRules.NextDueAt(Comp(2), Utc(10, 10), 14, L1));
    }

    [Fact]
    public void Level_two_without_slack_next_is_last_pull_plus_interval()
    {
        var c = Comp(5, pulls: PullAt(Utc(10, 8)));
        Assert.Equal(Utc(11, 8), StartListSweepRules.NextDueAt(c, Utc(10, 10), 14, StartListSweepOptions.Standard));
    }

    [Fact]
    public void Federation_days_cover_the_whole_meet()
    {
        Assert.Equal([new DateOnly(2026, 12, 10)], StartListSheetRules.FederationDays(Today, Today));
        Assert.Equal(3, StartListSheetRules.FederationDays(Today, Today.AddDays(2)).Count);
        // Конец раньше начала — только первый день.
        Assert.Equal([new DateOnly(2026, 12, 10)], StartListSheetRules.FederationDays(Today, Today.AddDays(-1)));
        Assert.Equal(31, StartListSheetRules.FederationDays(Today, Today.AddDays(100)).Count);
    }
}
