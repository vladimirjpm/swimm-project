using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Repositories;

/// <summary>
/// Факты для серверных заголовков страниц, ссылки для их тела в голом HTML и sitemap.xml (A10;
/// тело и lastmod — после отчёта Search Console 01.11.2026). Read-only контекст (swimm_ro):
/// всё здесь публично. Кэш — как у остальных ответов витрины: метки таблиц собираются сами
/// (К3), правка пловца/клуба/соревнования сбрасывает свою запись.
/// </summary>
public class SeoRepository : ISeoRepository
{
    private readonly SwimmReadDbContext _db;
    private readonly ICacheService _cache;

    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(30);

    public SeoRepository(SwimmReadDbContext db, ICacheService cache)
    {
        _db = db;
        _cache = cache;
    }

    public Task<SeoSwimmerFacts?> GetSwimmerAsync(int id, CancellationToken ct = default) =>
        _cache.GetOrCreateAsync<SeoSwimmerFacts?>($"seo:swimmer:{id}", async () =>
        {
            // Пловец закрытой группы (Р71) для витрины не существует — его имя в HTML не попадёт.
            var s = await _db.Swimmers.AsNoTracking()
                .Where(x => x.Id == id && x.PrivateHubGroupId == null)
                .Select(x => new
                {
                    x.Id, x.FirstName, x.LastName, x.FirstNameEn, x.LastNameEn,
                    ClubName = x.Club != null ? x.Club.Name : null,
                    ClubNameEn = x.Club != null ? x.Club.NameEn : null,
                    x.HideFromSearch, x.BirthYear,
                })
                .FirstOrDefaultAsync(ct);
            if (s is null) return null;

            var results = _db.Results.AsNoTracking().Where(r => r.SwimmerId == id);
            var swims = await results.CountAsync(ct);
            var competitions = swims == 0 ? 0 : await results.Select(r => r.CompetitionId).Distinct().CountAsync(ct);

            return new SeoSwimmerFacts(s.Id, s.FirstName, s.LastName, s.FirstNameEn, s.LastNameEn,
                s.ClubName, s.ClubNameEn, s.HideFromSearch, s.BirthYear, swims, competitions);
        }, CacheTtl);

    public Task<SeoClubFacts?> GetClubAsync(int id, CancellationToken ct = default) =>
        _cache.GetOrCreateAsync<SeoClubFacts?>($"seo:club:{id}", async () =>
        {
            var c = await _db.Clubs.AsNoTracking()
                .Where(x => x.Id == id)
                .Select(x => new { x.Id, x.Name, x.NameEn, x.IsPseudo, x.MergedIntoId })
                .FirstOrDefaultAsync(ct);
            if (c is null) return null;

            var swimmers = await _db.Swimmers.AsNoTracking()
                .CountAsync(x => x.ClubId == id && x.PrivateHubGroupId == null, ct);

            var formerNames = ClubFormerNames.ToDtos(await _db.ClubNames.AsNoTracking()
                .Where(n => n.ClubId == id)
                .Select(n => new ClubFormerNameRow(n.Id, n.Name, n.NameEn, n.UsedFrom, n.UsedTo, n.Kind))
                .ToListAsync(ct));

            return new SeoClubFacts(c.Id, c.Name, c.NameEn, c.IsPseudo, c.MergedIntoId, swimmers, formerNames);
        }, CacheTtl);

    public Task<SeoCompetitionFacts?> GetCompetitionAsync(int id, CancellationToken ct = default) =>
        _cache.GetOrCreateAsync<SeoCompetitionFacts?>($"seo:competition:{id}", async () =>
        {
            var c = await _db.Competitions.AsNoTracking()
                .Where(x => x.Id == id)
                .Select(x => new { x.Id, x.Name, x.SubName, x.Date, x.EventId, PoolType = (x.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : x.PoolType) })
                .FirstOrDefaultAsync(ct);
            if (c is null) return null;

            var results = _db.Results.AsNoTracking().Where(r => r.CompetitionId == id);
            var swims = await results.CountAsync(ct);
            var swimmers = swims == 0 ? 0 : await results.Select(r => r.SwimmerId).Distinct().CountAsync(ct);

            // Номер дня — по порядку дней события (DayNumber, затем дата): так он верен и там,
            // где DayNumber не заполнен или с пропуском.
            int? day = null, days = null;
            if (c.EventId is { } eventId)
            {
                var siblings = await _db.Competitions.AsNoTracking().Where(x => x.EventId == eventId)
                    .Select(x => new { x.Id, x.DayNumber, x.Date }).ToListAsync(ct);
                var order = siblings
                    .OrderBy(x => x.DayNumber ?? int.MaxValue)
                    .ThenBy(x => SeoText.ParseCompetitionDate(x.Date) ?? DateOnly.MaxValue).ThenBy(x => x.Id)
                    .Select(x => x.Id).ToList();
                if (order.Count > 1) (day, days) = (order.IndexOf(c.Id) + 1, order.Count);
            }

            return new SeoCompetitionFacts(c.Id, c.Name, c.SubName, c.Date, c.PoolType, swims, swimmers, day, days);
        }, CacheTtl);

