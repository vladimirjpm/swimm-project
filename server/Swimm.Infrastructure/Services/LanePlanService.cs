using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Domain;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// План дорожек занятия группы (docs/plans/lane-plans-plan.md, L2; ключ — занятие с CF5 плана
/// trainings-coach-flow, <see cref="LanePlanKey"/>). Запись — под advisory-lock группы: два первых
/// «Save» одного занятия в одну секунду иначе упали бы на UNIQUE (группа, дата, начало).
/// </summary>
public class LanePlanService : ILanePlanService
{
    private readonly SwimmDbContext _db;

    public LanePlanService(SwimmDbContext db) => _db = db;

    /// <summary>Первый ключ advisory-блокировки «планы дорожек группы» (второй — id группы).</summary>
    internal const int LanePlansLockClass = 0x48474C50; // "HGLP" — hub group lane plans

    /// <summary>Сколько планов отдаёт список — выбор даты, а не архив.</summary>
    private const int ListLimit = 200;

    /// <summary>Пловец видимого состава с местом в порядке состава.</summary>
    private sealed record RosterRow(int SwimmerId, string Name, string NameEn, int BirthYear, int SortKey);

    public async Task<List<LanePlanSummaryDto>> ListAsync(int hubGroupId, bool isManager)
    {
        var rows = await _db.LanePlans.AsNoTracking()
            .Where(p => p.HubGroupId == hubGroupId && (isManager || p.Status == LanePlanStatus.Published))
            .OrderByDescending(p => p.Date).ThenByDescending(p => p.Start)
            .Take(ListLimit)
            .Select(p => new { p.Date, p.Start, p.Status, p.LaneCount, p.MaxPerLane, p.ReservedLanes })
            .ToListAsync();

        return rows.Select(p => new LanePlanSummaryDto
        {
            Date = LanePlanRules.FormatDate(p.Date), Start = p.Start, SessionId = SessionIdOf(p.Date, p.Start),
            Status = p.Status, LaneCount = p.LaneCount, MaxPerLane = p.MaxPerLane, ReservedLanes = p.ReservedLanes,
        }).ToList();
    }

    public async Task<LanePlanAwayDto> GetAwayAsync(int hubGroupId, LanePlanKey key)
    {
        var onBreak = await HubGroupBreakQuery.LoadAsync(_db, hubGroupId, key.Date);

        var (bySwimmer, anyGoing) = await LoadAnswersBySwimmerAsync(hubGroupId, key);
        // «Can't come» — по ответам этого занятия (CF5); у плана дня (архив) — всей даты, и тогда
        // «нет» утром и «иду» вечером — в воде.
        var cantCome = bySwimmer.Where(g => g.Value.All(a => a == TrainingRsvpAnswer.No)).Select(g => g.Key).ToHashSet();
        // «Going» на это занятие перебивает «Doesn't train» (Р74: человек посчитан на этот день).
        var going = bySwimmer.Where(g => g.Value.Contains(TrainingRsvpAnswer.Yes)).Select(g => g.Key).ToHashSet();

        var away = onBreak.SwimmerIds.Where(id => !going.Contains(id)).Concat(cantCome).ToHashSet();

        // Настройка расписания «answered» (решение Влада 09.11.2026): раз на занятие кто-то ответил «Going»,
        // перекличка идёт — кто из состава не ответил вовсе, тоже не в воде. «Going» аккаунта без
        // пловца состава перекличку тоже открывает. Ответов «Going» нет — молчащие в воде, как при everyone.
        var scheduleJson = await _db.HubGroups.AsNoTracking()
            .Where(g => g.Id == hubGroupId)
            .Select(g => g.TrainingSchedule)
            .FirstOrDefaultAsync();
        var silentAreAway = GroupTrainingSchedule.Parse(scheduleJson).EffectiveLanePresence == GroupLanePresence.Answered
                            && anyGoing;
        if (away.Count == 0 && !silentAreAway) return new LanePlanAwayDto();

        var roster = await LoadRosterAsync(hubGroupId);
        if (silentAreAway)
        {
            var answered = bySwimmer.Keys.ToHashSet();
            away.UnionWith(roster.Select(r => r.SwimmerId).Where(id => !answered.Contains(id)));
        }
        if (away.Count == 0) return new LanePlanAwayDto();

        return new LanePlanAwayDto
        {
            SwimmerIds = roster.Select(r => r.SwimmerId).Where(away.Contains).ToList(),
        };
    }

