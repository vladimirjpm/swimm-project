using Swimm.Application.Dtos;
using Swimm.Domain;

namespace Swimm.Application.Mapping;

/// <summary>
/// Вид по дорожкам на занятие (docs/plans/entity-hero-roles-plan.md §5, Ш3.2) — чистая функция,
/// без БД, детерминирована. Кто пришёл и кем он стоит (пловцом или аккаунтом) решает вызывающий
/// (резолвер «кто на дорожке»), здесь — только раскладка.
///
/// Источник дорожек по порядку (решение Влада 28.09.2026):
/// <list type="number">
/// <item>опубликованный план тренера на дату — как есть;</item>
/// <item>плана нет — раскладка на лету <see cref="LaneAllocation.AutoLanes"/> по уровням на
/// «Usual lanes» (иначе число дорожек последнего плана); соседние уровни сливаются при нехватке;</item>
/// <item>уровней нет — те же дорожки, люди подряд идущими кусками в порядке состава;</item>
/// <item>число дорожек неизвестно — одна общая «вода».</item>
/// </list>
/// Режим группы off — вида нет; plan — только план.
/// </summary>
public static class TrainingLaneView
{
    public const string SourcePlan = "plan";
    public const string SourceAuto = "auto";
    public const string SourceWater = "water";

    /// <summary>
    /// Человек в бассейне (ответил «иду» или «не уверен»). <paramref name="UserId"/> null — пловец
    /// группы без аккаунта, за которого ответил тренер (Р73). <paramref name="SortKey"/> — место в
    /// порядке состава (аккаунты без пловца — после состава); <paramref name="Claims"/> — сколько
    /// аккаунтов группы называют себя тем же пловцом. <paramref name="FirstName"/> — имя без фамилии
    /// для плашки на дорожке (решение Влада 08.12.2026); null — плашка покажет полное имя.
    /// </summary>
    public sealed record Person(
        int? UserId, int? SwimmerId, string Name, string? Gender, string Answer, string? Note,
        int? LevelId, int SortKey, int Claims, string? FirstName = null);

    /// <summary>
    /// Имя без фамилии: ивритское имя пловца, нет его — ивритская «фамилия» (пловец с одним словом
    /// хранит его в любом из полей), нет иврита — то же по-английски. Ничего — null.
    /// </summary>
    public static string? FirstNameOf(string? first, string? last, string? firstEn, string? lastEn)
    {
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        return Clean(first) ?? Clean(last) ?? Clean(firstEn) ?? Clean(lastEn);
    }

    /// <summary>Имя аккаунта без фамилии: первое слово отображаемого имени («Vladimir Barentsev» → «Vladimir»).</summary>
    public static string? FirstWordOf(string? displayName) =>
        string.IsNullOrWhiteSpace(displayName) ? null : displayName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

    public sealed record LevelInfo(int Id, int Rank, string Name, string? Color);

    public sealed record PlanLane(int LaneNo, int? LevelId, string? Workout);

    /// <summary>
    /// Опубликованный план на дату: дорожки и места пловцов (LaneNo null — Unassigned).
    /// <paramref name="Heats"/> — заплыв пловца на его дорожке, как сохранён (потоки занятия, этап 3);
    /// <paramref name="Names"/> — имена пловцов плана для клеток сетки заплывов: в клетке может стоять
    /// и тот, кто на занятие не отвечал (его нет в бассейне ответов).
    /// </summary>
    public sealed record Plan(int LaneCount, IReadOnlyList<PlanLane> Lanes,
        IReadOnlyDictionary<int, (int? LaneNo, int OrderNo)> Places, WorkoutDto? Workout = null,
        IReadOnlyDictionary<int, int>? Heats = null, IReadOnlyDictionary<int, string>? Names = null);

