using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Repositories;

/// <summary>
/// Шов страницы спортсмена (<see cref="ISwimmerPageRepository"/>, этап A1).
/// Только I/O: вся арифметика сезона живёт в <see cref="SeasonAggregator"/>.
///
/// Выборка идёт ДВУМЯ запросами по индексам, а не одним с <c>OR</c>: личные заплывы читаются
/// по <c>IX_Results_SwimmerId</c>, эстафетные — по <c>IX_Results_RelayId</c>. Условие
/// <c>SwimmerId = x OR RelayId IN (…)</c> в одном запросе планировщик разворачивает в скан
/// всей таблицы — тот самый класс ошибки, что уже ловили на фильтре по имени стиля.
/// </summary>
public class SwimmerPageRepository : ISwimmerPageRepository
{
    private readonly SwimmReadDbContext _read;
    private readonly ICacheService _cache;

    /// <summary>Совпадает с TTL остальных публичных полезных нагрузок (CachedJsonExtensions).</summary>
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    public SwimmerPageRepository(SwimmReadDbContext read, ICacheService cache)
    {
        _read = read;
        _cache = cache;
    }

    public async Task<IReadOnlyList<SeasonSwimRow>> GetSwimsAsync(int swimmerId)
    {
        if (swimmerId <= 0) return [];

        var key = $"swimmer-swims:{swimmerId}";
        // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц
        // сама (К3, docs/plans/cache-tags-plan.md) — от кого бы её ни позвали.
        return await _cache.GetOrCreateAsync(key, LoadAsync, Ttl);

        async Task<List<SeasonSwimRow>> LoadAsync()
        {
            var personal = await Project(
                _read.Results.AsNoTracking().Where(r => r.SwimmerId == swimmerId && r.RelayId == null));

            // Эстафеты, где пловец значится ногой (docs/relays.md): строка результата привязана
            // к первой ноге, поэтому «свои» эстафеты обычным матчем по SwimmerId не находятся.
            var relayIds = await _read.RelayMembers.AsNoTracking()
                .Where(m => m.SwimmerId == swimmerId)
                .Select(m => m.RelayId)
                .Distinct()
                .ToListAsync();

            // Плюс строка, где он же владелец: у старых импортов RelayMembers может быть пуст.
            var relay = relayIds.Count > 0
                ? await Project(_read.Results.AsNoTracking()
                    .Where(r => r.RelayId != null && relayIds.Contains(r.RelayId.Value)))
                : [];

            var ownRelay = await Project(
                _read.Results.AsNoTracking().Where(r => r.SwimmerId == swimmerId && r.RelayId != null));

            var rows = personal
                .Concat(relay)
                .Concat(ownRelay)
                .GroupBy(r => r.ResultId)
                .Select(g => g.First())
                .OrderBy(r => r.CompetitionDate)
                .ThenBy(r => r.ResultId)
                // SwimmerId у эстафеты в базе — первая нога; для страницы это ВСЕГДА запрошенный
                // пловец, иначе PB-детекция ключевалась бы по чужому id.
                .Select(r => r.SwimmerId == swimmerId ? r : r with { SwimmerId = swimmerId })
                .ToList();

            return rows;
        }
    }

