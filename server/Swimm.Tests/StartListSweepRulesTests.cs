using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// П3 (docs/plans/prod-auto-pull-plan.md §4.3, Р-4): кого обход стартовых протоколов смотрит в
/// тик. Время фиксированное — ноябрь, Израиль UTC+2.
/// </summary>
public class StartListSweepRulesTests
{
    // 20.11.2026 10:00 UTC = 12:00 по Израилю.
    private static readonly DateTime Now = new(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = new(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);

    private static StartListPullFact Pull(TimeSpan ago, string status = StartListPullStatus.Ok, int entries = 120) =>
        new(Now - ago, status, 30, entries, 0, 0, 0);

    private static StartListSweepCandidate Comp(int daysFromToday, bool logligId = true,
        DateTime? firstHeat = null, params StartListPullFact[] pulls) =>
        new(1, Today.AddDays(daysFromToday), logligId, pulls, firstHeat);

    private static StartListSweepVerdict Decide(StartListSweepCandidate c, DateTime? now = null) =>
        StartListSweepRules.Decide(c, now ?? Now, daysAhead: 14);

    private static readonly StartListPullFact EmptyPull = new(default, StartListPullStatus.Empty, 30, 0, 0, 0, 0);

    // ── Ни разу не тянули — пора всем в окне ─────────────────────────────

    // ── Тихие часы 00–06 по Израилю (08.12.2026) ─────────────────────────
    // Декабрь: Израиль UTC+2 → 00:00 местного = 22:00 UTC накануне, 06:00 = 04:00 UTC.
    [Theory]
    [InlineData(21, 59, false)] // 23:59 — ещё можно
    [InlineData(22, 0, true)]   // 00:00 — тихо
    [InlineData(1, 30, true)]   // 03:30
    [InlineData(3, 59, true)]   // 05:59
    [InlineData(4, 0, false)]   // 06:00 — снова идёт
    [InlineData(10, 0, false)]  // полдень
    public void QuietHours_MidnightToSixIsrael(int utcHour, int minute, bool quiet) =>
        Assert.Equal(quiet, StartListSweepRules.InQuietHours(new DateTime(2026, 12, 8, utcHour, minute, 0, DateTimeKind.Utc)));

    // Лето: UTC+3 → 00:00 местного = 21:00 UTC.
    [Fact]
    public void QuietHours_FollowIsraelSummerTime()
    {
        Assert.True(StartListSweepRules.InQuietHours(new DateTime(2026, 7, 1, 21, 0, 0, DateTimeKind.Utc)));
        Assert.False(StartListSweepRules.InQuietHours(new DateTime(2026, 7, 1, 3, 0, 0, DateTimeKind.Utc)));
    }


    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Never_pulled_is_due_anywhere_in_window(int days) =>
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(days)));

    [Theory]
    [InlineData(-1)]
    [InlineData(15)]
    public void Past_or_beyond_window_is_out(int days) =>
        Assert.Equal(StartListSweepVerdict.OutOfWindow, Decide(Comp(days)));

    // ── Слоты: «пора», если сегодняшний слот полосы наступил, а забора после него не было ───
    // Now = 12:00 по Израилю; слоты за 3 дня и в день старта — 06:00, за 1–2 дня — 06:00 и 20:00.

    [Fact]
    public void Far_start_is_checked_once_per_slot()
    {
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(Comp(3, pulls: Pull(TimeSpan.FromHours(1)))));
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(Comp(3, pulls: Pull(TimeSpan.FromHours(6)))));  // ровно в слот
        // Забор до сегодняшнего слота (05:00) — слот ещё не закрыт.
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(3, pulls: Pull(TimeSpan.FromHours(7)))));
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(3, pulls: Pull(TimeSpan.FromHours(24)))));
    }

    [Fact]
    public void Start_beyond_the_slot_window_is_out_of_level_window()
    {
        Assert.Equal(StartListSweepVerdict.OutOfLevelWindow, Decide(Comp(4)));
        Assert.Equal(StartListSweepVerdict.OutOfLevelWindow, Decide(Comp(14)));
    }

    [Fact]
    public void Far_start_without_loglig_id_waits_for_details()
    {
        Assert.Equal(StartListSweepVerdict.WaitingLogligId, Decide(Comp(3, logligId: false)));
        // А ближайший без loglig-id — тянем: забор сам дочитает comp.asp.
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(2, logligId: false)));
    }

    [Fact]
    public void Failed_pull_closes_the_slot_like_any_other_and_waits_for_the_next_one()
    {
        Assert.Equal(StartListSweepVerdict.TooEarly,
            Decide(Comp(3, pulls: Pull(TimeSpan.FromHours(1), StartListPullStatus.Error, 0))));
        Assert.Equal(StartListSweepVerdict.TooEarly,
            Decide(Comp(3, pulls: Pull(TimeSpan.FromHours(3), StartListPullStatus.Error, 0))));
        Assert.Equal(StartListSweepVerdict.Due,
            Decide(Comp(3, pulls: Pull(TimeSpan.FromHours(7), StartListPullStatus.Error, 0))));
    }

    // ── 1–2 дня до старта ────────────────────────────────────────────────

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Near_start_without_seeding_follows_slots(int days)
    {
        var empty = Pull(TimeSpan.FromHours(1), StartListPullStatus.Empty, 0);
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(Comp(days, pulls: empty)));
        var older = Pull(TimeSpan.FromHours(7), StartListPullStatus.Empty, 0);
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(days, pulls: older)));
    }

    [Fact]
    public void Day_three_follows_the_far_slot_even_without_seeding()
    {
        var empty = Pull(TimeSpan.FromHours(4), StartListPullStatus.Empty, 0);
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(Comp(3, pulls: empty)));
    }

    [Fact]
    public void Near_start_with_seeding_follows_slots()
    {
        // Посев забран раньше, последний забор — после утреннего слота.
        var seeded = Comp(2, pulls: [Pull(TimeSpan.FromHours(10)), Pull(TimeSpan.FromHours(4))]);
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(seeded));

        var later = Comp(2, pulls: [Pull(TimeSpan.FromHours(10)), Pull(TimeSpan.FromHours(7))]);
        Assert.Equal(StartListSweepVerdict.Due, Decide(later));
    }

    [Fact]
    public void Seeded_means_ok_or_partial_with_entries()
    {
        Assert.False(StartListSweepRules.IsSeeded([]));
        Assert.False(StartListSweepRules.IsSeeded([EmptyPull]));
        Assert.False(StartListSweepRules.IsSeeded([EmptyPull with { Status = StartListPullStatus.Ok }])); // ok без заявок
        Assert.False(StartListSweepRules.IsSeeded([EmptyPull with { Status = StartListPullStatus.Error, Entries = 5 }]));
        Assert.True(StartListSweepRules.IsSeeded([EmptyPull with { Status = StartListPullStatus.Partial, Entries = 5 }]));
        // Посев был, потом сбой — ошибка закрывает слот, как любой забор: повтора через 3 ч нет, ждём следующий слот.
        var seededThenError = Comp(1, pulls: [Pull(TimeSpan.FromHours(20)), Pull(TimeSpan.FromHours(3), StartListPullStatus.Error, 0)]);
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(seededThenError));
    }

    // ── День старта: слот 06:00 до первого заплыва, потом не трогать ────

    [Fact]
    public void Start_day_before_first_heat_follows_the_slot()
    {
        var firstHeat = Now.AddHours(2);
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(Comp(0, firstHeat: firstHeat, pulls: Pull(TimeSpan.FromHours(1)))));
        Assert.Equal(StartListSweepVerdict.TooEarly, Decide(Comp(0, firstHeat: firstHeat, pulls: Pull(TimeSpan.FromHours(3)))));
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(0, firstHeat: firstHeat, pulls: Pull(TimeSpan.FromHours(7)))));
        // Время первого заплыва неизвестно — тоже по слоту.
        Assert.Equal(StartListSweepVerdict.Due, Decide(Comp(0, pulls: Pull(TimeSpan.FromHours(7)))));
    }

    [Fact]
    public void Start_day_after_first_heat_is_left_alone()
    {
        var started = Comp(0, firstHeat: Now.AddMinutes(-1), pulls: Pull(TimeSpan.FromHours(8)));
        Assert.Equal(StartListSweepVerdict.Started, Decide(started));
        // Ровно в момент первого заплыва — уже начался.
        Assert.Equal(StartListSweepVerdict.Started, Decide(Comp(0, firstHeat: Now)));
    }

    [Fact]
    public void First_heat_on_another_date_does_not_count()
    {
        // Р86: время заплыва на чужую дату — как «не назначено».
        var wrongDate = Comp(0, firstHeat: Now.AddDays(-5));
        Assert.Equal(StartListSweepVerdict.Due, Decide(wrongDate));
    }

    [Fact]
    public void Start_day_is_israel_date_not_utc_date()
    {
        // 20.11 23:30 UTC = 21.11 01:30 по Израилю: старт 21.11 — уже «сегодня».
        var lateNight = new DateTime(2026, 11, 20, 23, 30, 0, DateTimeKind.Utc);
        Assert.Equal(0, StartListSweepRules.DaysToStart(Today.AddDays(1), lateNight));
        Assert.Equal(-1, StartListSweepRules.DaysToStart(Today, lateNight));
        Assert.Equal(DateTimeKind.Utc, StartListSweepRules.IsraelToday(lateNight).Kind);
    }

    [Fact]
    public void Window_shorter_than_default_is_respected()
    {
        Assert.Equal(StartListSweepVerdict.OutOfWindow, StartListSweepRules.Decide(Comp(3), Now, daysAhead: 2));
        Assert.Equal(StartListSweepVerdict.Due, StartListSweepRules.Decide(Comp(2), Now, daysAhead: 2));
    }

    // ── Суточная догрузка loglig-id ──────────────────────────────────────

    [Fact]
    public void Details_run_once_per_israel_day()
    {
        Assert.True(StartListSweepRules.DetailsDue(null, Now));
        Assert.False(StartListSweepRules.DetailsDue(Now.AddHours(-3), Now));             // тот же день
        Assert.False(StartListSweepRules.DetailsDue(Now.AddHours(-11), Now));            // 01:00 сегодня по Израилю, хотя UTC — вчера
        Assert.True(StartListSweepRules.DetailsDue(Now.AddHours(-13), Now));             // 23:00 вчера по Израилю
        // 21:30 UTC = 23:30 по Израилю, 22:30 UTC = 00:30 следующего дня — новый день.
        Assert.True(StartListSweepRules.DetailsDue(
            new DateTime(2026, 11, 20, 21, 30, 0, DateTimeKind.Utc), new DateTime(2026, 11, 20, 22, 30, 0, DateTimeKind.Utc)));
    }
}
