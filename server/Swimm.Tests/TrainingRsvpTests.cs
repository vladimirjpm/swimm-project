using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Ответы «иду / не уверен / не приду» на занятие группы (docs/plans/entity-hero-roles-plan.md,
/// Ш2): ключ и окно занятия (<see cref="TrainingRsvpRules"/>) и сервис
/// (<see cref="TrainingRsvpService"/>). Решения Влада 28.09.2026: отвечает ПОЛЬЗОВАТЕЛЬ, тренер
/// может ответить за участника; полоса считается по активным участникам-аккаунтам.
/// </summary>
public class TrainingRsvpTests
{
    // Вторник 29.09.2026 — ближайшее занятие; «сейчас» — понедельник 28.09, полдень.
    private static readonly DateOnly Tue = new(2026, 9, 29);
    private static readonly DateTime MondayNoon = new(2026, 9, 28, 12, 0, 0);
    private const string TueKey = "2026-09-29-2000";

    private static GroupTrainingSchedule TueSat() => new()
    {
        Slots =
        [
            new GroupTrainingSlot { Day = 2, Start = "20:00", End = "21:00" },
            new GroupTrainingSlot { Day = 6, Start = "10:00", End = "12:00" },
        ],
    };

    /// <summary>Каждый день в 20:00 — для проверок окна без подбора дня недели.</summary>
    private static GroupTrainingSchedule Daily() => new()
    {
        Slots = Enumerable.Range(1, 7).Select(d => new GroupTrainingSlot { Day = d, Start = "20:00" }).ToList(),
    };

    // ── TrainingRsvpRules ───────────────────────────────────────────────────

    [Fact]
    public void SessionKey_RoundTrips()
    {
        var key = TrainingRsvpRules.SessionKey(Tue, "20:00");

        Assert.Equal(TueKey, key);
        Assert.True(TrainingRsvpRules.TryParseSessionKey(key, out var date, out var start));
        Assert.Equal((Tue, "20:00"), (date, start));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2026-09-29 2000")]
    [InlineData("2026-09-29-2500")]
    [InlineData("2026-13-01-2000")]
    [InlineData("2026-09-29-20:00")]
    public void SessionKey_Garbage_IsRejected(string? key)
    {
        Assert.False(TrainingRsvpRules.TryParseSessionKey(key, out _, out _));
    }

    [Fact]
    public void FindSlot_MatchesDayOfWeekAndStart()
    {
        var schedule = TueSat();

        Assert.NotNull(TrainingRsvpRules.FindSlot(schedule, Tue, "20:00"));
        Assert.Null(TrainingRsvpRules.FindSlot(schedule, Tue, "19:00"));               // не то время
        Assert.Null(TrainingRsvpRules.FindSlot(schedule, Tue.AddDays(1), "20:00"));    // среда
        Assert.NotNull(TrainingRsvpRules.FindSlot(schedule, new DateOnly(2026, 10, 3), "10:00")); // суббота
    }

    /// <summary>Занятие по расписанию на дату (без разовых и отмен) — как в Find.</summary>
    private static TrainingOccurrences.Occurrence? Occ(GroupTrainingSchedule schedule, DateOnly date, string start,
        params TrainingOccurrences.Cancellation[] cancellations) =>
        TrainingOccurrences.Find(schedule, [], cancellations, date, start);

    [Fact]
    public void Viewable_WindowIsWeekBackToFourWeeksAhead()
    {
        var today = DateOnly.FromDateTime(MondayNoon);
        var schedule = Daily();

        Assert.True(TrainingRsvpRules.IsViewable(Occ(schedule, today.AddDays(-TrainingRsvpRules.ManagerDaysBack), "20:00"), MondayNoon));
        Assert.False(TrainingRsvpRules.IsViewable(Occ(schedule, today.AddDays(-TrainingRsvpRules.ManagerDaysBack - 1), "20:00"), MondayNoon));
        Assert.True(TrainingRsvpRules.IsViewable(Occ(schedule, today.AddDays(TrainingRsvpRules.DaysAhead), "20:00"), MondayNoon));
        Assert.False(TrainingRsvpRules.IsViewable(Occ(schedule, today.AddDays(TrainingRsvpRules.DaysAhead + 1), "20:00"), MondayNoon));
        Assert.False(TrainingRsvpRules.IsViewable(Occ(schedule, today, "21:00"), MondayNoon));  // нет в расписании
        Assert.False(TrainingRsvpRules.IsViewable(null, MondayNoon));
    }

    [Fact]
    public void Viewable_Manager_SeesPastDaysBack_MemberStillWeek()
    {
        var today = DateOnly.FromDateTime(MondayNoon);
        var schedule = Daily();
        var old = Occ(schedule, today.AddDays(-TrainingRsvpRules.PastDaysBack), "20:00");
        var tooOld = Occ(schedule, today.AddDays(-TrainingRsvpRules.PastDaysBack - 1), "20:00");

        Assert.True(TrainingRsvpRules.IsViewable(old, MondayNoon, isManager: true));
        Assert.False(TrainingRsvpRules.IsViewable(tooOld, MondayNoon, isManager: true));
        Assert.False(TrainingRsvpRules.IsViewable(old, MondayNoon));          // флаг участника — неделя;
        // прошедшее глубже участнику — своё правило IsMemberPast (26.11.2026, MemberPastTrainingTests).
        Assert.True(TrainingRsvpRules.IsMemberPast(old, MondayNoon));
        // Смотреть глубже — не значит править: окно правки управляющего прежнее.
        Assert.Equal("This training is too old to change.",
            TrainingRsvpRules.EditBlockReason(old, MondayNoon, isManager: true));
    }

    [Fact]
    public void Edit_MemberUntilStart_ManagerAWeekAfter()
    {
        var schedule = Daily();
        var today = DateOnly.FromDateTime(MondayNoon);
        var beforeStart = today.ToDateTime(new TimeOnly(19, 59));
        var atStart = today.ToDateTime(new TimeOnly(20, 0));

        Assert.Null(TrainingRsvpRules.EditBlockReason(Occ(schedule, today, "20:00"), beforeStart, isManager: false));
        Assert.NotNull(TrainingRsvpRules.EditBlockReason(Occ(schedule, today, "20:00"), atStart, isManager: false));
        // Тренер правит «кто пришёл» по факту — неделю после занятия.
        Assert.Null(TrainingRsvpRules.EditBlockReason(Occ(schedule, today, "20:00"), atStart, isManager: true));
        Assert.Null(TrainingRsvpRules.EditBlockReason(Occ(schedule, today.AddDays(-7), "20:00"), MondayNoon, isManager: true));
        Assert.NotNull(TrainingRsvpRules.EditBlockReason(Occ(schedule, today.AddDays(-8), "20:00"), MondayNoon, isManager: true));
        // Вперёд — не дальше четырёх недель, никому.
        Assert.NotNull(TrainingRsvpRules.EditBlockReason(Occ(schedule, today.AddDays(29), "20:00"), MondayNoon, isManager: true));
        // Нет такого занятия — прежний текст.
        Assert.Equal("There is no such training in the schedule.",
            TrainingRsvpRules.EditBlockReason(Occ(schedule, today, "21:00"), MondayNoon, isManager: true));
        Assert.Equal("There is no such training in the schedule.",
            TrainingRsvpRules.EditBlockReason(null, MondayNoon, isManager: false));
    }

    [Fact]
    public void Edit_Cancelled_BlocksMemberAndManager()
    {
        var schedule = Daily();
        var today = DateOnly.FromDateTime(MondayNoon);
        var cancelled = Occ(schedule, today, "20:00", new TrainingOccurrences.Cancellation(today, "20:00", "Pool closed"));

        Assert.Equal("This training is cancelled.", TrainingRsvpRules.EditBlockReason(cancelled, MondayNoon, isManager: false));
        Assert.Equal("This training is cancelled.", TrainingRsvpRules.EditBlockReason(cancelled, MondayNoon, isManager: true));
        // Смотреть отменённое можно — ответы на месте, тренеру видно, что отменил.
        Assert.True(TrainingRsvpRules.IsViewable(cancelled, MondayNoon));
    }

    [Fact]
    public void Edit_OneOff_AcceptsAnswerUntilStart()
    {
        var schedule = new GroupTrainingSchedule();   // расписания нет — только разовое
        var today = DateOnly.FromDateTime(MondayNoon);
        var oneOff = new TrainingOccurrences.OneOff(7, today, "20:00", "Underwater filming", "technique", "25m");
        var occ = TrainingOccurrences.Find(schedule, [oneOff], [], today, "20:00");

        Assert.NotNull(occ);
        Assert.Null(TrainingRsvpRules.EditBlockReason(occ, MondayNoon, isManager: false));
        Assert.Equal("This training has already started.",
            TrainingRsvpRules.EditBlockReason(occ, today.ToDateTime(new TimeOnly(20, 0)), isManager: false));
    }

    // ── TrainingRsvpService ─────────────────────────────────────────────────

    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name).Options);

    private sealed record Seed(int GroupId, int Coach, int Anna, int Boris, int Vera, int Pending, int Outsider);

    /// <summary>
    /// Группа с расписанием Tue/Sat; участники-аккаунты Anna (пловчиха), Boris (пловец), Vera
    /// (без пловца); Pending — заявка; Coach управляет группой, но в составе не состоит.
    /// </summary>
    private static async Task<Seed> SeedAsync(SwimmDbContext db)
    {
        AppUser U(string name) => new() { Email = $"{name}@example.com", DisplayName = name, SecurityStamp = "s" };
        var coach = U("Coach");
        var anna = U("Anna");
        var boris = U("Boris");
        var vera = U("Vera");
        var pending = U("Pending");
        var outsider = U("Outsider");
        var annaSwimmer = new Swimmer { LastName = "A", FirstName = "Anna", Gender = "female", BirthYear = 1980 };
        var borisSwimmer = new Swimmer { LastName = "B", FirstName = "Boris", Gender = "male", BirthYear = 1980 };
        var group = new HubGroup
        {
            Name = "Dolphins", Slug = "dolphins", Owner = coach, TrainingSchedule = TueSat().ToJson(),
        };
        db.AddRange(coach, anna, boris, vera, pending, outsider, annaSwimmer, borisSwimmer, group);
        await db.SaveChangesAsync();

        db.HubGroupUserMembers.AddRange(
            new HubGroupUserMember { HubGroupId = group.Id, UserId = anna.Id, SwimmerId = annaSwimmer.Id },
            new HubGroupUserMember { HubGroupId = group.Id, UserId = boris.Id, SwimmerId = borisSwimmer.Id },
            new HubGroupUserMember { HubGroupId = group.Id, UserId = vera.Id },
            new HubGroupUserMember { HubGroupId = group.Id, UserId = pending.Id, Status = HubGroupUserMemberStatus.Pending });
        await db.SaveChangesAsync();
        return new Seed(group.Id, coach.Id, anna.Id, boris.Id, vera.Id, pending.Id, outsider.Id);
    }

    private static TrainingRsvpInputDto Answer(string? answer, string? note = null, int? userId = null) =>
        new() { Answer = answer, Note = note, UserId = userId };

    [Fact]
    public async Task Member_Answers_CountsAndMine_NoPeopleList()
    {
        await using var db = CreateDb(nameof(Member_Answers_CountsAndMine_NoPeopleList));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);

        var result = await service.SetAsync(s.GroupId, TueKey, s.Anna, false, Answer("yes", "late"), MondayNoon);

        var dto = Assert.IsType<TrainingRsvpDto>(result.Rsvp);
        Assert.Equal((1, 0, 0, 3), (dto.Yes, dto.Maybe, dto.No, dto.Total));   // pending в знаменателе нет
        Assert.Equal(("yes", "late", false), (dto.Mine!.Answer, dto.Mine.Note, dto.Mine.SetByCoach));
        Assert.True(dto.IsMember);
        Assert.True(dto.CanAnswer);
        Assert.False(dto.CanManage);
        Assert.Null(dto.People);                         // список людей — только управляющему
        Assert.Equal(("2026-09-29", "20:00", "21:00"), (dto.Date, dto.Start, dto.End));
    }

    [Fact]
    public async Task SameButtonAgain_ClearsTheAnswer_AndNoteGoesWithNo()
    {
        await using var db = CreateDb(nameof(SameButtonAgain_ClearsTheAnswer_AndNoteGoesWithNo));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);

        await service.SetAsync(s.GroupId, TueKey, s.Anna, false, Answer("no", "late"), MondayNoon);
        Assert.Null((await db.HubGroupTrainingRsvps.SingleAsync()).Note);    // к «не приду» заметка не нужна

        var cleared = await service.SetAsync(s.GroupId, TueKey, s.Anna, false, Answer(null), MondayNoon);

        Assert.Null(cleared.Rsvp!.Mine);
        Assert.Equal(0, cleared.Rsvp.No);
        Assert.Empty(db.HubGroupTrainingRsvps);
    }

    [Theory]
    [InlineData("going", null)]
    [InlineData("yes", "sleepy")]
    public async Task BadAnswerOrNote_Is400(string answer, string? note)
    {
        await using var db = CreateDb(nameof(BadAnswerOrNote_Is400) + answer + note);
        var s = await SeedAsync(db);

        var result = await new TrainingRsvpService(db).SetAsync(s.GroupId, TueKey, s.Anna, false, Answer(answer, note), MondayNoon);

        Assert.Equal(400, result.Status);
        Assert.Empty(db.HubGroupTrainingRsvps);
    }

    [Fact]
    public async Task NotInSchedule_OrStarted_IsRejected()
    {
        await using var db = CreateDb(nameof(NotInSchedule_OrStarted_IsRejected));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);

        var wrongTime = await service.SetAsync(s.GroupId, "2026-09-29-1900", s.Anna, false, Answer("yes"), MondayNoon);
        var started = await service.SetAsync(s.GroupId, TueKey, s.Anna, false, Answer("yes"), Tue.ToDateTime(new TimeOnly(20, 5)));

        Assert.Equal(400, wrongTime.Status);
        Assert.Equal(400, started.Status);
        Assert.Null(await service.GetAsync(s.GroupId, "2026-09-29-1900", s.Anna, false, MondayNoon));
        Assert.Null(await service.GetAsync(s.GroupId, "garbage", s.Anna, false, MondayNoon));
    }

    [Fact]
    public async Task OnlyActiveMembersAnswerForThemselves()
    {
        await using var db = CreateDb(nameof(OnlyActiveMembersAnswerForThemselves));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);

        var pending = await service.SetAsync(s.GroupId, TueKey, s.Pending, false, Answer("yes"), MondayNoon);
        // Управляющий вне состава в полосе не считается — сам за себя он не отвечает.
        var coachSelf = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, Answer("yes"), MondayNoon);

        Assert.Equal(400, pending.Status);
        Assert.Equal(400, coachSelf.Status);
        Assert.Empty(db.HubGroupTrainingRsvps);
    }

    [Fact]
    public async Task Coach_AnswersForAMember_AndSeesEveryone()
    {
        await using var db = CreateDb(nameof(Coach_AnswersForAMember_AndSeesEveryone));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);
        await service.SetAsync(s.GroupId, TueKey, s.Boris, false, Answer("maybe"), MondayNoon);

        var result = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, Answer("yes", userId: s.Anna), MondayNoon);

        var dto = result.Rsvp!;
        Assert.True(dto.CanManage);
        Assert.False(dto.IsMember);
        Assert.Null(dto.Mine);
        // Порядок: иду → не уверен → без ответа; пол — по пловцу участника.
        Assert.Equal(
            [("Anna", "yes", "female", true), ("Boris", "maybe", "male", false), ("Vera", null, null, false)],
            dto.People!.Select(p => (p.Name, p.Answer, p.Gender, p.SetByCoach)));
        // Ряд «кто идёт» шапки (08.12.2026) — имя без фамилии: у аккаунта-пловца — имя пловца.
        Assert.Equal(["Anna", "Boris", "Vera"], dto.People!.Select(p => p.FirstName));

        // Анна видит у себя, что ответ поставил тренер.
        var anna = await service.GetAsync(s.GroupId, TueKey, s.Anna, false, MondayNoon);
        Assert.True(anna!.Mine!.SetByCoach);

        // Анна переотвечает сама — пометка «тренер» снимается.
        var own = await service.SetAsync(s.GroupId, TueKey, s.Anna, false, Answer("no"), MondayNoon);
        Assert.False(own.Rsvp!.Mine!.SetByCoach);
    }

    [Fact]
    public async Task ForSomeoneElse_OnlyTheCoach_AndOnlyForActiveMembers()
    {
        await using var db = CreateDb(nameof(ForSomeoneElse_OnlyTheCoach_AndOnlyForActiveMembers));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);

        var byMember = await service.SetAsync(s.GroupId, TueKey, s.Anna, false, Answer("yes", userId: s.Boris), MondayNoon);
        var forOutsider = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, Answer("yes", userId: s.Outsider), MondayNoon);
        var forPending = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, Answer("yes", userId: s.Pending), MondayNoon);

        Assert.Equal(403, byMember.Status);
        Assert.Equal(400, forOutsider.Status);
        Assert.Equal(400, forPending.Status);
        Assert.Empty(db.HubGroupTrainingRsvps);
    }

    [Fact]
    public async Task AnswersOfPeopleWhoLeft_AreNotCounted()
    {
        await using var db = CreateDb(nameof(AnswersOfPeopleWhoLeft_AreNotCounted));
        var s = await SeedAsync(db);
        // Строка осталась от того, кто теперь только в заявке (или ушёл).
        db.HubGroupTrainingRsvps.Add(new HubGroupTrainingRsvp
        {
            HubGroupId = s.GroupId, SessionDate = Tue, SessionStart = "20:00", UserId = s.Pending, Answer = "yes",
        });
        await db.SaveChangesAsync();

        var dto = await new TrainingRsvpService(db).GetAsync(s.GroupId, TueKey, s.Coach, true, MondayNoon);

        Assert.Equal((0, 3), (dto!.Yes, dto.Total));
        Assert.DoesNotContain(dto.People!, p => p.UserId == s.Pending);
    }

    [Fact]
    public async Task LeavingTheGroup_DropsUpcomingAnswers_KeepsPastOnes()
    {
        await using var db = CreateDb(nameof(LeavingTheGroup_DropsUpcomingAnswers_KeepsPastOnes));
        var s = await SeedAsync(db);
        var today = DateOnly.FromDateTime(IsraelTimeNow());
        db.HubGroupTrainingRsvps.AddRange(
            new HubGroupTrainingRsvp { HubGroupId = s.GroupId, SessionDate = today.AddDays(3), SessionStart = "20:00", UserId = s.Anna, Answer = "yes" },
            new HubGroupTrainingRsvp { HubGroupId = s.GroupId, SessionDate = today.AddDays(-3), SessionStart = "20:00", UserId = s.Anna, Answer = "yes" },
            new HubGroupTrainingRsvp { HubGroupId = s.GroupId, SessionDate = today.AddDays(3), SessionStart = "20:00", UserId = s.Boris, Answer = "yes" });
        await db.SaveChangesAsync();

        var result = await new HubGroupUserService(db, new HubGroupCrudCore(db), new NullSettings()).LeaveAsync(s.GroupId, s.Anna);

        Assert.True(result.Success);
        Assert.Equal(
            [(s.Anna, today.AddDays(-3)), (s.Boris, today.AddDays(3))],
            db.HubGroupTrainingRsvps.OrderBy(r => r.UserId).Select(r => new ValueTuple<int, DateOnly>(r.UserId!.Value, r.SessionDate)));
    }

    // ── Пловец группы без аккаунта (Р73) ────────────────────────────────────

    /// <summary>Пловец группы (Р71) «Gal» в составе — Source = private, аккаунта у него нет.</summary>
    private static async Task<(int SwimmerId, int MemberId)> AddGroupSwimmerAsync(SwimmDbContext db, int groupId,
        string first = "Gal", bool excluded = false)
    {
        var swimmer = new Swimmer { LastName = "G", FirstName = first, Gender = "male", BirthYear = 1985, PrivateHubGroupId = groupId };
        var member = new HubGroupMember
        {
            HubGroupId = groupId, Swimmer = swimmer, Role = "member", Source = HubGroupMemberSource.Private, IsExcluded = excluded,
        };
        db.HubGroupMembers.Add(member);
        await db.SaveChangesAsync();
        return (swimmer.Id, member.Id);
    }

    private static TrainingRsvpInputDto ForSwimmer(string? answer, int swimmerId, string? note = null) =>
        new() { Answer = answer, Note = note, SwimmerId = swimmerId };

    [Fact]
    public async Task Coach_AnswersForGroupSwimmer_CountedInBarListAndPool()
    {
        await using var db = CreateDb(nameof(Coach_AnswersForGroupSwimmer_CountedInBarListAndPool));
        var s = await SeedAsync(db);
        var (gal, _) = await AddGroupSwimmerAsync(db, s.GroupId);
        var service = new TrainingRsvpService(db);

        var before = await service.GetAsync(s.GroupId, TueKey, s.Coach, true, MondayNoon);
        Assert.Equal(4, before!.Total);                                   // 3 аккаунта + пловец группы
        Assert.Contains(before.People!, p => p.SwimmerId == gal && p.UserId == null && p.Answer == null);

        var result = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, ForSwimmer("yes", gal, "late"), MondayNoon);

        var dto = result.Rsvp!;
        Assert.Equal((1, 4), (dto.Yes, dto.Total));
        var row = dto.People!.Single(p => p.SwimmerId == gal);
        Assert.Equal(("G Gal", "yes", "late", "male", false), (row.Name, row.Answer, row.Note, row.Gender, row.SetByCoach));
        Assert.Equal("Gal", row.FirstName);                               // без фамилии — шапка и дорожка
        var stored = await db.HubGroupTrainingRsvps.SingleAsync();
        Assert.Equal((null, gal, s.Coach), (stored.UserId, stored.SwimmerId, stored.SetByUserId));

        // Участник видит его в бассейне: имя пловца, кружок не свой.
        var anna = await service.GetAsync(s.GroupId, TueKey, s.Anna, false, MondayNoon);
        var inPool = anna!.LaneView!.Lanes.SelectMany(l => l.People).Concat(anna.LaneView.NoLane).Single();
        Assert.Equal((null, gal, "G Gal", false), (inPool.UserId, inPool.SwimmerId, inPool.Name, inPool.IsMe));
        Assert.Equal("Gal", inPool.FirstName);
        Assert.Equal(1, anna.Yes);

        // Повторный тап снимает ответ.
        var cleared = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, ForSwimmer(null, gal), MondayNoon);
        Assert.Equal(0, cleared.Rsvp!.Yes);
        Assert.Empty(db.HubGroupTrainingRsvps);
    }

    [Fact]
    public async Task ForGroupSwimmer_OnlyTheCoach_OnlyActiveSwimmersOfThisGroup()
    {
        await using var db = CreateDb(nameof(ForGroupSwimmer_OnlyTheCoach_OnlyActiveSwimmersOfThisGroup));
        var s = await SeedAsync(db);
        var (gal, _) = await AddGroupSwimmerAsync(db, s.GroupId);
        var (inactive, _) = await AddGroupSwimmerAsync(db, s.GroupId, "Old", excluded: true);
        var annaSwimmer = await db.HubGroupUserMembers.Where(m => m.UserId == s.Anna).Select(m => m.SwimmerId!.Value).SingleAsync();
        var service = new TrainingRsvpService(db);

        var byMember = await service.SetAsync(s.GroupId, TueKey, s.Anna, false, ForSwimmer("yes", gal), MondayNoon);
        var both = await service.SetAsync(s.GroupId, TueKey, s.Coach, true,
            new TrainingRsvpInputDto { Answer = "yes", UserId = s.Anna, SwimmerId = gal }, MondayNoon);
        var forInactive = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, ForSwimmer("yes", inactive), MondayNoon);
        // Обычный пловец (не пловец группы) — за него отвечает его аккаунт.
        var forLoglig = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, ForSwimmer("yes", annaSwimmer), MondayNoon);

        Assert.Equal(403, byMember.Status);
        Assert.Equal(400, both.Status);
        Assert.Equal(400, forInactive.Status);
        Assert.Equal(400, forLoglig.Status);
        Assert.Empty(db.HubGroupTrainingRsvps);

        var dto = await service.GetAsync(s.GroupId, TueKey, s.Coach, true, MondayNoon);
        Assert.DoesNotContain(dto!.People!, p => p.SwimmerId == inactive);
        Assert.Equal(4, dto.Total);
    }

    [Fact]
    public async Task GroupSwimmerClaimedByAMember_AnswersThroughTheAccount_NotTwice()
    {
        await using var db = CreateDb(nameof(GroupSwimmerClaimedByAMember_AnswersThroughTheAccount_NotTwice));
        var s = await SeedAsync(db);
        var (gal, _) = await AddGroupSwimmerAsync(db, s.GroupId);
        // Тренер пометил Веру этим пловцом — теперь это один человек.
        var vera = await db.HubGroupUserMembers.SingleAsync(m => m.UserId == s.Vera);
        vera.SwimmerId = gal;
        await db.SaveChangesAsync();
        var service = new TrainingRsvpService(db);

        var forSwimmer = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, ForSwimmer("yes", gal), MondayNoon);
        var dto = await service.GetAsync(s.GroupId, TueKey, s.Coach, true, MondayNoon);

        Assert.Equal(400, forSwimmer.Status);
        Assert.Equal(3, dto!.Total);
        Assert.DoesNotContain(dto.People!, p => p.SwimmerId != null);
    }

    [Fact]
    public async Task GroupSwimmer_OnBreak_NotInTotal_GoingEndsTheBreak()
    {
        await using var db = CreateDb(nameof(GroupSwimmer_OnBreak_NotInTotal_GoingEndsTheBreak));
        var s = await SeedAsync(db);
        var (gal, _) = await AddGroupSwimmerAsync(db, s.GroupId);
        db.HubGroupBreaks.Add(new HubGroupBreak { HubGroupId = s.GroupId, SwimmerId = gal, Since = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc) });
        await db.SaveChangesAsync();
        var service = new TrainingRsvpService(db);

        var before = await service.GetAsync(s.GroupId, TueKey, s.Coach, true, MondayNoon);
        Assert.Equal(3, before!.Total);
        Assert.True(before.People!.Single(p => p.SwimmerId == gal).OnBreak);

        var after = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, ForSwimmer("yes", gal), MondayNoon);

        Assert.Equal(4, after.Rsvp!.Total);
        var ended = await db.HubGroupBreaks.SingleAsync();
        Assert.NotNull(ended.EndedAt);
        Assert.True(ended.EndedByRsvp);
    }

    [Fact]
    public async Task DeactivatingGroupSwimmer_DropsUpcomingAnswers_KeepsPastOnes()
    {
        await using var db = CreateDb(nameof(DeactivatingGroupSwimmer_DropsUpcomingAnswers_KeepsPastOnes));
        var s = await SeedAsync(db);
        var (gal, memberId) = await AddGroupSwimmerAsync(db, s.GroupId);
        var today = DateOnly.FromDateTime(IsraelTimeNow());
        db.HubGroupTrainingRsvps.AddRange(
            new HubGroupTrainingRsvp { HubGroupId = s.GroupId, SessionDate = today.AddDays(3), SessionStart = "20:00", SwimmerId = gal, Answer = "yes" },
            new HubGroupTrainingRsvp { HubGroupId = s.GroupId, SessionDate = today.AddDays(-3), SessionStart = "20:00", SwimmerId = gal, Answer = "yes" });
        await db.SaveChangesAsync();

        var result = await new HubGroupClubSubscriptionService(db, new HubGroupCrudCore(db))
            .SetExcludedAsync(s.GroupId, memberId, excluded: true);

        Assert.True(result.Success);
        Assert.Equal([today.AddDays(-3)], db.HubGroupTrainingRsvps.Select(r => r.SessionDate));
    }

    // ── Разовые занятия и отмена (Р9) ───────────────────────────────────────

    private const string WedOneOffKey = "2026-09-30-1800";

    /// <summary>Разовое занятие на среду 30.09 в 18:00 (в расписании Tue/Sat такого слота нет).</summary>
    private static async Task<TrainingSession> AddOneOffAsync(SwimmDbContext db, int groupId, bool asks = true,
        string start = "18:00", string title = "Underwater filming", string type = "technique", int day = 30)
    {
        var session = new TrainingSession
        {
            HubGroupId = groupId, ExternalTrainingId = "ui-" + Guid.NewGuid().ToString("N")[..12],
            Date = DateTime.SpecifyKind(new DateTime(2026, 9, day), DateTimeKind.Utc), StartTime = start,
            Title = title, Type = type, PoolType = "25m", AsksRsvp = asks,
        };
        db.TrainingSessions.Add(session);
        await db.SaveChangesAsync();
        return session;
    }

    [Fact]
    public async Task OneOff_TakesAnAnswer_AndNextListsItBetweenScheduleSlots()
    {
        await using var db = CreateDb(nameof(OneOff_TakesAnAnswer_AndNextListsItBetweenScheduleSlots));
        var s = await SeedAsync(db);
        var oneOff = await AddOneOffAsync(db, s.GroupId);
        await AddOneOffAsync(db, s.GroupId, asks: false, start: "19:00", title: "Plain record");   // без галки — не занятие
        var service = new TrainingRsvpService(db);

        var result = await service.SetAsync(s.GroupId, WedOneOffKey, s.Anna, false, Answer("yes"), MondayNoon);

        var dto = Assert.IsType<TrainingRsvpDto>(result.Rsvp);
        Assert.Equal((1, "yes", "Underwater filming", "technique", false), (dto.Yes, dto.Mine!.Answer, dto.Title, dto.Type, dto.Cancelled));
        Assert.Equal(("18:00", (string?)null, true), (dto.Start, dto.End, dto.CanAnswer));

        var next = await service.GetNextAsync(s.GroupId, MondayNoon);

        Assert.Equal(["2026-09-29-2000", WedOneOffKey, "2026-10-03-1000"], next!.Select(n => n.Id));
        var listed = next[1];
        Assert.Equal((true, "Underwater filming", "technique", oneOff.Id, "25m"),
            (listed.OneOff, listed.Title, listed.Type, listed.TrainingId, listed.PoolType));
        Assert.False(next[0].OneOff);
        Assert.Null(next[0].Title);
        Assert.Equal("21:00", next[0].End);
        // Без галки — такого занятия нет: ни ответа, ни строки в Next.
        var plain = await service.SetAsync(s.GroupId, "2026-09-30-1900", s.Anna, false, Answer("yes"), MondayNoon);
        Assert.Equal(400, plain.Status);
        Assert.DoesNotContain(next, n => n.Id == "2026-09-30-1900");
    }

    [Fact]
    public async Task OneOff_OnAScheduleSlotKey_IsOneOccurrence()
    {
        await using var db = CreateDb(nameof(OneOff_OnAScheduleSlotKey_IsOneOccurrence));
        var s = await SeedAsync(db);
        await AddOneOffAsync(db, s.GroupId, start: "20:00", title: "Test set night", type: "test-set", day: 29);   // вторник — слот 20:00
        var service = new TrainingRsvpService(db);

        var next = await service.GetNextAsync(s.GroupId, MondayNoon);

        var tuesday = Assert.Single(next!, n => n.Id == TueKey);
        Assert.Equal((false, "Test set night", "21:00"), (tuesday.OneOff, tuesday.Title, tuesday.End));   // End — от слота
        Assert.Equal(3, next!.Count);
    }

    [Fact]
    public async Task Cancel_BlocksAnswers_KeepsThem_RestoreBringsBack()
    {
        await using var db = CreateDb(nameof(Cancel_BlocksAnswers_KeepsThem_RestoreBringsBack));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);
        await service.SetAsync(s.GroupId, TueKey, s.Anna, false, Answer("yes"), MondayNoon);

        var cancelled = await service.CancelAsync(s.GroupId, TueKey, s.Coach, "  Pool closed ", MondayNoon);

        var dto = Assert.IsType<TrainingRsvpDto>(cancelled.Rsvp);
        Assert.Equal((true, "Pool closed", false, 1), (dto.Cancelled, dto.CancelReason, dto.CanAnswer, dto.Yes));   // ответы на месте
        var row = await db.HubGroupTrainingCancellations.SingleAsync();
        Assert.Equal((s.GroupId, Tue, "20:00", s.Coach), (row.HubGroupId, row.Date, row.Start, row.CreatedByUserId));

        // Ответить нельзя ни участнику, ни тренеру за участника.
        var byMember = await service.SetAsync(s.GroupId, TueKey, s.Boris, false, Answer("yes"), MondayNoon);
        var byCoach = await service.SetAsync(s.GroupId, TueKey, s.Coach, true, Answer("yes", userId: s.Boris), MondayNoon);
        Assert.Equal((400, "This training is cancelled."), (byMember.Status, byMember.Error));
        Assert.Equal(400, byCoach.Status);
        Assert.Single(db.HubGroupTrainingRsvps);

        // Смотреть можно, в Next остаётся с пометкой, ближайших не отменённых по-прежнему три.
        var viewed = await service.GetAsync(s.GroupId, TueKey, s.Anna, false, MondayNoon);
        Assert.True(viewed!.Cancelled);
        var next = await service.GetNextAsync(s.GroupId, MondayNoon);
        Assert.Equal(["2026-09-29-2000", "2026-10-03-1000", "2026-10-06-2000", "2026-10-10-1000"], next!.Select(n => n.Id));
        Assert.Equal([true, false, false, false], next.Select(n => n.Cancelled));
        Assert.Equal("Pool closed", next[0].CancelReason);

        var restored = await service.RestoreAsync(s.GroupId, TueKey, s.Coach, MondayNoon);

        Assert.Equal((false, null, true, 1), (restored.Rsvp!.Cancelled, restored.Rsvp.CancelReason, restored.Rsvp.CanAnswer, restored.Rsvp.Yes));
        Assert.Empty(db.HubGroupTrainingCancellations);
        var again = await service.SetAsync(s.GroupId, TueKey, s.Boris, false, Answer("yes"), MondayNoon);
        Assert.Equal(2, again.Rsvp!.Yes);
    }

    [Fact]
    public async Task Cancel_Twice_IsIdempotent_ReasonUpdated_RestoreOfNotCancelledIsOk()
    {
        await using var db = CreateDb(nameof(Cancel_Twice_IsIdempotent_ReasonUpdated_RestoreOfNotCancelledIsOk));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);

        Assert.Null((await service.CancelAsync(s.GroupId, TueKey, s.Coach, "Pool closed", MondayNoon)).Error);
        var second = await service.CancelAsync(s.GroupId, TueKey, s.Coach, "Coach is ill", MondayNoon);
        var noReason = await service.CancelAsync(s.GroupId, "2026-10-03-1000", s.Coach, null, MondayNoon);

        Assert.Equal("Coach is ill", second.Rsvp!.CancelReason);
        Assert.Equal(2, await db.HubGroupTrainingCancellations.CountAsync());
        Assert.Null(noReason.Rsvp!.CancelReason);

        Assert.Null((await service.RestoreAsync(s.GroupId, TueKey, s.Coach, MondayNoon)).Error);
        Assert.Null((await service.RestoreAsync(s.GroupId, TueKey, s.Coach, MondayNoon)).Error);   // уже не отменено
    }

    [Fact]
    public async Task Cancel_OneOff_Works_AndNothingExistingIs400()
    {
        await using var db = CreateDb(nameof(Cancel_OneOff_Works_AndNothingExistingIs400));
        var s = await SeedAsync(db);
        await AddOneOffAsync(db, s.GroupId);
        var service = new TrainingRsvpService(db);

        var oneOff = await service.CancelAsync(s.GroupId, WedOneOffKey, s.Coach, "Coach is ill", MondayNoon);
        var nothing = await service.CancelAsync(s.GroupId, "2026-09-30-1900", s.Coach, null, MondayNoon);   // нет такого занятия
        var tooFar = await service.CancelAsync(s.GroupId, "2026-11-10-2000", s.Coach, null, MondayNoon);    // вторник вне окна
        var tooOld = await service.CancelAsync(s.GroupId, "2026-09-15-2000", s.Coach, null, MondayNoon);    // вторник 13 дней назад
        var garbage = await service.CancelAsync(s.GroupId, "garbage", s.Coach, null, MondayNoon);
        var longReason = await service.CancelAsync(s.GroupId, TueKey, s.Coach, new string('x', TrainingRsvpRules.CancelReasonMax + 1), MondayNoon);
        var noGroup = await service.CancelAsync(9999, TueKey, s.Coach, null, MondayNoon);

        Assert.True(oneOff.Rsvp!.Cancelled);
        Assert.Equal((400, "There is no such training."), (nothing.Status, nothing.Error));
        Assert.Equal(400, tooFar.Status);
        Assert.Equal(400, tooOld.Status);
        Assert.Equal(404, garbage.Status);
        Assert.Equal(400, longReason.Status);
        Assert.Equal(404, noGroup.Status);
        Assert.Single(db.HubGroupTrainingCancellations);

        var restored = await service.RestoreAsync(s.GroupId, "2026-09-30-1900", s.Coach, MondayNoon);
        Assert.Equal(400, restored.Status);
    }

    private static DateTime IsraelTimeNow() => Swimm.Application.Constants.IsraelTime.ToLocal(DateTime.UtcNow);

    [Fact]
    public async Task Past_SessionsWithAnswersOrPlan_NewestFirst_CountsPerAnswer()
    {
        await using var db = CreateDb(nameof(Past_SessionsWithAnswersOrPlan_NewestFirst_CountsPerAnswer));
        var s = await SeedAsync(db);
        var service = new TrainingRsvpService(db);

        // Вт 29.09: двое идут, один нет. Сб 03.10: ответов нет, но есть план дорожек. Вт 06.10 — ещё впереди.
        await service.SetAsync(s.GroupId, TueKey, s.Anna, false, Answer("yes"), MondayNoon);
        await service.SetAsync(s.GroupId, TueKey, s.Boris, false, Answer("yes"), MondayNoon);
        await service.SetAsync(s.GroupId, TueKey, s.Vera, false, Answer("no"), MondayNoon);
        db.LanePlans.Add(new LanePlan { HubGroupId = s.GroupId, Date = new DateOnly(2026, 10, 3), LaneCount = 4 });
        await db.SaveChangesAsync();
        var sundayNoon = new DateTime(2026, 10, 4, 12, 0, 0);
        await service.SetAsync(s.GroupId, "2026-10-06-2000", s.Anna, false, Answer("yes"), sundayNoon);

        var past = await service.GetPastAsync(s.GroupId, sundayNoon);

        Assert.NotNull(past);
        Assert.Equal(["2026-10-03-1000", TueKey], past!.Select(p => p.Session.Id));
        Assert.Equal((0, 0, 0), (past[0].Yes, past[0].Maybe, past[0].No));
        Assert.Equal((2, 0, 1), (past[1].Yes, past[1].Maybe, past[1].No));
        Assert.Equal("21:00", past[1].Session.End);

        // Тренер открывает прошедшее и через неделю с лишним; участнику — только с опубликованным
        // планом (26.11.2026), а у 29.09 плана нет.
        var later = sundayNoon.AddDays(TrainingRsvpRules.ManagerDaysBack + 3);
        Assert.NotNull(await service.GetAsync(s.GroupId, TueKey, s.Coach, true, later));
        Assert.Null(await service.GetAsync(s.GroupId, TueKey, s.Anna, false, later));
    }

    [Fact]
    public async Task Past_UnknownGroup_Null()
    {
        await using var db = CreateDb(nameof(Past_UnknownGroup_Null));
        Assert.Null(await new TrainingRsvpService(db).GetPastAsync(12345, MondayNoon));
    }

    private sealed class NullSettings : ISettingsService
    {
        public IReadOnlyList<AdminSetting> GetAll() => [];
        public AdminSetting? Get(string key) => null;
        public T GetValue<T>(string key, T fallback) => fallback;
        public bool Update(string key, string newValue) => true;
    }
}
