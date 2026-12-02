using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Результаты заплывов занятия (<see cref="IRaceTimesService"/>; потоки занятия, этап 4). Времена
/// ложатся в <c>Sys_TrainingResults</c> сессии времён этого занятия — ту же строку «сессия + пловец +
/// сет + порядок», что у ручной заливки (уникальный индекс <c>UQ_TrainingResults_Repeat</c>). Сессию
/// выбирает <see cref="RaceTimesRules.PickSession"/>; нет — заводит первая запись.
///
/// Времена для показа сам из таблицы НЕ читает — берёт у <see cref="IHubGroupTrainingRepository"/>
/// (И16: показ времён — только там). Здесь — запись строк и «какая сессия у занятия». Запись — под
/// advisory-lock группы: два первых сохранения одного занятия иначе завели бы две сессии.
/// </summary>
public class RaceTimesService : IRaceTimesService
{
    private readonly SwimmDbContext _db;
    private readonly IHubGroupTrainingRepository _trainings;

    public RaceTimesService(SwimmDbContext db, IHubGroupTrainingRepository trainings)
    {
        _db = db;
        _trainings = trainings;
    }

    /// <summary>Первый ключ advisory-блокировки «времена заплывов группы» (второй — id группы).</summary>
    internal const int RaceTimesLockClass = 0x48475254; // "HGRT" — hub group race times

    private static DateOnly Today(DateOnly? todayLocal) =>
        todayLocal ?? DateOnly.FromDateTime(IsraelTime.ToLocal(DateTime.UtcNow));