    /// <summary>
    /// Ответы на занятие плана по пловцам состава (CF5: план — у занятия; у плана дня без занятия —
    /// на все занятия даты). Ответ аккаунта — его пловцу (тот же резолвер, что у вида по дорожкам),
    /// за пловца — ему. <c>AnyGoing</c> — «Going» есть хоть у кого-то, в том числе у аккаунта без
    /// пловца состава.
    /// </summary>
    private async Task<(Dictionary<int, List<string>> BySwimmer, bool AnyGoing)> LoadAnswersBySwimmerAsync(
        int hubGroupId, LanePlanKey key)
    {
        var (date, start) = (key.Date, key.Start);
        var answers = await _db.HubGroupTrainingRsvps.AsNoTracking()
            .Where(r => r.HubGroupId == hubGroupId && r.SessionDate == date && (start == null || r.SessionStart == start))
            .Select(r => new { r.UserId, r.SwimmerId, r.Answer })
            .ToListAsync();
        var userIds = answers.Where(a => a.UserId != null).Select(a => a.UserId!.Value).Distinct().ToList();
        var swimmerOf = await HubGroupPersonResolver.ResolveAsync(_db, hubGroupId, userIds);
        var bySwimmer = answers
            .Select(a => (SwimmerId: a.SwimmerId ?? (a.UserId is int uid ? swimmerOf[uid] : null), a.Answer))
            .Where(a => a.SwimmerId != null)
            .GroupBy(a => a.SwimmerId!.Value, a => a.Answer)
            .ToDictionary(g => g.Key, g => g.ToList());
        return (bySwimmer, answers.Any(a => a.Answer == TrainingRsvpAnswer.Yes));
    }

    public async Task<LanePlanDto?> GetAsync(int hubGroupId, LanePlanKey key, bool isManager, int? viewerUserId = null)
    {
        // По ключу занятия — его план. По голой дате (старые адреса Lanes, план дня без занятия) —
        // план дня, иначе первый по времени план этой даты; участнику — первый ОПУБЛИКОВАННЫЙ (утренний
        // черновик не должен прятать опубликованный вечерний).
        var (date, start, bySession) = (key.Date, key.Start, key.IsSession);
        var plan = await _db.LanePlans.AsNoTracking()
            .Include(p => p.Lanes).ThenInclude(l => l.Level)
            .Include(p => p.Swimmers)
            .AsSplitQuery()
            .Where(p => p.HubGroupId == hubGroupId && p.Date == date && (!bySession || p.Start == start)
                        && (isManager || p.Status == LanePlanStatus.Published))
            .OrderBy(p => p.Start != null).ThenBy(p => p.Start)
            .FirstOrDefaultAsync();
        if (plan == null || (!isManager && plan.Status != LanePlanStatus.Published)) return null;

        var roster = await LoadRosterAsync(hubGroupId);
        var levels = await LoadSwimmerLevelsAsync(hubGroupId);
        var rosterById = roster.ToDictionary(r => r.SwimmerId);
        var onBreak = await HubGroupBreakQuery.LoadAsync(_db, hubGroupId, plan.Date);

        // Ушедшие из состава остаются в снимке — имена берём из справочника пловцов.
        var departedIds = plan.Swimmers.Select(s => s.SwimmerId).Where(id => !rosterById.ContainsKey(id)).ToList();
        var departed = departedIds.Count == 0
            ? new Dictionary<int, RosterRow>()
            : (await _db.Swimmers.AsNoTracking()
                .Where(s => departedIds.Contains(s.Id))
                .Select(s => new
                {
                    s.Id,
                    Name = (s.LastName + " " + s.FirstName).Trim(),
                    NameEn = (s.LastNameEn + " " + s.FirstNameEn).Trim(),
                    s.BirthYear,
                })
                .ToListAsync())
              .ToDictionary(s => s.Id, s => new RosterRow(s.Id, s.Name, s.NameEn, s.BirthYear, int.MaxValue));

        // Закрепление — рабочая пометка тренера: участнику не отдаём.
        var pinnedIds = isManager
            ? plan.Swimmers.Where(s => s.Pinned && s.LaneNo != null).Select(s => s.SwimmerId).ToHashSet()
            : [];

        LanePlanSwimmerDto ToDto(int swimmerId)
        {
            var inRoster = rosterById.TryGetValue(swimmerId, out var row);
            if (!inRoster) departed.TryGetValue(swimmerId, out row);
            return new LanePlanSwimmerDto
            {
                SwimmerId = swimmerId,
                Name = row?.Name ?? "",
                NameEn = row?.NameEn ?? "",
                BirthYear = row?.BirthYear ?? 0,
                LevelId = levels.TryGetValue(swimmerId, out var level) ? level.LevelId : null,
                SubLevel = level?.SubLevel,
                LeftGroup = !inRoster,
                OnBreak = onBreak.SwimmerIds.Contains(swimmerId),
                Pinned = pinnedIds.Contains(swimmerId),
            };
        }

        int SortKey(int swimmerId) => rosterById.TryGetValue(swimmerId, out var r) ? r.SortKey : int.MaxValue;

        // Заплыв (этап 3 потоков): управляющему — как сохранён (редактор сверяет его со своим черновиком
        // workout), участнику — только действующий при опубликованном workout.
        var workout = WorkoutRules.Parse(plan.Workout);
        int? HeatOf(LanePlanSwimmer s) => isManager ? s.HeatNo : WorkoutRules.EffectiveHeat(workout, s.LaneNo, s.HeatNo);

        List<LanePlanSwimmerDto> Bucket(int? laneNo) => plan.Swimmers
            .Where(s => s.LaneNo == laneNo)
            .OrderBy(s => s.OrderNo).ThenBy(s => SortKey(s.SwimmerId)).ThenBy(s => s.SwimmerId)
            .Select(s =>
            {
                var dto = ToDto(s.SwimmerId);
                dto.HeatNo = HeatOf(s);
                return dto;
            })
            .ToList();

        var inPlan = plan.Swimmers.Select(s => s.SwimmerId).ToHashSet();
        var mySwimmers = viewerUserId is int uid ? await LoadMySwimmersAsync(hubGroupId, uid, inPlan) : [];
        if (mySwimmers.Count > 0)
        {
            var seenAt = (await HubGroupSeenStore.GetAsync(_db, hubGroupId, viewerUserId!.Value))?.LanesSeenAt;
            var rows = plan.Swimmers.ToDictionary(s => s.SwimmerId);
            foreach (var my in mySwimmers)
                my.MovedFromLane = UnseenMove(rows[my.SwimmerId], seenAt);
        }

        return new LanePlanDto
        {
            Date = LanePlanRules.FormatDate(plan.Date),
            Start = plan.Start,
            SessionId = SessionIdOf(plan.Date, plan.Start),
            Status = plan.Status,
            LaneCount = plan.LaneCount,
            MaxPerLane = plan.MaxPerLane,
            ReservedLanes = plan.ReservedLanes,
            Note = plan.Note,
            UpdatedAt = plan.UpdatedAt,
            // Workout целиком — только управляющему; участнику — версия его уровня в lane_view (CF6).
            Workout = isManager ? workout : null,
            Lanes = plan.Lanes
                .Where(l => l.LaneNo <= plan.LaneCount)
                .OrderBy(l => l.LaneNo)
                .Select(l => new LanePlanLaneDto
                {
                    LaneNo = l.LaneNo,
                    Level = l.Level == null ? null : new LanePlanLevelDto
                    {
                        Id = l.Level.Id, Rank = l.Level.Rank, Name = l.Level.Name, Color = l.Level.Color,
                    },
                    Workout = l.Workout,
                    Swimmers = Bucket(l.LaneNo),
                })
                .ToList(),
            Unassigned = Bucket(null),
            // Кого тренер снял — видит только он: участнику это знать незачем.
            NotToday = isManager
                ? roster.Where(r => !inPlan.Contains(r.SwimmerId)).Select(r => ToDto(r.SwimmerId)).ToList()
                : [],
            // План дня без занятия (архив, CF5) не правится никем.
            CanEdit = isManager && plan.Start != null,
            MySwimmers = mySwimmers,
        };
    }