    /// <param name="viewerSwimmerId">
    /// Пловец, которым зритель стоит в группе, — его клетка сетки заплывов подсвечена, даже если он
    /// на занятие не отвечал. null — зритель никем из состава не стоит.
    /// </param>
    public static TrainingLaneViewDto? Build(
        string laneView, Plan? plan, int? usualLanes, int? lastPlanLaneCount,
        IReadOnlyList<LevelInfo> levels, IReadOnlyList<Person> pool, int viewerUserId, bool namesVisible,
        bool workoutOnEveryLane = false, int? viewerSwimmerId = null)
    {
        if (laneView == GroupLaneView.Off) return null;
        if (plan == null && laneView == GroupLaneView.Plan) return null;

        var levelById = levels.ToDictionary(l => l.Id);
        var people = pool.OrderBy(p => p.SortKey).ThenBy(p => p.UserId).ThenBy(p => p.SwimmerId).ToList();

        TrainingLanePersonDto ToDto(Person p)
        {
            var isMe = p.UserId == viewerUserId;
            var shown = namesVisible || isMe;
            return new TrainingLanePersonDto
            {
                UserId = shown ? p.UserId : null,
                SwimmerId = shown ? p.SwimmerId : null,
                Name = shown ? p.Name : null,
                FirstName = shown ? p.FirstName : null,
                Gender = shown && p.Gender is "male" or "female" ? p.Gender : null,
                Answer = p.Answer,
                Note = shown ? p.Note : null,
                IsMe = isMe,
                // «2 claim» — сигнал тренеру; при скрытых именах он выдал бы чужую заявку даже в своём кружке.
                Claims = namesVisible ? p.Claims : 1,
            };
        }

        LanePlanLevelDto? LevelDto(int? levelId) =>
            levelId is int id && levelById.TryGetValue(id, out var l)
                ? new LanePlanLevelDto { Id = l.Id, Rank = l.Rank, Name = l.Name, Color = l.Color }
                : null;

        var dto = new TrainingLaneViewDto { NamesHidden = !namesVisible };

        if (plan != null)
        {
            dto.Source = SourcePlan;
            dto.LaneCount = plan.LaneCount;
            var placed = new Dictionary<int, List<(Person P, int Order)>>();
            foreach (var p in people)
            {
                if (p.SwimmerId is int sid && plan.Places.TryGetValue(sid, out var place)
                    && place.LaneNo is int no && no <= plan.LaneCount)
                {
                    if (!placed.TryGetValue(no, out var list)) placed[no] = list = [];
                    list.Add((p, place.OrderNo));
                }
                else dto.NoLane.Add(ToDto(p));
            }
            dto.Lanes = plan.Lanes
                .Where(l => l.LaneNo <= plan.LaneCount)
                .OrderBy(l => l.LaneNo)
                .Select(l =>
                {
                    var lane = new TrainingLaneDto
                    {
                        LaneNo = l.LaneNo,
                        Level = LevelDto(l.LevelId),
                        Workout = l.Workout,
                        People = placed.TryGetValue(l.LaneNo, out var list)
                            ? list.OrderBy(x => x.Order).ThenBy(x => x.P.SortKey).Select(x => ToDto(x.P)).ToList()
                            : [],
                    };
                    // Workout занятия (CF6): версия уровня — только на своей дорожке зрителя (§5.5).
                    // Управляющему (`workoutOnEveryLane`) — на каждой: режим «View» страницы показывает
                    // ему экран участника любой дорожки, а весь workout он и так видит в редакторе.
                    if (plan.Workout != null && (workoutOnEveryLane || lane.People.Any(p => p.IsMe)))
                    {
                        // Потоки (01.12.2026): версия — по потоку ДОРОЖКИ и её уровню.
                        lane.LevelWorkout = WorkoutRules.ForLevel(plan.Workout, lane.Level?.Id, l.LaneNo);
                        lane.Stream = WorkoutRules.StreamOfLane(plan.Workout, l.LaneNo) is { } stream
                            ? new TrainingLaneStreamDto { Key = stream.Key, Title = stream.Title, Kind = stream.Kind }
                            : null;
                    }
                    return lane;
                })
                .ToList();
            dto.Races = BuildRaces(plan, people, viewerUserId, viewerSwimmerId, namesVisible);
            return dto;
        }

        var laneCount = usualLanes ?? lastPlanLaneCount;
        if (laneCount is not int count || count < LanePlanRules.MinLanes)
        {
            dto.Source = SourceWater;
            dto.LaneCount = 1;
            dto.Lanes = [new TrainingLaneDto { LaneNo = 1, People = people.Select(ToDto).ToList() }];
            return dto;
        }
        count = Math.Min(count, LanePlanRules.MaxLanes);

        dto.Source = SourceAuto;
        dto.LaneCount = count;

        // Уровни в ходу, если хоть у кого-то из пришедших уровень этой группы; тогда без уровня —
        // «No lane» (тренеру видно, кому поставить уровень). Иначе — один общий «уровень»-заглушка:
        // люди подряд идущими кусками по всем дорожкам в порядке состава.
        const int NoLevel = int.MinValue;
        var levelsInUse = people.Any(p => p.LevelId is int id && levelById.ContainsKey(id));
        var allocation = LaneAllocation.AutoLanes(
            count,
            levelsInUse ? levels.Select(l => new LaneAllocation.Level(l.Id, l.Rank)) : [new LaneAllocation.Level(NoLevel, 1)],
            people.Select((p, i) => new LaneDistribution.Swimmer(
                i,
                levelsInUse ? (p.LevelId is int id && levelById.ContainsKey(id) ? id : null) : NoLevel,
                p.SortKey)));

        var laneOfIndex = allocation.Placements.ToDictionary(x => x.SwimmerId, x => x.LaneNo);
        var levelOfLane = allocation.Lanes.ToDictionary(l => l.LaneNo, l => l.LevelId);
        for (var i = 0; i < people.Count; i++)
            if (laneOfIndex.GetValueOrDefault(i) == null) dto.NoLane.Add(ToDto(people[i]));

        dto.Lanes = Enumerable.Range(1, count)
            .Select(no => new TrainingLaneDto
            {
                LaneNo = no,
                Level = LevelDto(levelOfLane.GetValueOrDefault(no) is int id && id != NoLevel ? id : null),
                People = people.Where((_, i) => laneOfIndex.GetValueOrDefault(i) == no).Select(ToDto).ToList(),
            })
            .ToList();
        return dto;
    }