    private static DateTime ToDbDate(DateOnly date) =>
        DateTime.SpecifyKind(date.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

    public async Task<RaceTimesDto?> GetAsync(int hubGroupId, LanePlanKey key, bool isManager, DateOnly? todayLocal = null)
    {
        // Тот же выбор плана, что у доски (LanePlanService.GetAsync): по голой дате — план дня, иначе
        // первый по времени; участнику — только опубликованный.
        var (date, start, bySession) = (key.Date, key.Start, key.IsSession);
        var plan = await _db.LanePlans.AsNoTracking()
            .Where(p => p.HubGroupId == hubGroupId && p.Date == date && (!bySession || p.Start == start)
                        && (isManager || p.Status == LanePlanStatus.Published))
            .OrderBy(p => p.Start != null).ThenBy(p => p.Start)
            .Select(p => new { p.Date, p.Start, p.LaneCount, p.Workout })
            .FirstOrDefaultAsync();
        if (plan == null) return null;

        var starts = RaceStarts.Of(WorkoutRules.Parse(plan.Workout), plan.LaneCount);
        var session = starts.Count == 0 ? null : await FindSessionAsync(hubGroupId, plan.Date, plan.Start);
        return await BuildAsync(hubGroupId, starts, session?.Id, plan.Date, plan.Start, isManager, Today(todayLocal));
    }

    public async Task<RaceTimesSaveResult> SaveAsync(int hubGroupId, LanePlanKey key, int swimmerId,
        RaceTimesInputDto input, int actorUserId, DateOnly? todayLocal = null)
    {
        if (!key.IsSession) return RaceTimesSaveResult.Fail(400, LanePlanRules.ReadOnlyDayPlanMessage);
        var (date, start) = (key.Date, key.Start!);
        var today = Today(todayLocal);

        var plan = await _db.LanePlans.AsNoTracking()
            .Where(p => p.HubGroupId == hubGroupId && p.Date == date && p.Start == start)
            .Select(p => new
            {
                p.LaneCount, p.Workout,
                LaneNo = p.Swimmers.Where(s => s.SwimmerId == swimmerId).Select(s => s.LaneNo).FirstOrDefault(),
            })
            .FirstOrDefaultAsync();
        if (plan == null) return RaceTimesSaveResult.Fail(404, "This session has no lane plan.");
        if (!RaceTimesRules.CanEnter(date, today)) return RaceTimesSaveResult.Fail(400, RaceTimesRules.FutureMessage);

        var workout = WorkoutRules.Parse(plan.Workout);
        var stream = plan.LaneNo is int laneNo && laneNo <= plan.LaneCount ? WorkoutRules.StreamOfLane(workout, laneNo) : null;
        if (stream?.Kind != WorkoutStreamKind.Race)
            return RaceTimesSaveResult.Fail(400, "This swimmer is not on a races lane. Reload and try again.");

        var allStarts = RaceStarts.Of(workout, plan.LaneCount);
        var starts = allStarts.Where(s => s.Stream == stream.Key).ToDictionary(s => s.No);
        if (starts.Count == 0) return RaceTimesSaveResult.Fail(400, RaceTimesRules.NoStartsMessage);

        var (changes, error) = Read(input, starts);
        if (changes == null) return RaceTimesSaveResult.Fail(400, error!);

        var failure = await GroupAdvisoryLock.InGroupTransactionAsync(_db, RaceTimesLockClass, hubGroupId, async () =>
        {
            var session = await FindSessionAsync(hubGroupId, date, start);
            var sessionId = session?.Id;
            if (sessionId == null)
            {
                // Нечего писать (одни стирания) — сессию ради этого не заводим.
                if (changes.All(c => c.TimeMs == null)) return null;
                var (created, createError) = await CreateSessionAsync(hubGroupId, date, start, allStarts, actorUserId);
                if (created == null) return createError;
                sessionId = created.Id;
            }

            await ApplyAsync(sessionId.Value, swimmerId, changes);
            return null;
        });
        if (failure != null) return RaceTimesSaveResult.Fail(400, failure);

        var fresh = await FindSessionAsync(hubGroupId, date, start);
        return RaceTimesSaveResult.Ok(
            await BuildAsync(hubGroupId, allStarts, fresh?.Id, date, start, isManager: true, today));
    }

    /// <summary>Что сделать со стартом: <see cref="TimeMs"/> null — стереть результат.</summary>
    private sealed record Change(RaceStarts.Start Start, int? TimeMs, string Text, string Style, bool Dive);

    /// <summary>Проверить запрос и привести к списку правок; первая же ошибка — отказ всего запроса.</summary>
    private static (List<Change>? Changes, string? Error) Read(
        RaceTimesInputDto? input, IReadOnlyDictionary<int, RaceStarts.Start> starts)
    {
        var entries = input?.Entries ?? [];
        if (entries.Count == 0) return (null, "Nothing to save.");
        if (entries.Select(e => e.No).Distinct().Count() != entries.Count)
            return (null, "A start is listed twice.");

        var changes = new List<Change>();
        foreach (var entry in entries)
        {
            if (!starts.TryGetValue(entry.No, out var start))
                return (null, $"There is no start {entry.No}. Reload and try again.");

            if (string.IsNullOrWhiteSpace(entry.Time))
            {
                changes.Add(new Change(start, null, "", RaceTimesRules.DefaultStyle, false));
                continue;
            }
            if (!RaceTimeText.TryParse(entry.Time, out var ms, out var text))
                return (null, $"Start {entry.No}: “{entry.Time!.Trim()}” is not a time — type 129 for 1:29 or 32.5 for 0:32.5.");
            if (RaceTimesRules.NormalizeStyle(entry.Style) is not { } style)
                return (null, $"Start {entry.No}: unknown stroke.");
            changes.Add(new Change(start, ms, text, style, RaceTimesRules.Dive(style, entry.Dive)));
        }
        return (changes, null);
    }

    private async Task ApplyAsync(int sessionId, int swimmerId, List<Change> changes)
    {
        var rows = (await _db.TrainingResults
                .Where(r => r.SessionId == sessionId && r.SwimmerId == swimmerId)
                .OrderBy(r => r.Id)
                .ToListAsync())
            .GroupBy(r => (r.SetNo, r.OrderNo))
            .ToDictionary(g => g.Key, g => g.First());

        var names = changes.Where(c => c.TimeMs != null).Select(c => c.Style).Distinct().ToList();
        var styleIds = await _db.Styles.AsNoTracking()
            .Where(s => names.Contains(s.Name))
            .ToDictionaryAsync(s => s.Name, s => s.Id);
        var gender = RaceTimesRules.Gender(await _db.Swimmers.AsNoTracking()
            .Where(s => s.Id == swimmerId).Select(s => s.Gender).FirstOrDefaultAsync());

        foreach (var change in changes)
        {
            rows.TryGetValue((change.Start.SetNo, change.Start.OrderNo), out var row);
            if (change.TimeMs == null)
            {
                if (row != null) _db.TrainingResults.Remove(row);
                continue;
            }
            if (row == null)
            {
                row = new TrainingResult
                {
                    SessionId = sessionId, SwimmerId = swimmerId,
                    SetNo = change.Start.SetNo, OrderNo = change.Start.OrderNo,
                    Intensity = RaceTimesRules.Intensity,
                };
                _db.TrainingResults.Add(row);
            }
            // У строки ручной заливки остальное (интервал, инвентарь, интенсивность) не трогаем.
            row.StyleId = styleIds[change.Style];
            row.Distance = change.Start.Distance.ToString();
            row.Gender = gender;
            row.TimeMillisecond = change.TimeMs;
            row.TimeOriginal = change.Text;
            row.IsDive = change.Dive;
        }
        await _db.SaveChangesAsync();
    }

    /// <summary>Сессия времён занятия (<see cref="RaceTimesRules.PickSession"/>); у плана дня без начала — сессия без начала.</summary>
    private async Task<RaceTimesRules.SessionRef?> FindSessionAsync(int hubGroupId, DateOnly date, string? start)
    {
        var day = ToDbDate(date);
        var sameDay = (await _db.TrainingSessions.AsNoTracking()
                .Where(s => s.HubGroupId == hubGroupId && s.Date == day)
                .Select(s => new { s.Id, s.StartTime, s.ExternalTrainingId })
                .ToListAsync())
            .Select(s => new RaceTimesRules.SessionRef(s.Id, s.StartTime, s.ExternalTrainingId))
            .ToList();
        return RaceTimesRules.PickSession(sameDay, date, start ?? "");
    }

    /// <summary>Завести сессию времён занятия — как ручная заливка: ключ дня, имя — запись стартов, бассейн группы.</summary>
    private async Task<(TrainingSession? Session, string? Error)> CreateSessionAsync(
        int hubGroupId, DateOnly date, string start, IReadOnlyList<RaceStarts.Start> starts, int actorUserId)
    {
        var day = ToDbDate(date);
        if (await _db.TrainingSessions.CountAsync(s => s.HubGroupId == hubGroupId && s.Date == day) >= TrainingSessionRules.MaxPerDay)
            return (null, $"This day already has {TrainingSessionRules.MaxPerDay} trainings — delete an empty one first.");

        var dayId = RaceTimesRules.DayExternalId(date);
        var taken = await _db.TrainingSessions.AsNoTracking()
            .Where(s => s.HubGroupId == hubGroupId && s.ExternalTrainingId.StartsWith(dayId))
            .Select(s => s.ExternalTrainingId)
            .ToListAsync();
        var schedulePool = GroupTrainingSchedule.Parse(await _db.HubGroups.AsNoTracking()
            .Where(g => g.Id == hubGroupId).Select(g => g.TrainingSchedule).FirstOrDefaultAsync()).PoolType?.Trim();

        var session = new TrainingSession
        {
            HubGroupId = hubGroupId,
            ExternalTrainingId = RaceTimesRules.NewExternalId(date, start, taken) ?? TrainingSessionRules.NewExternalId(),
            Name = RaceStarts.Summary(starts),
            Date = day,
            StartTime = start,
            PoolType = schedulePool is { Length: > 0 and <= TrainingSessionRules.PoolTypeMax } ? schedulePool : "",
            Type = TrainingSessionType.Swim,
            CreatedByUserId = actorUserId,
            CreatedAt = DateTime.UtcNow,
        };
        _db.TrainingSessions.Add(session);
        await _db.SaveChangesAsync();
        return (session, null);
    }

    private async Task<RaceTimesDto> BuildAsync(int hubGroupId, IReadOnlyList<RaceStarts.Start> starts, int? sessionId,
        DateOnly date, string? start, bool isManager, DateOnly today)
    {
        var canEnter = RaceTimesRules.CanEnter(date, today);
        var dto = new RaceTimesDto
        {
            Starts = starts.Select(s => new RaceStartDto
            {
                Stream = s.Stream, No = s.No, Distance = s.Distance, SetNo = s.SetNo, OrderNo = s.OrderNo,
            }).ToList(),
            // План дня без занятия (архив, CF5) не правится никем.
            CanEnter = isManager && start != null && canEnter,
            Blocked = isManager && start != null && !canEnter ? RaceTimesRules.FutureMessage : null,
        };
        if (sessionId == null || starts.Count == 0) return dto;

        var places = starts.Select(s => (s.SetNo, s.OrderNo)).ToHashSet();
        dto.Times = (await _trainings.GetRepeatsAsync(hubGroupId, [sessionId.Value]))
            .Where(r => places.Contains((r.SetNo, r.OrderNo)) && (r.TimeMs is > 0 || !string.IsNullOrWhiteSpace(r.Time)))
            .Select(r => new RaceTimeDto
            {
                SwimmerId = r.SwimmerId, SetNo = r.SetNo, OrderNo = r.OrderNo,
                Time = r.Time, TimeMs = r.TimeMs, Style = r.Style, Dive = r.Dive,
            })
            .ToList();
        return dto;
    }
}