    /// <summary>
    /// Перенос, которого зритель ещё не видел: тренер переставил пловца в опубликованном плане
    /// после последнего открытия вида Lanes (никогда не открывал — любой перенос новый).
    /// </summary>
    private static int? UnseenMove(LanePlanSwimmer row, DateTime? lanesSeenAt) =>
        row.MovedFromLaneNo is int from && row.MovedAt is DateTime at && from != row.LaneNo
        && (lanesSeenAt == null || lanesSeenAt < at)
            ? from
            : null;

    public Task MarkSeenAsync(int hubGroupId, int viewerUserId) =>
        HubGroupSeenStore.TouchAsync(_db, hubGroupId, viewerUserId, s => s.LanesSeenAt = DateTime.UtcNow);

    /// <summary>
    /// «Мои» пловцы плана (L4, «Your lane») — круг <see cref="MySwimmersQuery"/>. Берём только тех,
    /// кто в плане (на дорожке или в Unassigned): «Not today» участник не видит.
    /// </summary>
    private async Task<List<LanePlanMySwimmerDto>> LoadMySwimmersAsync(int hubGroupId, int userId, IReadOnlySet<int> inPlan)
    {
        if (inPlan.Count == 0) return [];

        return (await MySwimmersQuery.LoadAsync(_db, hubGroupId, userId))
            .Where(x => inPlan.Contains(x.SwimmerId))
            .Select(x => new LanePlanMySwimmerDto { SwimmerId = x.SwimmerId, Kind = x.Kind })
            .ToList();
    }