    /// <summary>
    /// Сетки заплывов плана (потоки занятия, этап 3): по потоку вида «заплывы» — занятые клетки
    /// «заплыв × дорожка». Клетки берутся из ПЛАНА (в клетке стоит и тот, кто не отвечал), действует
    /// только заплыв в пределах потока (<see cref="WorkoutRules.EffectiveHeat"/>). Поток без единой
    /// клетки не отдаётся: занятие тогда выглядит как раньше. Имена — по тому же правилу, что в
    /// бассейне: скрыты у группы «Who's coming: coach only», своя клетка видна всегда.
    /// </summary>
    private static List<TrainingRaceDto>? BuildRaces(
        Plan plan, IReadOnlyList<Person> people, int viewerUserId, int? viewerSwimmerId, bool namesVisible)
    {
        if (plan.Heats == null || plan.Heats.Count == 0) return null;

        var bySwimmer = people.Where(p => p.SwimmerId != null)
            .GroupBy(p => p.SwimmerId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var races = new List<TrainingRaceDto>();
        foreach (var stream in WorkoutRules.RaceStreams(plan.Workout))
        {
            var lanes = stream.Lanes.Where(no => no >= 1 && no <= plan.LaneCount).OrderBy(no => no).ToList();
            var cells = new List<TrainingRaceCellDto>();
            foreach (var (swimmerId, place) in plan.Places)
            {
                if (place.LaneNo is not int laneNo || !lanes.Contains(laneNo)) continue;
                if (WorkoutRules.EffectiveHeat(plan.Workout, laneNo, plan.Heats.GetValueOrDefault(swimmerId)) is not int heat)
                    continue;
                bySwimmer.TryGetValue(swimmerId, out var person);
                var isMe = swimmerId == viewerSwimmerId || (person != null && person.UserId == viewerUserId);
                var shown = namesVisible || isMe;
                cells.Add(new TrainingRaceCellDto
                {
                    HeatNo = heat,
                    LaneNo = laneNo,
                    SwimmerId = shown ? swimmerId : null,
                    Name = !shown ? null : person?.Name ?? plan.Names?.GetValueOrDefault(swimmerId),
                    IsMe = isMe,
                });
            }
            if (cells.Count == 0) continue;
            races.Add(new TrainingRaceDto
            {
                Key = stream.Key,
                Title = stream.Title,
                Heats = stream.Heats ?? 0,
                Lanes = lanes,
                Cells = cells.OrderByDescending(c => c.HeatNo).ThenBy(c => c.LaneNo).ToList(),
            });
        }
        return races.Count == 0 ? null : races;
    }
}