    public async Task<IReadOnlyDictionary<int, string?>> GetStandingKindsAsync(
        IEnumerable<int> competitionIds)
    {
        var ids = competitionIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, string?>();

        var raw = await _read.Competitions.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.IsChampionship, PoolType = (c.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : c.PoolType), c.StandingKindOverride })
            .ToListAsync();

        return raw.ToDictionary(
            c => c.Id,
            c => StandingKinds.Resolve(c.IsChampionship, c.PoolType, c.StandingKindOverride));
    }

    public async Task<SwimmerAgeGroupDto?> GetLadderGroupAsync(IEnumerable<int> competitionIds)
    {
        var ids = competitionIds.Distinct().ToList();
        if (ids.Count == 0) return null;

        var ladder = Category.ReservedKeys;
        var rows = await _read.CategoryCompetitions.AsNoTracking()
            .Where(cc => ids.Contains(cc.CompetitionId))
            .Select(cc => new
            {
                cc.Category.Key,
                cc.Category.Name,
                cc.Category.Badge,
                cc.Category.DisplayOrder,
            })
            .ToListAsync();

        var top = rows
            .Where(c => ladder.Contains(c.Key))
            .GroupBy(c => c.Key)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.First().DisplayOrder)
            .FirstOrDefault();

        if (top is null) return null;

        var category = top.First();
        return new SwimmerAgeGroupDto
        {
            Code = category.Key,
            Label = category.Name,
            Badge = category.Badge,
        };
    }

    public async Task<IReadOnlyList<HeldRecordRow>> GetRecordsHeldAsync(int swimmerId)
    {
        if (swimmerId <= 0) return [];

        var s = await _read.Swimmers.AsNoTracking()
            .Where(x => x.Id == swimmerId)
            .Select(x => new { x.FirstName, x.LastName, x.FirstNameEn, x.LastNameEn })
            .FirstOrDefaultAsync();
        if (s is null) return [];

        // Оба порядка имени и EN-вариант — как в именном пути карьеры: в справочнике рекордов
        // держатель записан строкой и порядок частей не гарантирован.
        var names = new[]
            {
                $"{s.FirstName} {s.LastName}", $"{s.LastName} {s.FirstName}",
                $"{s.FirstNameEn} {s.LastNameEn}", $"{s.LastNameEn} {s.FirstNameEn}",
            }
            .Select(n => n.Trim())
            .Where(n => n.Length > 1)
            .Distinct()
            .ToList();
        if (names.Count == 0) return [];

        var records = await _read.Records.AsNoTracking()
            .Where(r => r.HolderName != null && names.Contains(r.HolderName))
            .Select(r => new
            {
                r.RegionType, r.RegionCode, r.Category, r.AgeKey, r.Gender,
                r.PoolType, r.Style, r.Distance, r.Time, r.RecordDate, r.IsRelayLeadOff, r.TimeMs,
                // Команда и состав — только у эстафеты: слева в карточке команда, а не пловец.
                RelayTeam = (string?)null, RelayHolders = (string?)null,
            })
            .ToListAsync();

        // Эстафетные рекорды (Э5 плана records-relays-plan, решение Влада 22.09.2026): держатель
        // — команда, четыре имени через запятую, и точное совпадение строки их не находит.
        // Имя пловца должно совпасть с ОДНОЙ ЧАСТЬЮ целиком — не подстрокой, иначе «דניאל כהן»
        // собрал бы рекорды всех Даниэлей Коэнов в составе. Эстафетных строк с держателем —
        // сотни, фильтр по частям в памяти.
        var relayRecords = (await _read.Records.AsNoTracking()
                .Where(r => r.HolderName != null && r.HolderName.Contains(",")
                            && (r.Distance.StartsWith("4X") || r.Distance.StartsWith("4x")))
                .Select(r => new
                {
                    r.RegionType, r.RegionCode, r.Category, r.AgeKey, r.Gender,
                    r.PoolType, r.Style, r.Distance, r.Time, r.RecordDate, r.IsRelayLeadOff, r.TimeMs,
                    r.HolderName, r.Club,
                })
                .ToListAsync())
            .Where(r => r.HolderName!.Split(',').Select(p => p.Trim()).Any(names.Contains))
            .Select(r => new
            {
                r.RegionType, r.RegionCode, r.Category, r.AgeKey, r.Gender,
                r.PoolType, r.Style, r.Distance, r.Time, r.RecordDate, r.IsRelayLeadOff, r.TimeMs,
                RelayTeam = r.Club, RelayHolders = r.HolderName,
            });
        records = records.Concat(relayRecords).Distinct().ToList();
        if (records.Count == 0) return [];

        // Первые этапы эстафет пловца с промежуточным: рекорд, совпавший с таким этапом,
        // проплыт на эстафете (RelayLeadOffMatcher). Единицы строк на пловца.
        var leadOffs = await _read.RelayMembers.AsNoTracking()
            .Where(m => m.SwimmerId == swimmerId && m.LegOrder == 1 && m.SplitTime != null)
            .Join(_read.Results.AsNoTracking(), m => m.RelayId, r => r.RelayId,
                (m, r) => new RelayLeadOffLeg(m.SplitTime!, r.CompetitionDate, r.Distance, r.Style.Name, (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType),
                    new RecordMeet(r.CompetitionId, r.Competition.EventId, r.Competition.Name, r.Competition.IsChampionship, r.Id, r.CompetitionDate)))
            .ToListAsync();

        // Личные заплывы пловца с временем любого из его рекордов — кандидаты в «где проплыт
        // рекорд» (RecordMeetMatcher): в справочнике соревнования нет. Индекс (SwimmerId,
        // TimeMillisecond) — единицы строк.
        var recordMs = records.Select(r => r.TimeMs).OfType<int>().Distinct().ToList();
        var swims = recordMs.Count == 0
            ? []
            : await _read.Results.AsNoTracking()
                .Where(x => x.SwimmerId == swimmerId && x.RelayId == null
                            && x.TimeMillisecond != null && recordMs.Contains(x.TimeMillisecond.Value))
                .Select(x => new RecordMeetSwim(x.TimeMillisecond!.Value, x.CompetitionDate, x.Distance, x.Style.Name,
                    (x.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : x.Competition.PoolType),
                    new RecordMeet(x.CompetitionId, x.Competition.EventId, x.Competition.Name, x.Competition.IsChampionship, x.Id, x.CompetitionDate)))
                .ToListAsync();
        // Эстафеты, где пловец в составе (RelayMembers, индекс по SwimmerId), — «где проплыт»
        // эстафетный рекорд его команды (Э5).
        if (recordMs.Count > 0 && records.Any(r => r.Distance.StartsWith("4X", StringComparison.OrdinalIgnoreCase)))
            swims.AddRange(await _read.RelayMembers.AsNoTracking()
                .Where(m => m.SwimmerId == swimmerId)
                .Join(_read.Results.AsNoTracking(), m => m.RelayId, x => x.RelayId, (m, x) => x)
                .Where(x => x.TimeMillisecond != null && recordMs.Contains(x.TimeMillisecond.Value))
                .Select(x => new RecordMeetSwim(x.TimeMillisecond!.Value, x.CompetitionDate, x.Distance, x.Style.Name,
                    (x.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : x.Competition.PoolType),
                    new RecordMeet(x.CompetitionId, x.Competition.EventId, x.Competition.Name, x.Competition.IsChampionship, x.Id, x.CompetitionDate)))
                .ToListAsync());

        // Правая сторона карточки «рекорд против мирового»: мировые рекорды мастерс тех же
        // ступеней, что у найденных рекордов пловца. Ступени мировые и израильские совпадают
        // один в один, поэтому матч точный (AgeKey+Gender+PoolType+Style+Distance) и делается
        // в памяти — десятки строк.
        var ageKeys = records.Select(r => r.AgeKey).Where(k => !string.IsNullOrEmpty(k)).Distinct().ToList();
        var worldRecords = ageKeys.Count == 0
            ? new Dictionary<string, WorldRecordRow>()
            : (await _read.Records.AsNoTracking()
                    .Where(r => r.RegionType == "world" && r.Category == "masters"
                                && ageKeys.Contains(r.AgeKey))
                    .Select(r => new
                    {
                        r.AgeKey, r.Gender, r.PoolType, r.Style, r.Distance,
                        r.Time, r.RecordDate, r.HolderName, r.HolderCountry,
                    })
                    .ToListAsync())
                .GroupBy(r => WorldRecordKey(r.AgeKey, r.Gender, r.PoolType, r.Style, r.Distance))
                .ToDictionary(g => g.Key, g => new WorldRecordRow(
                    g.First().Time, g.First().RecordDate, g.First().HolderName, g.First().HolderCountry));

        // Второй путь — мировые ЮНИОРСКИЕ (WJR-план J2) для возрастных рекордов страны. Матч не
        // точный, а по ПОЛОСЕ: израильский ключ — один возраст, WJR — «14-17»/«15-18»
        // (WorldJuniorBand). Вся ось — ~70 строк, фильтр в памяти.
        var juniorRecords = !records.Any(r => r.RegionType == "country" && r.Category == "age")
            ? []
            : await _read.Records.AsNoTracking()
                .Where(r => r.RegionType == "world" && r.Category == "junior")
                .Select(r => new
                {
                    r.AgeKey, r.Gender, r.PoolType, r.Style, r.Distance,
                    r.Time, r.RecordDate, r.HolderName, r.HolderCountry,
                })
                .ToListAsync();

        // Претензии тянем целиком: таблица штучная (единицы строк), а сузить её запросом
        // нельзя — рекорды пловца разбросаны по регионам, категориям и ступеням.
        var issues = (await _read.RecordIssues.AsNoTracking()
                .Where(i => i.Status == RecordIssueStatuses.Open
                            || i.Status == RecordIssueStatuses.Reported
                            || i.Status == RecordIssueStatuses.Accepted)
                .Select(i => new { i.PoolType, i.Style, i.Distance, i.FlaggedTime, i.Reason })
                .ToListAsync())
            .GroupBy(i => IssueKey(i.PoolType, i.Style, i.Distance, i.FlaggedTime))
            .ToDictionary(g => g.Key, g => g.First().Reason);

        return records
            .OrderBy(r => r.RegionType == "country" ? 0 : 1)   // страна выше клубной/иной ступени
            .ThenBy(r => r.Distance.Length).ThenBy(r => r.Distance)
            .Select(r =>
            {
                issues.TryGetValue(IssueKey(r.PoolType, r.Style, r.Distance, r.Time), out var issue);
                // Ручная пометка админа (протокола у нас нет) или эстафета из базы.
                var leadOff = r.IsRelayLeadOff || leadOffs.Any(l =>
                    RelayLeadOffMatcher.Matches(r.Time, r.RecordDate, r.Distance, r.Style, r.PoolType, l));
                var meet = RecordMeetMatcher.Find(r.Time, r.RecordDate, r.Distance, r.Style, r.PoolType, swims, leadOffs);
                worldRecords.TryGetValue(
                    WorldRecordKey(r.AgeKey, r.Gender, r.PoolType, r.Style, r.Distance), out var world);
                if (world is null && r.RegionType == "country" && r.Category == "age")
                {
                    // Дисциплина — точно (пол, бассейн, стиль, дистанция), возраст — в полосе.
                    var discipline = WorldRecordKey("", r.Gender, r.PoolType, r.Style, r.Distance);
                    var junior = juniorRecords.FirstOrDefault(j =>
                        WorldRecordKey("", j.Gender, j.PoolType, j.Style, j.Distance) == discipline
                        && WorldJuniorBand.Covers(j.AgeKey, r.AgeKey));
                    if (junior is not null)
                        world = new WorldRecordRow(junior.Time, junior.RecordDate, junior.HolderName,
                            junior.HolderCountry, Kind: WorldRecordKinds.Junior, Band: junior.AgeKey);
                }
                if (world is not null)
                {
                    // Претензия ищется по тому же ключу, что у рекорда пловца: реестр мировых
                    // рекордов ошибается так же, и показанное время обязано нести качество (И11).
                    issues.TryGetValue(
                        IssueKey(r.PoolType, r.Style, r.Distance, world.Time), out var worldIssue);
                    world = world with { IssueReason = worldIssue };
                }
                return new HeldRecordRow(
                    r.RegionType, r.RegionCode, r.Category, r.AgeKey, r.Gender,
                    r.PoolType, r.Style, r.Distance, r.Time, r.RecordDate, issue, leadOff, meet, world,
                    r.RelayTeam, r.RelayHolders);
            })
            .ToList();
    }

    public async Task<IReadOnlyDictionary<int, SwimmerClubRef>> GetClubRefsAsync(IEnumerable<int> clubIds)
    {
        var result = new Dictionary<int, SwimmerClubRef>();
        var pending = clubIds.Where(id => id > 0).Distinct().ToList();

        // Приёмники склеенных дочитываются волнами: цепочка «A → B → C» бывает, а петлю
        // (данные с ошибкой) обрывает предел волн. Клубов у пловца единицы — запросов тоже.
        for (var wave = 0; pending.Count > 0 && wave < 8; wave++)
        {
            var batch = pending;
            var loaded = await _read.Clubs.AsNoTracking()
                .Where(c => batch.Contains(c.Id))
                .Select(c => new SwimmerClubRef(c.Id, c.Name, c.NameEn, c.IsPseudo, c.MergedIntoId))
                .ToListAsync();

            foreach (var club in loaded) result[club.Id] = club;

            pending = loaded
                .Where(c => c.MergedIntoId is int target && !result.ContainsKey(target))
                .Select(c => c.MergedIntoId!.Value)
                .Distinct()
                .ToList();
        }

        // Прежние названия (ClubNames, Н8) — у живых клубов: «then: …» в окне истории.
        var liveIds = result.Values.Where(c => c.MergedIntoId is null).Select(c => c.Id).ToList();
        if (liveIds.Count > 0)
        {
            var names = (await _read.ClubNames.AsNoTracking()
                    .Where(n => liveIds.Contains(n.ClubId))
                    .Select(n => new { n.ClubId, Row = new ClubFormerNameRow(n.Id, n.Name, n.NameEn, n.UsedFrom, n.UsedTo, n.Kind) })
                    .ToListAsync())
                .GroupBy(n => n.ClubId)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<ClubFormerNameRow>)g.Select(x => x.Row).ToList());
            foreach (var (clubId, rows) in names)
                result[clubId] = result[clubId] with { FormerNames = rows };
        }

        return result;
    }

    public async Task<IReadOnlyDictionary<string, int>> GetClubBestMsAsync(int clubId, int age)
    {
        if (clubId <= 0 || age <= 0) return new Dictionary<string, int>();

        // Ступень, а не голый возраст: с 18 лет все взрослые — одна ступень (Р84), и клубная
        // дельта взрослого меряется лучшим взрослым клуба — как и дельта страны (открытый рекорд).
        var step = SeasonMath.PeerStepAge(age);
        var adult = step == SeasonMath.AdultPeerAge;

        // Ступень В КЛЮЧЕ кэша: выборка разная для каждой ступени, и общий ключ отдавал бы
        // девятилетке минимум семнадцатилетних.
        var key = $"club-best-ms:{clubId}:age{step}";
        // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц
        // сама (К3, docs/plans/cache-tags-plan.md) — от кого бы её ни позвали.
        return await _cache.GetOrCreateAsync(key, LoadAsync, Ttl);

        async Task<Dictionary<string, int>> LoadAsync()
        {
            // Группировка в SQL: у крупного клуба полторы тысячи строк, тянуть их ради минимума
            // незачем. Отбор строк — те же правила, что у SeasonAggregator.IsCountable, плюс возраст.
            //
            // Возраст считается ПО СЕЗОНУ ЗАПЛЫВА, а не по календарному году — то же правило,
            // что в SeasonMath.AgeInSeason, развёрнутое выражением: хелпер — обычный C#-метод,
            // и EF его в SQL не переведёт. Формула обязана остаться тождественной хелперу: разойдутся —
            // дельта клуба и дельта страны начнут мерять разные ступени (сторож — в Swimm.Tests).
            var grouped = await _read.Results.AsNoTracking()
                .Where(r => r.ClubId == clubId
                            && r.RelayId == null
                            && !r.TimeFail
                            && r.SuspectReason == null
                            && r.TimeMillisecond > 0
                            && r.Swimmer.BirthYear > 0
                            && (adult
                                ? (r.CompetitionDate.Month >= SeasonMath.SeasonStartMonth
                                        ? r.CompetitionDate.Year
                                        : r.CompetitionDate.Year - 1)
                                    + 1 - r.Swimmer.BirthYear >= SeasonMath.AdultPeerAge
                                : (r.CompetitionDate.Month >= SeasonMath.SeasonStartMonth
                                        ? r.CompetitionDate.Year
                                        : r.CompetitionDate.Year - 1)
                                    + 1 - r.Swimmer.BirthYear == step))
                .GroupBy(r => new { r.StyleId, r.Distance, PoolType = (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType), r.Gender })
                .Select(g => new
                {
                    g.Key.StyleId,
                    g.Key.Distance,
                    g.Key.PoolType,
                    g.Key.Gender,
                    Ms = g.Min(x => x.TimeMillisecond),
                })
                .ToListAsync();

            var best = grouped
                .Where(g => g.Ms is > 0)
                .ToDictionary(
                    g => SeasonAggregator.DisciplineKey(g.StyleId, g.Distance, g.PoolType, g.Gender),
                    g => g.Ms!.Value);

            return best;
        }
    }

    public async Task<IReadOnlyList<SwimmerSearchHitDto>> SearchSwimmersAsync(string query, int limit)
    {
        var q = (query ?? string.Empty).Trim();
        // Один символ находит пол-базы: выдача бесполезна, а ILIKE «%x%» идёт сканом.
        if (q.Length < 2) return [];

        // Слова запроса ищутся КАЖДОЕ в любом из четырёх полей имени: «כהן דניאל» и
        // «Daniel Cohen» должны находить одного и того же пловца независимо от порядка.
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [];

        var take = Math.Clamp(limit, 1, 30);
        var key = $"swimmer-search:{take}:{string.Join('', words).ToLowerInvariant()}";
        // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц
        // сама (К3, docs/plans/cache-tags-plan.md) — от кого бы её ни позвали.
        return await _cache.GetOrCreateAsync(key, LoadAsync, Ttl);

        async Task<List<SwimmerSearchHitDto>> LoadAsync()
        {
            // Пловцы группы (Р71) в публичном поиске не находятся.
            var swimmers = _read.Swimmers.AsNoTracking().Where(s => s.PrivateHubGroupId == null);
            foreach (var word in words)
            {
                var pattern = $"%{word}%";
                swimmers = swimmers.Where(s =>
                    EF.Functions.ILike(s.LastName, pattern)
                    || EF.Functions.ILike(s.FirstName, pattern)
                    || EF.Functions.ILike(s.LastNameEn, pattern)
                    || EF.Functions.ILike(s.FirstNameEn, pattern));
            }

            var rows = await swimmers
                // Составные «пловцы» из ног эстафет (имя списком через запятую) — не люди:
                // страницы у них нет, и сравнивать с ними нечего. Тот же отсев, что в поиске
                // участников группы (HubGroupAdminService.SearchSwimmersAsync).
                .Where(s => !EF.Functions.ILike(s.LastName, "%,%") && !EF.Functions.ILike(s.FirstName, "%,%"))
                .OrderBy(s => s.LastName).ThenBy(s => s.FirstName)
                .Take(take)
                .Select(s => new
                {
                    s.Id,
                    s.FirstName,
                    s.LastName,
                    s.FirstNameEn,
                    s.LastNameEn,
                    s.BirthYear,
                    s.Gender,
                    ClubName = s.Club != null ? s.Club.Name : null,
                })
                .ToListAsync();

            var hits = rows.Select(s =>
            {
                // Имя на витрине ивритское, английское — только фоллбеком (правило проекта).
                var he = $"{s.FirstName} {s.LastName}".Trim();
                var en = $"{s.FirstNameEn} {s.LastNameEn}".Trim();
                return new SwimmerSearchHitDto
                {
                    Id = s.Id,
                    Name = he.Length > 0 ? he : en,
                    BirthYear = s.BirthYear,
                    Gender = s.Gender,
                    ClubName = s.ClubName,
                };
            }).ToList();

            return hits;
        }
    }

    public async Task<IReadOnlyList<PeerSeasonBest>> GetAgeCohortSeasonBestsAsync(
        int seasonStartYear, int birthYear)
    {
        if (SeasonMath.AgeInSeason(seasonStartYear, birthYear) is not int age) return [];

        // С 18 лет когорта — все взрослые разом, а не один год рождения (Р84): после
        // Juniors немастерские старты — одна категория Adults. Граница в годах рождения:
        // «18 и старше» = родился не позже seasonStartYear + 1 − 18.
        var adult = SeasonMath.PeerStepAge(age) == SeasonMath.AdultPeerAge;
        var birthYearMax = adult ? seasonStartYear + 1 - SeasonMath.AdultPeerAge : birthYear;
        var birthYearMin = adult ? 1 : birthYear;

        // Ключ КОГОРТЫ, а не пловца: у 326 сверстников 2017 года одна и та же выборка,
        // и считать её 326 раз незачем. У взрослых когорта одна на сезон.
        var key = adult
            ? $"age-cohort-season-bests:{seasonStartYear}:adult"
            : $"age-cohort-season-bests:{seasonStartYear}:{birthYear}";
        // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц
        // сама (К3, docs/plans/cache-tags-plan.md) — от кого бы её ни позвали.
        return await _cache.GetOrCreateAsync(key, LoadAsync, Ttl);

        async Task<List<PeerSeasonBest>> LoadAsync()
        {
            var (start, endExclusive) = SeasonMath.RangeOf(seasonStartYear);

            // Группировка в SQL: наружу выходит «лучшее сверстника в дисциплине», а не все его
            // заплывы (замер на живой базе: 81k строк → 2.3k групп, 16 мс). Отбор строк — те же
            // правила, что у SeasonAggregator.IsCountable.
            //
            // Мастерские старты сюда НЕ входят: у них свой круг — группа протокола, и он
            // приходит отдельно (GetMastersSeasonBestsAsync). Иначе место «среди ровесников»
            // считалось бы по выборке, которой нет ни в одном срезе /season-best, и ссылка
            // со строки открывала пустой список (пойман 24.09.2026 на мастерсе 1981 г. р.).
            var grouped = await _read.Results.AsNoTracking().HomeCompetitions()
                .Where(r => r.CompetitionDate >= start
                            && r.CompetitionDate < endExclusive
                            && r.Swimmer.BirthYear >= birthYearMin
                            && r.Swimmer.BirthYear <= birthYearMax
                            && !r.Competition.IsMasters
                            && r.RelayId == null
                            && !r.TimeFail
                            && r.SuspectReason == null
                            && r.TimeMillisecond > 0)
                .GroupBy(r => new { r.SwimmerId, r.StyleId, r.Distance, PoolType = (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType), r.Gender })
                .Select(g => new
                {
                    g.Key.SwimmerId,
                    g.Key.StyleId,
                    g.Key.Distance,
                    g.Key.PoolType,
                    g.Key.Gender,
                    Ms = g.Min(x => x.TimeMillisecond),
                })
                .ToListAsync();

            var rows = grouped
                .Where(g => g.Ms is > 0)
                .Select(g => new PeerSeasonBest(
                    g.SwimmerId,
                    SeasonAggregator.DisciplineKey(g.StyleId, g.Distance, g.PoolType, g.Gender),
                    g.Ms!.Value))
                .ToList();

            return rows;
        }
    }

    public async Task<IReadOnlyList<PeerSeasonBest>> GetMastersSeasonBestsAsync(int seasonStartYear)
    {
        // Ключ — сезон: мастерский круг один на всех, и за сезон это сотни строк, не тысячи.
        var key = $"masters-season-bests:{seasonStartYear}";
        return await _cache.GetOrCreateAsync(key, LoadAsync, Ttl);

        async Task<List<PeerSeasonBest>> LoadAsync()
        {
            var (start, endExclusive) = SeasonMath.RangeOf(seasonStartYear);

            // Отбор — зеркало мастерского среза списка /season-best
            // (SeasonBestRepository.GetSeasonBestListAsync при Masters = true): те же
            // соревнования, та же группа протокола, пловцы без года рождения выпадают там
            // и должны выпадать здесь, иначе «of N» разойдётся со списком по клику.
            var grouped = await _read.Results.AsNoTracking().HomeCompetitions()
                .Where(r => r.CompetitionDate >= start
                            && r.CompetitionDate < endExclusive
                            && r.Competition.IsMasters
                            && r.Swimmer.BirthYear > 0
                            && r.RelayId == null
                            && !r.TimeFail
                            && r.SuspectReason == null
                            && r.TimeMillisecond > 0)
                .GroupBy(r => new
                {
                    r.SwimmerId, r.StyleId, r.Distance, PoolType = (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType), r.Gender, r.AgeGroup,
                })
                .Select(g => new
                {
                    g.Key.SwimmerId,
                    g.Key.StyleId,
                    g.Key.Distance,
                    g.Key.PoolType,
                    g.Key.Gender,
                    g.Key.AgeGroup,
                    Ms = g.Min(x => x.TimeMillisecond),
                })
                .ToListAsync();

            return grouped
                .Where(g => g.Ms is > 0 && !string.IsNullOrWhiteSpace(g.AgeGroup))
                .Select(g => new PeerSeasonBest(
                    g.SwimmerId,
                    SeasonAggregator.DisciplineKey(g.StyleId, g.Distance, g.PoolType, g.Gender),
                    g.Ms!.Value,
                    g.AgeGroup.Trim()))
                .ToList();
        }
    }

    public Task<IReadOnlyDictionary<string, NationalAgeRecordRow>> GetNationalAgeRecordsAsync(
        string? regionCode, string? gender, int age) =>
        age <= 0
            ? Task.FromResult<IReadOnlyDictionary<string, NationalAgeRecordRow>>(
                new Dictionary<string, NationalAgeRecordRow>())
            : GetNationalRecordsAsync(regionCode, gender, "age", age.ToString());

    public async Task<IReadOnlyDictionary<string, NationalAgeRecordRow>> GetNationalRecordsAsync(
        string? regionCode, string? gender, string category, string ageKey)
    {
        var region = NormalizeRegion(regionCode);
        var sex = NormalizeGender(gender);
        if (sex is null || string.IsNullOrWhiteSpace(category)) {
            return new Dictionary<string, NationalAgeRecordRow>();
        }

        ageKey ??= string.Empty;
        var key = $"national-records:{region}:{sex}:{category}:{ageKey}";
        // GetOrCreate: запись собирается в своём контексте и получает метки своих таблиц
        // сама (К3, docs/plans/cache-tags-plan.md) — от кого бы её ни позвали.
        return await _cache.GetOrCreateAsync(key, LoadAsync, Ttl);

        async Task<Dictionary<string, NationalAgeRecordRow>> LoadAsync()
        {
            var records = await _read.Records.AsNoTracking()
                .Where(r => r.RegionType == "country"
                            && r.RegionCode == region
                            && r.Category == category
                            && r.AgeKey == ageKey
                            && r.Gender == sex)
                .Select(r => new { r.Style, r.Distance, r.PoolType, r.Time, r.HolderName })
                .ToListAsync();

            // Справочник хранит стиль СТРОКОЙ, а ключ дисциплины — по StyleId: без карты
            // «имя → id» сравнение молча не нашло бы ни одной пары.
            var styleIds = await _read.Styles.AsNoTracking()
                .Select(s => new { s.Id, s.Name })
                .ToListAsync();
            var byName = styleIds
                .GroupBy(s => s.Name.Trim().ToLowerInvariant())
                .ToDictionary(g => g.Key, g => g.First().Id);

            // Метка «запись оспаривается» — тот же реестр, что у публичного API рекордов и стены
            // клуба, иначе значок был бы на одной странице и пропадал на другой (инвариант И11).
            // Ступень в ключе НЕ учитываем: лестница федерации кумулятивная, одно достижение
            // растянуто на 2–4 возраста, а претензия заводится на одну ступень (баг RQ-1).
            var issues = (await _read.RecordIssues.AsNoTracking()
                    .Where(i => i.RegionType == "country"
                                && i.RegionCode == region
                                && i.Category == category
                                && i.Gender == sex
                                && (i.Status == RecordIssueStatuses.Open
                                    || i.Status == RecordIssueStatuses.Reported
                                    || i.Status == RecordIssueStatuses.Accepted))
                    .Select(i => new { i.PoolType, i.Style, i.Distance, i.FlaggedTime, i.Reason })
                    .ToListAsync())
                .GroupBy(i => IssueKey(i.PoolType, i.Style, i.Distance, i.FlaggedTime))
                .ToDictionary(g => g.Key, g => g.First().Reason);

            var map = new Dictionary<string, NationalAgeRecordRow>();
            foreach (var r in records)
            {
                if (!byName.TryGetValue((r.Style ?? "").Trim().ToLowerInvariant(), out var styleId)) continue;

                var discipline = SeasonAggregator.DisciplineKey(styleId, r.Distance, r.PoolType, sex);
                issues.TryGetValue(IssueKey(r.PoolType, r.Style, r.Distance, r.Time), out var issue);
                var row = new NationalAgeRecordRow(
                    r.Time, SwimTime.ParseToMs(r.Time), r.HolderName, ageKey, issue);

                // Дубли в справочнике возможны — держим самый быстрый.
                if (!map.TryGetValue(discipline, out var cur)
                    || (row.TimeMs is int ms && (cur.TimeMs is null || ms < cur.TimeMs)))
                    map[discipline] = row;
            }

            return map;
        }
    }

    /// <summary>Ключ претензии без возрастной ступени — одно достижение живёт на нескольких.</summary>
    /// <summary>
    /// Ключ матча «рекорд пловца ↔ мировой рекорд мастерс»: ступень + пол + бассейн + стиль +
    /// дистанция. Нормализация как в <see cref="IssueKey"/> — справочник пишет «200m», а не «200».
    /// </summary>
    private static string WorldRecordKey(string? ageKey, string? gender, string? poolType, string? style, string? distance) =>
        string.Join('|',
            (ageKey ?? "").Trim().ToLowerInvariant(),
            (gender ?? "").Trim().ToLowerInvariant(),
            (poolType ?? "").Trim().ToLowerInvariant(),
            (style ?? "").Trim().ToLowerInvariant(),
            (distance ?? "").Trim().ToLowerInvariant().TrimEnd('m'));

    private static string IssueKey(string? poolType, string? style, string? distance, string? time) =>
        string.Join('|',
            (poolType ?? "").Trim().ToLowerInvariant(),
            (style ?? "").Trim().ToLowerInvariant(),
            (distance ?? "").Trim().ToLowerInvariant().TrimEnd('m'),
            (time ?? "").Trim());

    /// <summary>
    /// Пол к виду справочника. ⚠ В базе он живёт в ДВУХ форматах: «male»/«female» у
    /// подавляющего большинства и «M»/«F» у горстки строк (урок страницы клуба: фильтр по
    /// «M»/«F» вернул полтора десятка пловцов на всю базу).
    /// </summary>
    /// <summary>
    /// Код страны к виду справочника рекордов (alpha-3).
    ///
    /// ⚠ СТОРОЖ, а не рабочая логика. В `Countries` жили ДВА Израиля — «ISR» (id 10) и «IL»
    /// (id 111), на второй смотрели 791 пловец и 3466 результатов, и рекорды им не
    /// находились вовсе: они лежат под «ISR» (поймано 02.09.2026 на пловце 62098). Страны
    /// склеены в тот же день (docs/data-integrity.md §14), а вход закрыт нормализацией в
    /// трёх find-or-create (<see cref="CountryCodes.Normalize"/>) — сторож остаётся для
    /// строк, которые легли в базу ДО этого.
    ///
    /// Отличие от общего шва одно: пустой код здесь значит «свой» регион, а не «страны нет»
    /// — витрина рекордов всегда сравнивает с чем-то, и это Израиль.
    /// </summary>
    private static string NormalizeRegion(string? regionCode)
    {
        var code = CountryCodes.Normalize(regionCode);
        return code.Length == 0 ? CountryCodes.Israel : code;
    }

    private static string? NormalizeGender(string? gender) => gender?.Trim().ToLowerInvariant() switch
    {
        "male" or "m" => "male",
        "female" or "f" => "female",
        _ => null,
    };

    /// <summary>
    /// Проекция в <see cref="SeasonSwimRow"/>. Поля соревнования (бассейн, название, флаги)
    /// тянутся здесь же — без них строку результата не нарисовать, а второй проекции быть
    /// не должно.
    /// </summary>
    private static async Task<List<SeasonSwimRow>> Project(IQueryable<ResultRecord> q) =>
        await q.Select(r => new SeasonSwimRow(
                r.Id,
                r.SwimmerId,
                r.CompetitionId,
                r.CompetitionDate,
                r.StyleId,
                r.Distance,
                r.Gender,
                (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType),
                r.EventCategory,
                r.TimeMillisecond,
                r.TimeFail,
                r.SuspectReason,
                r.RelayId != null)
        {
            Position = r.Position,
            PositionAgeGroup = r.PositionAgeGroup,
            HeatType = r.HeatType,
            Round = r.Round,
            InternationalPoints = r.IsParaPoints ? 0 : r.InternationalPoints,  // пара-очки — не FINA (Р67)
            TimeOriginal = r.TimeOriginal,
            TimeSplit = r.TimeSplit,
            EventId = r.Competition.EventId,
            CompetitionName = r.Competition.Name,
            IsChampionship = r.Competition.IsChampionship,
            IsAward = r.Competition.IsAward,
            IsMasters = r.Competition.IsMasters,
            StyleName = r.Style.Name,
            ClubId = r.ClubId,
            ClubNameId = r.ClubNameId,
            AgeGroup = r.AgeGroup,
            EventStyleAge = r.EventStyleAge,
            TimeFailNote = r.TimeFailNote,
        })
        .ToListAsync();

    /// <summary>Competition.Date хранится строкой dd/MM/yyyy (историческое).</summary>
    private static DateTime ParseDate(string date) =>
        DateTime.TryParseExact(date, "dd/MM/yyyy",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var dt)
            ? dt
            : DateTime.MinValue;
}