    public async Task<HubGroupMemberSaveResult> SaveAsync(int hubGroupId, LanePlanKey key, LanePlanInputDto input, int userId)
    {
        if (!key.IsSession) return HubGroupMemberSaveResult.Fail(LanePlanRules.ReadOnlyDayPlanMessage);
        var (date, start) = (key.Date, key.Start!);
        var (normalized, error) = LanePlanRules.Normalize(input);
        if (normalized == null) return HubGroupMemberSaveResult.Fail(error!);

        var levelError = await CheckLevelsAsync(hubGroupId, normalized.Lanes);
        if (levelError != null) return HubGroupMemberSaveResult.Fail(levelError);

        return await GroupAdvisoryLock.InGroupTransactionAsync(_db, LanePlansLockClass, hubGroupId, async () =>
        {
            var plan = await _db.LanePlans
                .Include(p => p.Lanes)
                .Include(p => p.Swimmers)
                .AsSplitQuery()
                .FirstOrDefaultAsync(p => p.HubGroupId == hubGroupId && p.Date == date && p.Start == start);

            // Новый план — только у существующего занятия (CF5, решение 1): плана на день без
            // тренировки нет. Отменённое занятие — тоже занятие (план к нему не запрещаем).
            if (plan == null && await TrainingOccurrenceQuery.FindAsync(_db, hubGroupId, date, start) == null)
                return HubGroupMemberSaveResult.Fail("There is no such training. Reload and try again.");

            // Пловец — из видимого состава или уже стоял в этом плане (ушёл из группы, снимок держит).
            var allowed = (await _db.HubGroupMembers
                    .Where(m => m.HubGroupId == hubGroupId && !m.IsExcluded)
                    .Select(m => m.SwimmerId)
                    .ToListAsync())
                .ToHashSet();
            if (plan != null) allowed.UnionWith(plan.Swimmers.Select(s => s.SwimmerId));
            if (normalized.Swimmers.Any(s => !allowed.Contains(s.SwimmerId)))
                return HubGroupMemberSaveResult.Fail("Someone in the plan is not in the group. Reload and try again.");

            var now = DateTime.UtcNow;
            if (plan == null)
            {
                plan = new LanePlan
                {
                    HubGroupId = hubGroupId, Date = date, Start = start, Status = LanePlanStatus.Draft,
                    CreatedByUserId = userId, CreatedAt = now,
                };
                _db.LanePlans.Add(plan);
            }

            plan.LaneCount = normalized.LaneCount;
            plan.MaxPerLane = normalized.MaxPerLane;
            plan.ReservedLanes = normalized.ReservedLanes;
            plan.Note = normalized.Note;
            plan.UpdatedAt = now;

            // Правка на месте, а не «удалить всё и вставить»: у строк составные ключи, и удалённая
            // с тем же ключом, что новая, сбивала бы трекер EF.
            var lanes = plan.Lanes.ToDictionary(l => l.LaneNo);
            foreach (var extra in lanes.Values.Where(l => l.LaneNo > normalized.LaneCount).ToList())
                plan.Lanes.Remove(extra);
            foreach (var n in normalized.Lanes)
            {
                if (!lanes.TryGetValue(n.LaneNo, out var lane))
                {
                    lane = new LanePlanLane { LaneNo = n.LaneNo };
                    plan.Lanes.Add(lane);
                }
                lane.LevelId = n.LevelId;
                lane.Workout = n.Workout;
            }

            var swimmers = plan.Swimmers.ToDictionary(s => s.SwimmerId);
            // Места до правки — для ленты «Since publishing» (CF8): у опубликованного плана каждый
            // перенос тренера — строка (частые переносы одного человека склеиваются).
            var placeBefore = swimmers.Values.ToDictionary(s => s.SwimmerId, s => LanePlanEventRules.Place(true, s.LaneNo));
            // Клетки сетки заплывов до правки — чтобы узнать, кого тренер поставил в клетку этим сохранением.
            var cellBefore = swimmers.Values.ToDictionary(s => s.SwimmerId, s => (s.LaneNo, s.HeatNo));
            var keep = normalized.Swimmers.Select(s => s.SwimmerId).ToHashSet();
            foreach (var gone in swimmers.Values.Where(s => !keep.Contains(s.SwimmerId)).ToList())
                plan.Swimmers.Remove(gone);
            foreach (var n in normalized.Swimmers)
            {
                if (!swimmers.TryGetValue(n.SwimmerId, out var row))
                {
                    row = new LanePlanSwimmer { SwimmerId = n.SwimmerId };
                    plan.Swimmers.Add(row);
                }
                else if (plan.Status == LanePlanStatus.Published)
                    RecordMove(row, n.LaneNo, now);
                // Заплыв: запрос о заплывах знает — как прислан (явный null снимает). Не знает (редактор,
                // открытый до выкладки этапа 3, поля heat_no не шлёт) — сохранённый заплыв остаётся, пока
                // пловец на той же дорожке; сменил дорожку или ушёл с неё — клетки у него больше нет.
                row.HeatNo = normalized.HeatsSent ? n.HeatNo
                    : n.LaneNo != null && row.LaneNo == n.LaneNo ? row.HeatNo
                    : null;
                row.LaneNo = n.LaneNo;
                row.OrderNo = n.OrderNo;
                row.Pinned = n.Pinned;
            }

            // Тренер руками (закрепив) поставил в клетку отказавшегося от заплывов — он плывёт: отказ
            // снимается, иначе «Auto-fill» и метка «no race» продолжали бы считать его отказавшимся.
            // Только НОВАЯ клетка и только закреплённая: раскладка «Auto-fill» отказавшихся не ставит,
            // а пересохранение прежней расстановки чужой отказ отменять не должно.
            var placed = plan.Swimmers
                .Where(s => s.HeatNo != null && s.Pinned
                            && (!cellBefore.TryGetValue(s.SwimmerId, out var was) || was != (s.LaneNo, s.HeatNo)))
                .Select(s => s.SwimmerId)
                .ToHashSet();
            if (placed.Count > 0) await ClearRaceOptOutsAsync(hubGroupId, key, placed);

            if (plan.Status == LanePlanStatus.Published)
            {
                var placeAfter = normalized.Swimmers.ToDictionary(n => n.SwimmerId, n => LanePlanEventRules.Place(true, n.LaneNo));
                var moved = new LanePlanEventLog.Source(LanePlanEventKind.Moved, userId);
                foreach (var swimmerId in placeBefore.Keys.Union(placeAfter.Keys))
                    await LanePlanEventLog.RecordAsync(_db, plan, swimmerId,
                        placeBefore.GetValueOrDefault(swimmerId), placeAfter.GetValueOrDefault(swimmerId), moved, now);
            }

            await _db.SaveChangesAsync();
            return HubGroupMemberSaveResult.Ok();
        });
    }