    public Task<IReadOnlyList<SeoSitemapEntry>> GetSitemapAsync(CancellationToken ct = default) =>
        _cache.GetOrCreateAsync<IReadOnlyList<SeoSitemapEntry>>("seo:sitemap", async () =>
        {
            // lastmod — дата последнего старта на странице (Results.CompetitionDate): новое
            // соревнование меняет страницы своих пловцов и клубов, и краулер видит это по дате.

            // Соревнования: однодневные — все; многодневка — ОДНИМ адресом (первый день), lastmod —
            // по всему событию. Адрес любого дня открывает на витрине всё событие
            // (findSourceForCompetitionId на клиенте), так что дни 2…N — дубли одной страницы;
            // раньше sitemap отдавал каждый день, и человек из поиска попадал на день 1
            // чемпионата 6594 — 43 строки из 3968 (08.11.2026).
            var rows = await _db.Competitions.AsNoTracking()
                .Select(x => new
                {
                    x.Id,
                    x.EventId,
                    x.DayNumber,
                    x.Date,
                    Last = _db.Results.Where(r => r.CompetitionId == x.Id).Max(r => (DateTime?)r.CompetitionDate),
                })
                .ToListAsync(ct);
            var competitions = rows
                .GroupBy(x => x.EventId is { } e ? -e : x.Id) // одиночные — сами по себе, дни — по событию
                .Select(g => new
                {
                    Id = CompetitionDays.FirstId(g.Select(x => new CompetitionDays.Day(x.Id, x.DayNumber, x.Date))),
                    Last = g.Max(x => x.Last),
                })
                .OrderBy(x => x.Id)
                .ToList();

            // Клубы — живые: без псевдоклубов и без склеенных (их canonical — у того, в кого склеены).
            var clubs = await LiveClubs()
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, Last = _db.Results.Where(r => r.ClubId == x.Id).Max(r => (DateTime?)r.CompetitionDate) })
                .ToListAsync(ct);

            var swimmers = await IndexableSwimmers()
                .OrderBy(x => x.Id)
                .Select(x => new { x.Id, Last = _db.Results.Where(r => r.SwimmerId == x.Id).Max(r => (DateTime?)r.CompetitionDate) })
                .ToListAsync(ct);