    public async Task<(bool Found, string? Error)> SaveWorkoutAsync(int hubGroupId, LanePlanKey key, WorkoutDto? workout)
    {
        var (normalized, error) = WorkoutRules.Normalize(workout);
        if (error != null) return (true, error);

        if (normalized != null)
        {
            var used = WorkoutRules.LevelIdsUsed(normalized);
            if (used.Count > 0)
            {
                var own = await _db.HubGroupLevels.AsNoTracking()
                    .Where(l => l.HubGroupId == hubGroupId && used.Contains(l.Id))
                    .CountAsync();
                if (own != used.Count) return (true, "A level in the workout is not in this group. Reload and try again.");
            }
        }

        return await GroupAdvisoryLock.InGroupTransactionAsync(_db, LanePlansLockClass, hubGroupId, async () =>
        {
            var plan = await FindWritableAsync(hubGroupId, key);
            if (plan == null) return (false, (string?)null);

            // Пишется только документ: раскладку дорожек сохраняет свой PUT, правки не перетирают друг друга.
            plan.Workout = normalized == null ? null : WorkoutRules.Serialize(normalized);
            plan.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
            return (true, (string?)null);
        });
    }

    /// <summary>
    /// Перенос в опубликованном плане (Т1б): с дорожки на другую дорожку или в Unassigned.
    /// Из Unassigned на дорожку — «поставили», не «перенесли». Вернули туда, откуда переносили, —
    /// переноса для зрителя нет. Правки черновика сюда не попадают (участник их не видел).
    /// </summary>
    private static void RecordMove(LanePlanSwimmer row, int? newLane, DateTime now)
    {
        if (row.LaneNo == newLane) return;
        if (newLane != null && newLane == row.MovedFromLaneNo)
        {
            row.MovedFromLaneNo = null;
            row.MovedAt = null;
            return;
        }
        if (row.LaneNo is not int from) return;
        row.MovedFromLaneNo = from;
        row.MovedAt = now;
    }

    public async Task<(LanePlanAutoLanesDto? Result, string? Error)> AutoLanesAsync(
        int hubGroupId, LanePlanAutoLanesInputDto input)
    {
        if (input.LaneCount is < LanePlanRules.MinLanes or > LanePlanRules.MaxLanes)
            return (null, $"Lanes: from {LanePlanRules.MinLanes} to {LanePlanRules.MaxLanes}.");
        var perLaneError = LanePlanRules.CheckMaxPerLane(input.MaxPerLane);
        if (perLaneError != null) return (null, perLaneError);
        var reservedError = LanePlanRules.CheckReservedLanes(input.ReservedLanes);
        if (reservedError != null) return (null, reservedError);

        var roster = await LoadRosterAsync(hubGroupId);
        var levels = await LoadSwimmerLevelsAsync(hubGroupId);
        var groupLevels = await LoadGroupLevelsAsync(hubGroupId);

        // Кто пришёл: весь состав или названные. Названный не из состава — ушедший, но стоявший
        // в плане: раскладываем и его (в конец порядка), выкидывать молча нельзя.
        var sortKeys = roster.ToDictionary(r => r.SwimmerId, r => r.SortKey);
        var present = input.SwimmerIds == null
            ? await PresentByDefaultAsync(hubGroupId, roster)
            : input.SwimmerIds.Distinct().ToList();
        var swimmers = present.Select(id => ToSwimmer(id, levels, sortKeys)).ToList();

        if (!swimmers.Any(s => s.LevelId != null))
            return (null, "Nobody coming today has a level yet — set levels in Admin → Levels first.");

        // Закреплённые (CF2): последняя запись о пловце побеждает; без дорожки — не закрепление.
        // Границы (пришедший, дорожка в 1..lane_count) проверяет сама раскладка.
        var pinned = new Dictionary<int, int>();
        foreach (var p in input.Pinned ?? [])
            if (p.LaneNo is int no) pinned[p.SwimmerId] = no;

        // Запасные дорожки — параметр плана (решение Влада 14.11.2026). Вид «по дорожкам» без плана
        // (TrainingLaneView) считает сам и запаса не держит.
        var result = LaneAllocation.AutoLanes(
            input.LaneCount, groupLevels, swimmers, input.MaxPerLane, pinned, input.ReservedLanes);
        return (new LanePlanAutoLanesDto
        {
            Lanes = result.Lanes.Select(l => new LanePlanLaneInputDto { LaneNo = l.LaneNo, LevelId = l.LevelId }).ToList(),
            Swimmers = result.Placements.Select(p => new LanePlanSwimmerInputDto
            {
                SwimmerId = p.SwimmerId,
                LaneNo = p.LaneNo,
                Pinned = p.LaneNo is int no && pinned.TryGetValue(p.SwimmerId, out var lane) && lane == no,
            }).ToList(),
        }, null);
    }

    public async Task<(LanePlanAutoHeatsDto? Result, string? Error)> AutoHeatsAsync(
        int hubGroupId, LanePlanKey key, LanePlanAutoHeatsInputDto input)
    {
        var lanes = (input.Lanes ?? []).Distinct().ToList();
        if (lanes.Count == 0) return (null, "The races stream has no lanes yet.");
        if (lanes.Any(no => no is < LanePlanRules.MinLanes or > LanePlanRules.MaxLanes))
            return (null, $"Lanes: from {LanePlanRules.MinLanes} to {LanePlanRules.MaxLanes}.");
        if (input.Heats is < 1 or > WorkoutRules.MaxHeats)
            return (null, $"Heats: from 1 to {WorkoutRules.MaxHeats}.");

        var roster = await LoadRosterAsync(hubGroupId);
        var levels = await LoadSwimmerLevelsAsync(hubGroupId);
        var rankOf = (await LoadGroupLevelsAsync(hubGroupId)).ToDictionary(l => l.LevelId, l => l.Rank);
        var sortKeys = roster.ToDictionary(r => r.SwimmerId, r => r.SortKey);
        var optedOut = await LoadRaceOptOutsAsync(hubGroupId, key);

        // Названный не из состава — ушедший, но стоявший в плане: раскладываем и его (в конец порядка).
        var ids = (input.SwimmerIds ?? []).Distinct().ToList();
        var racers = ids.Where(id => !optedOut.Contains(id)).Select(id =>
        {
            levels.TryGetValue(id, out var level);
            return new HeatAllocation.Racer(
                id,
                level != null && rankOf.TryGetValue(level.LevelId, out var rank) ? rank : null,
                level?.SubLevel,
                sortKeys.TryGetValue(id, out var sortKey) ? sortKey : int.MaxValue);
        });

        var result = HeatAllocation.Fill(lanes, input.Heats, racers,
            (input.Pinned ?? []).Select(p => new HeatAllocation.Cell(p.SwimmerId, p.LaneNo, p.HeatNo)));
        return (new LanePlanAutoHeatsDto
        {
            Cells = result.Cells
                .Select(c => new LanePlanHeatCellDto { SwimmerId = c.SwimmerId, LaneNo = c.LaneNo, HeatNo = c.HeatNo })
                .ToList(),
            LeftOut = result.LeftOut.ToList(),
            OptedOut = ids.Where(optedOut.Contains).ToList(),
        }, null);
    }

    /// <summary>
    /// Кто отказался от заплывов занятия («Not racing», этап 3 потоков) — пловцами состава: флаг ответа
    /// аккаунта относится к его пловцу (тот же резолвер, что у вида по дорожкам), ответа за пловца — к нему.
    /// </summary>
    private async Task<HashSet<int>> LoadRaceOptOutsAsync(int hubGroupId, LanePlanKey key) =>
        (await LoadRaceOptOutRowsAsync(hubGroupId, key, tracking: false)).Select(x => x.SwimmerId).ToHashSet();

    /// <summary>Снять отказ от заплывов у пловцов <paramref name="swimmerIds"/>; сохраняет вызывающий.</summary>
    private async Task ClearRaceOptOutsAsync(int hubGroupId, LanePlanKey key, IReadOnlySet<int> swimmerIds)
    {
        foreach (var (row, swimmerId) in await LoadRaceOptOutRowsAsync(hubGroupId, key, tracking: true))
            if (swimmerIds.Contains(swimmerId))
            {
                row.RaceOptOut = false;
                row.UpdatedAt = DateTime.UtcNow;
            }
    }

    /// <summary>Строки ответов занятия с отказом от заплывов и пловец состава, к которому отказ относится.</summary>
    private async Task<List<(HubGroupTrainingRsvp Row, int SwimmerId)>> LoadRaceOptOutRowsAsync(
        int hubGroupId, LanePlanKey key, bool tracking)
    {
        var (date, start) = (key.Date, key.Start);
        IQueryable<HubGroupTrainingRsvp> query = tracking ? _db.HubGroupTrainingRsvps : _db.HubGroupTrainingRsvps.AsNoTracking();
        var rows = await query
            .Where(r => r.HubGroupId == hubGroupId && r.SessionDate == date && r.SessionStart == start && r.RaceOptOut)
            .ToListAsync();
        if (rows.Count == 0) return [];

        var userIds = rows.Where(r => r.UserId != null).Select(r => r.UserId!.Value).Distinct().ToList();
        var swimmerOf = await HubGroupPersonResolver.ResolveAsync(_db, hubGroupId, userIds);
        return rows
            .Select(r => (Row: r, SwimmerId: r.SwimmerId ?? (r.UserId is int uid ? swimmerOf[uid] : null)))
            .Where(x => x.SwimmerId != null)
            .Select(x => (x.Row, x.SwimmerId!.Value))
            .ToList();
    }

    public async Task<LanePlanPublishCheckDto?> GetPublishCheckAsync(int hubGroupId, LanePlanKey key)
    {
        var plan = await FindWritableAsync(hubGroupId, key, withSwimmers: true, tracking: false);
        return plan == null ? null : new LanePlanPublishCheckDto { Blockers = await LoadBlockersAsync(plan) };
    }