            static DateOnly? Day(DateTime? d) => d is { } v ? DateOnly.FromDateTime(v) : null;
            var entries = new List<SeoSitemapEntry>(competitions.Count + clubs.Count + swimmers.Count);
            entries.AddRange(competitions.Select(x => new SeoSitemapEntry($"/competitions/{x.Id}", Day(x.Last))));
            entries.AddRange(clubs.Select(x => new SeoSitemapEntry($"/clubs/{x.Id}", Day(x.Last))));
            entries.AddRange(swimmers.Select(x => new SeoSitemapEntry($"/swimmers/{x.Id}", Day(x.Last))));
            // Дисциплины рекордов — без lastmod: дата записи справочника двигается при каждой
            // сверке с источником, а не когда рекорд побит, и врала бы краулеру.
            entries.AddRange(SeoText.OrderDisciplines(await LoadRecordDisciplinesAsync(ct))
                .Select(d => new SeoSitemapEntry(SeoText.DisciplinePath(d), null)));
            // Пары стран H2H — только индексируемые; без lastmod по той же причине.
            entries.AddRange((await GetRecordComparePairsAsync(ct))
                .Select(p => new SeoSitemapEntry(SeoText.ComparePath(p.Pair), null)));
            return entries;
        }, CacheTtl);

    public async Task<IReadOnlyList<string>> GetCompetitionPagePathsAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct = default)
    {
        var ids = competitionIds.Distinct().ToList();
        var touched = await _db.Competitions.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.EventId })
            .ToListAsync(ct);
        if (touched.Count == 0) return [];

        // Многодневка — одним адресом, первым днём: то же правило, что в GetSitemapAsync.
        var eventIds = touched.Where(x => x.EventId != null).Select(x => x.EventId!.Value).Distinct().ToList();
        var days = eventIds.Count == 0 ? [] : await _db.Competitions.AsNoTracking()
            .Where(c => c.EventId != null && eventIds.Contains(c.EventId.Value))
            .Select(c => new { c.Id, EventId = c.EventId!.Value, c.DayNumber, c.Date })
            .ToListAsync(ct);
        var pages = touched.Where(x => x.EventId == null).Select(x => x.Id)
            .Concat(days.GroupBy(d => d.EventId)
                .Select(g => CompetitionDays.FirstId(g.Select(x => new CompetitionDays.Day(x.Id, x.DayNumber, x.Date)))))
            .Distinct().OrderBy(id => id);

        var clubs = await LiveClubs()
            .Where(c => _db.Results.Any(r => ids.Contains(r.CompetitionId) && r.ClubId == c.Id))
            .Select(c => c.Id).OrderBy(id => id).ToListAsync(ct);
        var swimmers = await IndexableSwimmers()
            .Where(s => _db.Results.Any(r => ids.Contains(r.CompetitionId) && r.SwimmerId == s.Id))
            .Select(s => s.Id).OrderBy(id => id).ToListAsync(ct);

        // Главная и /competitions показывают последние соревнования — они тоже изменились.
        return [
            "/", "/competitions",
            .. pages.Select(id => $"/competitions/{id}"),
            .. clubs.Select(id => $"/clubs/{id}"),
            .. swimmers.Select(id => $"/swimmers/{id}"),
        ];
    }

    public Task<IReadOnlyList<SeoDiscipline>> GetRecordDisciplinesAsync(CancellationToken ct = default) =>
        _cache.GetOrCreateAsync("seo:records:disciplines", () => LoadRecordDisciplinesAsync(ct), CacheTtl);

    private async Task<IReadOnlyList<SeoDiscipline>> LoadRecordDisciplinesAsync(CancellationToken ct) =>
        await _db.Records.AsNoTracking()
            .Where(r => r.RegionType == "country" && r.Category == "open")
            .Select(r => new { r.Style, r.Distance, r.Gender, r.PoolType })
            .Distinct()
            .Select(r => new SeoDiscipline(r.Style, r.Distance, r.Gender, r.PoolType))
            .ToListAsync(ct);

    public async Task<SeoRecordRanking> GetRecordRankingAsync(SeoDiscipline discipline, CancellationToken ct = default)
    {
        // Рейтинг считает RecordRepository — тот же запрос и тот же ключ кэша, что у
        // /api/records/ranking витрины (лимит 250 = её умолчание): второй копии правил мест,
        // отставания от мирового и претензий к записям здесь нет.
        var ranking = await new RecordRepository(_db, _cache).GetRankingAsync(RecordRankingQuery.Create(
            discipline.Style, discipline.Distance, discipline.Gender, discipline.PoolType,
            regions: null, limit: 250, offset: 0));
        var names = await CountryNamesAsync(ct);
        // Рейтинг отдаёт держателей латиницей (HolderLatinName — исключение для международного
        // экрана). Ивритское имя берём из справочника сами: в серверном HTML оно идёт первым.
        var local = await _cache.GetOrCreateAsync(
            $"seo:records:local:{discipline.Style}:{discipline.Distance}:{discipline.Gender}:{discipline.PoolType}",
            async () => (await _db.Records.AsNoTracking()
                    .Where(r => r.RegionType == "country" && r.Category == "open"
                                && r.Style == discipline.Style && r.Distance == discipline.Distance
                                && r.Gender == discipline.Gender && r.PoolType == discipline.PoolType
                                && r.HolderName != null)
                    .Select(r => new { r.RegionCode, r.HolderName })
                    .ToListAsync(ct))
                .Where(r => HolderLatinName.HasHebrew(r.HolderName))
                .GroupBy(r => r.RegionCode)
                .ToDictionary(g => g.Key, g => g.First().HolderName!),
            CacheTtl);
        return new SeoRecordRanking(
            ranking.World?.Time,
            ranking.World?.IssueReason != null,
            ranking.Rows.Select(r => new SeoRecordRow(r.Rank, r.RegionCode, names.GetValueOrDefault(r.RegionCode),
                r.Time, r.RecordDate, r.BehindWorldMs, r.IssueReason, r.HolderName,
                local.GetValueOrDefault(r.RegionCode))).ToList(),
            ranking.World?.HolderName);
    }

    private Task<Dictionary<string, string>> CountryNamesAsync(CancellationToken ct) =>
        _cache.GetOrCreateAsync("seo:countries", async () =>
            await _db.Countries.AsNoTracking().ToDictionaryAsync(c => c.CountryCode, c => c.CountryName, ct), CacheTtl);

    public async Task<SeoRecordCompare> GetRecordCompareAsync(SeoCountryPair pair, CancellationToken ct = default)
    {
        // Счёт и строки считает RecordRepository — тот же запрос и тот же ключ кэша, что у
        // /api/records/compare экрана H2H: второй копии правил «кто быстрее» здесь нет.
        var compare = await new RecordRepository(_db, _cache)
            .GetCompareAsync(RecordCompareQuery.Create(pair.A, pair.B, null, null));
        var names = await CountryNamesAsync(ct);
        // Экран H2H международный и отдаёт держателей латиницей; в серверном HTML израильский
        // держатель идёт ивритом первым (правило имён) — берём имя из справочника сами.
        var codes = new[] { pair.A, pair.B };
        var local = await _cache.GetOrCreateAsync($"seo:records:compare-local:{pair.A}:{pair.B}",
            async () => (await _db.Records.AsNoTracking()
                    .Where(r => r.RegionType == "country" && r.Category == "open"
                                && codes.Contains(r.RegionCode) && r.HolderName != null)
                    .Select(r => new { r.RegionCode, r.Style, r.Distance, r.Gender, r.PoolType, r.HolderName })
                    .ToListAsync(ct))
                .Where(r => HolderLatinName.HasHebrew(r.HolderName))
                // Ключ — строкой: кортеж в кэш класть нельзя (CacheValueRules).
                .GroupBy(r => LocalKey(r.RegionCode, r.Style, r.Distance, r.Gender, r.PoolType))
                .ToDictionary(g => g.Key, g => g.First().HolderName!),
            CacheTtl);

        static string LocalKey(string code, string style, string distance, string gender, string pool) =>
            $"{code}|{style}|{distance}|{gender}|{pool}";

        SeoCompareSide? Side(RecordCompareSideDto? s, string code, RecordCompareRowDto r) => s is null ? null
            : new SeoCompareSide(s.Time, SeoText.HolderLabel(s.HolderName,
                    local.GetValueOrDefault(LocalKey(code, r.Style, r.Distance, r.Gender, r.PoolType))),
                s.RecordDate, s.IssueReason);

        return new SeoRecordCompare(pair, names.GetValueOrDefault(pair.A), names.GetValueOrDefault(pair.B),
            compare.Score.Compared, compare.Score.A, compare.Score.B, compare.Score.Tie,
            compare.Rows.Select(r => new SeoCompareRow(r.Style, r.Distance, r.Gender, r.PoolType,
                Side(r.A, pair.A, r), Side(r.B, pair.B, r), r.Outcome, r.DeltaMs)).ToList());
    }

    public Task<IReadOnlyList<SeoComparePairRef>> GetRecordComparePairsAsync(CancellationToken ct = default) =>
        _cache.GetOrCreateAsync<IReadOnlyList<SeoComparePairRef>>("seo:records:pairs", async () =>
        {
            // Дисциплины с временем по странам — то же условие, что у сравнения (LoadCompareAsync):
            // число общих дисциплин здесь равно знаменателю счёта на странице пары.
            var rows = await _db.Records.AsNoTracking()
                .Where(r => r.RegionType == "country" && r.Category == "open" && r.TimeMs != null)
                .Select(r => new { r.RegionCode, r.Style, r.Distance, r.Gender, r.PoolType })
                .Distinct()
                .ToListAsync(ct);
            var events = rows.GroupBy(r => r.RegionCode)
                .ToDictionary(g => g.Key, g => g.Select(r => (r.Style, r.Distance, r.Gender, r.PoolType)).ToHashSet());
            // Страны, чьи пловцы держат действующие мировые рекорды, — как число в скобках на табе WR.
            var nations = (await _db.Records.AsNoTracking()
                    .Where(r => r.RegionType == "world" && r.Category == "open" && r.HolderCountry != null)
                    .Select(r => r.HolderCountry!).Distinct().ToListAsync(ct))
                .ToHashSet();
            var names = await CountryNamesAsync(ct);

            var codes = events.Keys.OrderBy(c => c, StringComparer.Ordinal).ToList();
            var pairs = new List<SeoComparePairRef>();
            for (var i = 0; i < codes.Count; i++)
            for (var j = i + 1; j < codes.Count; j++)
            {
                if (SeoText.Pair(codes[i], codes[j]) is not { } pair) continue;
                if (!SeoText.IsPairCandidate(pair, nations)) continue;
                var compared = events[pair.A].Count(events[pair.B].Contains);
                if (SeoText.IsIndexablePair(pair, compared, nations))
                    pairs.Add(new SeoComparePairRef(pair, names.GetValueOrDefault(pair.A), names.GetValueOrDefault(pair.B), compared));
            }
            return pairs;
        }, CacheTtl);

    public Task<IReadOnlyList<SeoCompetitionRef>> GetCompetitionsAsync(CancellationToken ct = default) =>
        _cache.GetOrCreateAsync<IReadOnlyList<SeoCompetitionRef>>("seo:competitions", async () =>
            await CompetitionRefs(_db.Competitions.AsNoTracking()).ToListAsync(ct), CacheTtl);

    public Task<SeoSwimmerLinks> GetSwimmerLinksAsync(int swimmerId, CancellationToken ct = default) =>
        _cache.GetOrCreateAsync($"seo:links:swimmer:{swimmerId}", async () =>
        {
            var club = await LiveClubs()
                .Where(c => _db.Swimmers.Any(s => s.Id == swimmerId && s.ClubId == c.Id))
                .Select(c => new SeoClubRef(c.Id, c.Name, c.NameEn))
                .FirstOrDefaultAsync(ct);
            var competitions = await CompetitionRefs(_db.Competitions.AsNoTracking()
                    .Where(c => _db.Results.Any(r => r.SwimmerId == swimmerId && r.CompetitionId == c.Id)))
                .ToListAsync(ct);
            return new SeoSwimmerLinks(club, competitions);
        }, CacheTtl);

    public Task<SeoClubLinks> GetClubLinksAsync(int clubId, CancellationToken ct = default) =>
        _cache.GetOrCreateAsync($"seo:links:club:{clubId}", async () =>
        {
            var swimmers = await SwimmerRefs(IndexableSwimmers().Where(s => s.ClubId == clubId)).ToListAsync(ct);
            var competitions = await CompetitionRefs(_db.Competitions.AsNoTracking()
                    .Where(c => _db.Results.Any(r => r.ClubId == clubId && r.CompetitionId == c.Id)))
                .ToListAsync(ct);
            return new SeoClubLinks(swimmers, competitions);
        }, CacheTtl);

    public Task<SeoCompetitionLinks> GetCompetitionLinksAsync(int competitionId, CancellationToken ct = default) =>
        _cache.GetOrCreateAsync($"seo:links:competition:{competitionId}", async () =>
        {
            var clubs = await LiveClubs()
                .Where(c => _db.Results.Any(r => r.CompetitionId == competitionId && r.ClubId == c.Id))
                .Select(c => new SeoClubRef(c.Id, c.Name, c.NameEn))
                .ToListAsync(ct);
            var swimmers = await SwimmerRefs(IndexableSwimmers()
                    .Where(s => _db.Results.Any(r => r.CompetitionId == competitionId && r.SwimmerId == s.Id)))
                .ToListAsync(ct);
            return new SeoCompetitionLinks(clubs, swimmers);
        }, CacheTtl);

    public Task<IReadOnlyList<SeoSwim>> GetSwimmerSwimsAsync(int swimmerId, CancellationToken ct = default) =>
        _cache.GetOrCreateAsync<IReadOnlyList<SeoSwim>>($"seo:swims:swimmer:{swimmerId}", async () =>
        {
            var rows = await _db.Results.AsNoTracking()
                .Where(r => r.SwimmerId == swimmerId && r.RelayId == null && !r.TimeFail
                            && r.TimeMillisecond > 0 && r.SuspectReason == null)
                .Select(r => new
                {
                    Style = r.Style.Name, r.Distance, r.TimeMillisecond, r.CompetitionDate,
                    r.CompetitionId, r.Competition.Name, r.Competition.SubName, r.Competition.Date, PoolType = (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType),
                })
                .ToListAsync(ct);
            return rows
                .Select(r => new SeoSwim(r.Style, r.Distance, r.PoolType, r.TimeMillisecond!.Value,
                    DateOnly.FromDateTime(r.CompetitionDate),
                    new SeoCompetitionRef(r.CompetitionId, r.Name, r.SubName, r.Date)))
                .ToList();
        }, CacheTtl);

    public Task<SeoProgramme> GetCompetitionProgrammeAsync(int competitionId, CancellationToken ct = default) =>
        _cache.GetOrCreateAsync($"seo:programme:competition:{competitionId}", async () =>
        {
            var results = _db.Results.AsNoTracking().Where(r => r.CompetitionId == competitionId);
            var events = await results
                .GroupBy(r => new { Style = r.Style.Name, r.Distance, r.Gender })
                .Select(g => new
                {
                    g.Key.Style, g.Key.Distance, g.Key.Gender,
                    Swims = g.Count(),
                    Fastest = g.Min(r => !r.TimeFail && r.SuspectReason == null && r.TimeMillisecond > 0
                        ? r.TimeMillisecond : null),
                })
                .ToListAsync(ct);
            var clubs = await results
                .GroupBy(r => r.ClubId)
                .Select(g => new { ClubId = g.Key, Swimmers = g.Select(r => r.SwimmerId).Distinct().Count() })
                .ToListAsync(ct);
            return new SeoProgramme(
                events.Select(e => new SeoEventRow(e.Style, e.Distance, e.Gender, e.Swims, e.Fastest)).ToList(),
                clubs.Select(c => new SeoClubCount(c.ClubId, c.Swimmers)).ToList());
        }, CacheTtl);

    /// <summary>
    /// Зачёт считает сам <see cref="ResultRepository.GetClubSummaryAsync"/> (общий с табом Clubs и
    /// /api/club-summary, кэш у него свой) — второй формулы очков здесь нет. Режим — протокольные
    /// места: они официальные (docs/competition-overview-cards.md, «два набора мест»).
    /// </summary>
    public async Task<SeoStandings> GetCompetitionStandingsAsync(int competitionId, CancellationToken ct = default)
    {
        var flags = await _cache.GetOrCreateAsync($"seo:standings-flags:competition:{competitionId}", async () =>
            await _db.Competitions.AsNoTracking().Where(c => c.Id == competitionId)
                .Select(c => new StandingFlags(c.HasOfficialClubStanding, c.ClubPointsDisabled, c.PointRuleClubsId, c.IsAward))
                .FirstOrDefaultAsync(ct), CacheTtl);
        if (flags is null) return new SeoStandings([], false, false);
        var summary = await new ResultRepository(_db, _cache)
            .GetClubSummaryAsync(new ResultFilter { CompetitionId = competitionId });
        return new SeoStandings(
            summary.Select(c => new SeoClubStanding(c.ClubId, c.Club, c.Points, c.Gold, c.Silver, c.Bronze, c.SwimmerCount)).ToList(),
            Competition.IsClubPointsUnofficial(flags.HasOfficial, flags.Disabled, flags.RuleId),
            flags.IsAward);
    }

    private sealed record StandingFlags(bool? HasOfficial, bool Disabled, int? RuleId, bool IsAward);

    /// <summary>Клубы с собственной страницей в выдаче: не псевдо и не склеенные.</summary>
    private IQueryable<Club> LiveClubs() =>
        _db.Clubs.AsNoTracking().Where(x => !x.IsPseudo && x.MergedIntoId == null);

    /// <summary>
    /// Пловцы, чьи страницы индексируются: с результатами, наверняка взрослые (страницы детей не
    /// индексируются — SeoText.IsCertainlyAdult), не скрытые из поиска, не пловцы закрытых групп.
    /// Один фильтр и для sitemap, и для ссылок в теле страниц: имя ребёнка в серверный HTML не попадёт.
    /// </summary>
    private IQueryable<Swimmer> IndexableSwimmers()
    {
        var latestAdultBirthYear = SeoText.LatestAdultBirthYear(IsraelTime.ToLocal(DateTime.UtcNow).Year);
        return _db.Swimmers.AsNoTracking()
            .Where(x => !x.HideFromSearch && x.PrivateHubGroupId == null
                        && x.BirthYear > 0 && x.BirthYear <= latestAdultBirthYear
                        && _db.Results.Any(r => r.SwimmerId == x.Id));
    }

    private static IQueryable<SeoCompetitionRef> CompetitionRefs(IQueryable<Competition> q) =>
        q.Select(c => new SeoCompetitionRef(c.Id, c.Name, c.SubName, c.Date));

    private static IQueryable<SeoSwimmerRef> SwimmerRefs(IQueryable<Swimmer> q) =>
        q.Select(s => new SeoSwimmerRef(s.Id, s.FirstName, s.LastName, s.FirstNameEn, s.LastNameEn));
}