    /// <summary>
    /// Решение 10: идущий («Going» на занятие плана) пловец видимого состава без уровня,
    /// который не стоит на дорожке плана (Unassigned, «Not today» или дорожка сверх числа дорожек).
    /// Порядок — как в составе.
    /// </summary>
    private async Task<List<LanePlanBlockerDto>> LoadBlockersAsync(LanePlan plan)
    {
        var going = (await LoadAnswersBySwimmerAsync(plan.HubGroupId, new LanePlanKey(plan.Date, plan.Start))).BySwimmer
            .Where(g => g.Value.Contains(TrainingRsvpAnswer.Yes))
            .Select(g => g.Key)
            .ToHashSet();
        if (going.Count == 0) return [];

        var onLane = plan.Swimmers
            .Where(s => s.LaneNo is int no && no <= plan.LaneCount)
            .Select(s => s.SwimmerId)
            .ToHashSet();
        var levels = await LoadSwimmerLevelsAsync(plan.HubGroupId);
        return (await LoadRosterAsync(plan.HubGroupId))
            .Where(r => going.Contains(r.SwimmerId) && !levels.ContainsKey(r.SwimmerId) && !onLane.Contains(r.SwimmerId))
            .Select(r => new LanePlanBlockerDto { SwimmerId = r.SwimmerId, Name = r.Name, NameEn = r.NameEn })
            .ToList();
    }

    public async Task<LaneChangeDto?> PlaceAsync(int hubGroupId, LanePlanKey key, int swimmerId, int actorUserId) =>
        !key.IsSession ? null
            : await LanePlanPlacementStore.ApplyAsync(_db, hubGroupId, key, swimmerId, LanePlanPlacementStore.Intent.Going,
                new LanePlanEventLog.Source(LanePlanEventKind.Moved, actorUserId));

    public async Task<LanePlanPublishResult> PublishAsync(int hubGroupId, LanePlanKey key, int actorUserId)
    {
        var plan = await FindWritableAsync(hubGroupId, key, withSwimmers: true);
        if (plan == null) return new LanePlanPublishResult(false, null, false);
        if (plan.Status == LanePlanStatus.Published) return new LanePlanPublishResult(true, null, false);

        var blockers = await LoadBlockersAsync(plan);
        if (blockers.Count > 0)
            return new LanePlanPublishResult(true, LanePlanRules.PublishBlockedMessage(
                blockers.Select(b => string.IsNullOrWhiteSpace(b.Name) ? b.NameEn : b.Name).ToList()), false);

        await ChangeStatusAsync(plan, LanePlanStatus.Published, actorUserId);
        return new LanePlanPublishResult(true, null, true);
    }

    public async Task<bool> SetStatusAsync(int hubGroupId, LanePlanKey key, string status, int? actorUserId = null)
    {
        var plan = await FindWritableAsync(hubGroupId, key, withSwimmers: true);
        if (plan == null) return false;
        if (plan.Status == status) return true;

        await ChangeStatusAsync(plan, status, actorUserId);
        return true;
    }

    /// <summary>
    /// Сменить статус. Лента «Since publishing» (CF8): публикация начинает её заново («опубликован,
    /// N на дорожках»), возврат в черновик стирает — участникам больше ничего не сообщено.
    /// </summary>
    private async Task ChangeStatusAsync(LanePlan plan, string status, int? actorUserId)
    {
        var now = DateTime.UtcNow;
        plan.Status = status;
        plan.UpdatedAt = now;
        if (status == LanePlanStatus.Published) await LanePlanEventLog.StartAsync(_db, plan, actorUserId, now);
        else await LanePlanEventLog.ClearAsync(_db, plan.Id);
        await _db.SaveChangesAsync();
    }

    public async Task<List<LanePlanEventDto>?> GetEventsAsync(int hubGroupId, LanePlanKey key, int viewerUserId)
    {
        var plan = await FindWritableAsync(hubGroupId, key, tracking: false);
        if (plan == null) return null;

        var rows = await _db.LanePlanEvents.AsNoTracking()
            .Where(e => e.PlanId == plan.Id)
            .OrderByDescending(e => e.At).ThenByDescending(e => e.Id)
            .Select(e => new
            {
                e.Id, e.At, e.Kind, e.SwimmerId, e.FromLane, e.ToLane, e.OnLanes, e.ActorUserId, e.ByCoach,
                Name = e.Swimmer == null ? null : (e.Swimmer.LastName + " " + e.Swimmer.FirstName).Trim(),
                NameEn = e.Swimmer == null ? null : (e.Swimmer.LastNameEn + " " + e.Swimmer.FirstNameEn).Trim(),
                ActorName = e.Actor == null ? null : e.Actor.DisplayName,
            })
            .ToListAsync();

        return rows.Select(e => new LanePlanEventDto
        {
            Id = e.Id,
            At = DateTime.SpecifyKind(e.At, DateTimeKind.Utc),
            Kind = e.Kind,
            SwimmerId = e.SwimmerId,
            Name = e.Name ?? "",
            NameEn = e.NameEn ?? "",
            FromLane = e.FromLane,
            ToLane = e.ToLane,
            OnLanes = e.OnLanes,
            ByCoach = e.ByCoach,
            ActorName = e.ActorName,
            ByMe = e.ActorUserId == viewerUserId,
        }).ToList();
    }

    public async Task<bool> DeleteAsync(int hubGroupId, LanePlanKey key)
    {
        if (!key.IsSession) return false;
        var (date, start) = (key.Date, key.Start);
        var plan = await _db.LanePlans
            .Include(p => p.Lanes)
            .Include(p => p.Swimmers)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.HubGroupId == hubGroupId && p.Date == date && p.Start == start);
        if (plan == null) return false;

        _db.LanePlans.Remove(plan);
        await _db.SaveChangesAsync();
        return true;
    }

    /// <summary>Ключ занятия плана для ответа API; план дня без занятия (архив) — null.</summary>
    private static string? SessionIdOf(DateOnly date, string? start) =>
        start == null ? null : TrainingRsvpRules.SessionKey(date, start);

    /// <summary>
    /// План ЗАНЯТИЯ для записи (статус, workout, публикация, проверка публикации); по голой дате —
    /// null: план дня без занятия правке не подлежит (CF5).
    /// </summary>
    private async Task<LanePlan?> FindWritableAsync(
        int hubGroupId, LanePlanKey key, bool withSwimmers = false, bool tracking = true)
    {
        if (!key.IsSession) return null;
        var (date, start) = (key.Date, key.Start);
        IQueryable<LanePlan> query = tracking ? _db.LanePlans : _db.LanePlans.AsNoTracking();
        if (withSwimmers) query = query.Include(p => p.Swimmers);
        return await query.FirstOrDefaultAsync(p => p.HubGroupId == hubGroupId && p.Date == date && p.Start == start);
    }

    /// <summary>
    /// «Кто пришёл», когда редактор не назвал: весь видимый состав, кроме тех, кто сегодня на
    /// перерыве (Ш3.1). Названных руками не фильтруем — тренер решил сам.
    /// </summary>
    private async Task<List<int>> PresentByDefaultAsync(int hubGroupId, List<RosterRow> roster)
    {
        var today = DateOnly.FromDateTime(IsraelTime.ToLocal(DateTime.UtcNow));
        var onBreak = await HubGroupBreakQuery.LoadAsync(_db, hubGroupId, today);
        return roster.Select(r => r.SwimmerId).Where(id => !onBreak.SwimmerIds.Contains(id)).ToList();
    }

    /// <summary>Видимый состав в порядке группы: SortOrder, затем имя (скрытых клубных нет).</summary>
    private async Task<List<RosterRow>> LoadRosterAsync(int hubGroupId)
    {
        var rows = await _db.HubGroupMembers.AsNoTracking()
            .Where(m => m.HubGroupId == hubGroupId && !m.IsExcluded)
            .OrderBy(m => m.SortOrder).ThenBy(m => m.Swimmer!.LastName).ThenBy(m => m.Swimmer!.FirstName)
            .ThenBy(m => m.SwimmerId)
            .Select(m => new
            {
                m.SwimmerId,
                Name = (m.Swimmer!.LastName + " " + m.Swimmer.FirstName).Trim(),
                NameEn = (m.Swimmer.LastNameEn + " " + m.Swimmer.FirstNameEn).Trim(),
                m.Swimmer.BirthYear,
            })
            .ToListAsync();

        return rows.Select((r, i) => new RosterRow(r.SwimmerId, r.Name, r.NameEn, r.BirthYear, i)).ToList();
    }

    /// <summary>Уровень и подуровень пловца в группе.</summary>
    private sealed record SwimmerLevel(int LevelId, int? SubLevel);

    private Task<Dictionary<int, SwimmerLevel>> LoadSwimmerLevelsAsync(int hubGroupId) =>
        _db.HubGroupSwimmerLevels.AsNoTracking()
            .Where(l => l.HubGroupId == hubGroupId)
            .ToDictionaryAsync(l => l.SwimmerId, l => new SwimmerLevel(l.LevelId, l.SubLevel));

    private Task<List<LaneAllocation.Level>> LoadGroupLevelsAsync(int hubGroupId) =>
        _db.HubGroupLevels.AsNoTracking()
            .Where(l => l.HubGroupId == hubGroupId)
            .Select(l => new LaneAllocation.Level(l.Id, l.Rank, l.SubLevels))
            .ToListAsync();

    /// <summary>Пришедший для раскладки: уровень, подуровень, место в порядке состава (не из состава — в конец).</summary>
    private static LaneDistribution.Swimmer ToSwimmer(
        int swimmerId, Dictionary<int, SwimmerLevel> levels, Dictionary<int, int> sortKeys)
    {
        levels.TryGetValue(swimmerId, out var level);
        return new LaneDistribution.Swimmer(
            swimmerId, level?.LevelId, sortKeys.TryGetValue(swimmerId, out var key) ? key : int.MaxValue, level?.SubLevel);
    }

    /// <summary>Уровни дорожек — только этой группы (FK на уровень простой, группу он не держит).</summary>
    private async Task<string?> CheckLevelsAsync(int hubGroupId, IEnumerable<LanePlanRules.NormalizedLane> lanes)
    {
        var ids = lanes.Where(l => l.LevelId != null).Select(l => l.LevelId!.Value).Distinct().ToList();
        if (ids.Count == 0) return null;

        var found = await _db.HubGroupLevels.CountAsync(l => l.HubGroupId == hubGroupId && ids.Contains(l.Id));
        return found == ids.Count ? null : "Levels were changed elsewhere. Reload and try again.";
    }
}
