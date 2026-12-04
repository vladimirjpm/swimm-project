using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Domain;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Repositories.SwimCards;

/// <summary>
/// ОДИН запрос строк карточки соревнования (<see cref="SwimCardDto"/>) для набора пловцов:
/// состав (личные + эстафеты по членству), плитка соревнования, PB, SB.
///
/// Зовут его двое, и каждый своим контекстом:
/// <list type="bullet">
/// <item>My media (<see cref="MySwimsRepository"/>) — пловцы из избранного юзера, RW-контекст
/// (рядом Sys_-таблицы медиа и реакций, их он добирает сам);</item>
/// <item>публичные заплывы пловца (<see cref="SwimCardsRepository"/>) — один пловец,
/// read-контекст (<see cref="SwimmReadDbContext"/>, роль swimm_ro).</item>
/// </list>
/// Контекст передаётся параметром: <see cref="SwimmReadDbContext"/> наследует
/// <see cref="SwimmDbContext"/>, а все таблицы запроса бизнесовые и открыты swimm_ro.
/// Две копии этих правил разъехались бы — «PB» в My media спорил бы с «PB» в попапе.
///
/// Выборка ДВУМЯ запросами по индексам (личные по SwimmerId, эстафеты по RelayId), а не одним
/// с OR и подзапросом: так её делает и <see cref="SwimmerPageRepository"/>, иначе планировщик
/// уходит в скан Results. Состав строк поэтому тот же, что у сводки страницы пловца, — на этом
/// держится равенство «медали на плитке = строки в попапе».
/// </summary>
internal static class SwimCardsQuery
{
    /// <summary>Меньше двух сверстников на ступени — бейджа SB нет (общий порог продукта).</summary>
    private const int MinPeersForSeasonBest = 2;

    /// <param name="season">Стартовый год сезона; null — все сезоны (SB каждой строки — по её сезону).</param>
    /// <param name="keep">Отбор строк ДО донасыщения (PB/SB) — например, только медали.</param>
    public static async Task<List<T>> LoadAsync<T>(
        SwimmDbContext db, ISeasonBestRepository seasonBest,
        IReadOnlyCollection<int> swimmerIds, int? season, Func<T, bool>? keep = null)
        where T : SwimCardDto, new()
    {
        if (swimmerIds.Count == 0) return [];
        var ids = swimmerIds.Distinct().ToList();

        // CompetitionDate — timestamp WITHOUT time zone → Kind обязан быть Unspecified (см. SeasonMath).
        var all = season is null;
        var (seasonStart, seasonEnd) = season is int year
            ? SeasonMath.RangeOf(year)
            : (DateTime.MinValue, DateTime.MaxValue);

        // 1. Личные строки и строки, где пловец — «владелец» эстафеты (у старых импортов
        //    RelayMembers может быть пуст).
        var own = await Project<T>(db.Results.AsNoTracking()
            .Where(r => ids.Contains(r.SwimmerId)
                        && (all || (r.CompetitionDate >= seasonStart && r.CompetitionDate < seasonEnd))));

        // 2. Эстафеты по членству (docs/relays.md): строка привязана к одной ноге, но принадлежит всем.
        var relayIds = await db.RelayMembers.AsNoTracking()
            .Where(m => ids.Contains(m.SwimmerId))
            .Select(m => m.RelayId)
            .Distinct()
            .ToListAsync();
        var relay = relayIds.Count > 0
            ? await Project<T>(db.Results.AsNoTracking()
                .Where(r => r.RelayId != null && relayIds.Contains(r.RelayId.Value)
                            && (all || (r.CompetitionDate >= seasonStart && r.CompetitionDate < seasonEnd))))
            : [];

        var swims = own.Concat(relay)
            .GroupBy(s => s.ResultId).Select(g => g.First())
            .OrderByDescending(s => s.Date).ThenBy(s => s.ResultId)
            .ToList();
        if (keep is not null) swims = swims.Where(keep).ToList();
        if (swims.Count == 0) return swims;

        await FillRelayMembersAsync(db, swims);
        await FillCompetitionTileAsync(db, swims);
        var meta = await LoadMetaAsync(db, swims);
        await FillPersonalBestsAsync(db, swims, ids, meta);
        await FillSeasonBestsAsync(seasonBest, swims, meta);
        return swims;
    }

    /// <summary>Проекция строки. Место — КАК В ПРОТОКОЛЕ, медаль из него не выводится.</summary>
    private static Task<List<T>> Project<T>(IQueryable<ResultRecord> q) where T : SwimCardDto, new() =>
        q.Select(r => new T
            {
                ResultId = r.Id,
                SwimmerId = r.SwimmerId,
                // Клуб строки — на момент заплыва (логотип в шапке карточки); название ивритское.
                ClubId = r.ClubId,
                ClubName = r.Club.Name,
                RelayId = r.RelayId,
                CompetitionId = r.CompetitionId,
                EventId = r.Competition.EventId,
                CompetitionName = r.Competition.Name,
                CompetitionDate = r.Competition.Date,
                PoolType = (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType),
                Date = r.CompetitionDate.ToString("yyyy-MM-dd"),
                Distance = r.Distance,
                Style = r.Style.Name,
                StyleId = r.StyleId,
                IsRelay = r.RelayId != null,
                // Место отдаём КАК В ПРОТОКОЛЕ, включая предварительные: пловцу важно
                // видеть, что утром он был первым (решение Влада 08.09.2026). А вот МЕДАЛЬ
                // из этого числа выводить нельзя — она считается по правилу медального
                // зачёта (MedalRule, Р34 и Р43, docs/competition-overview-cards.md).
                // Само число у снятых в базе уже не хранится (инцидент И-18).
                Place = r.Position,
                // Входы правила медали (`MedalRule` / `HelperResults.isMedalPlace`): проекция
                // уезжает в SQL, звать C#-предикат в ней нельзя.
                HeatType = r.HeatType,
                Round = r.Round,
                IsAward = r.Competition.IsAward,
                Points = r.IsParaPoints ? 0 : r.InternationalPoints,  // пара-очки — не FINA (Р67)
                Time = r.TimeOriginal,
                // Пол/год рождения/возраст события — ключи ступени рекорда и SB. Пол берём у
                // ПЛОВЦА (Results.Gender — фоллбек): кривая шапка протокола уводит в чужую ступень.
                Gender = r.Swimmer.Gender ?? r.Gender,
                BirthYear = r.Swimmer.BirthYear,
                EventStyleAge = r.EventStyleAge,
                SuspectReason = r.SuspectReason,
                TimeFail = r.TimeFail,
                TimeFailNote = r.TimeFailNote,
            })
            .ToListAsync();

    /// <summary>SwimmerId всех ног эстафеты (для чип-фильтра/счётчиков на клиенте).</summary>
    private static async Task FillRelayMembersAsync<T>(SwimmDbContext db, List<T> swims) where T : SwimCardDto
    {
        var relayIds = swims.Where(s => s.RelayId != null).Select(s => s.RelayId!.Value).Distinct().ToList();
        if (relayIds.Count == 0) return;
        var membersByRelay = (await db.RelayMembers.AsNoTracking()
                .Where(m => relayIds.Contains(m.RelayId))
                .Select(m => new { m.RelayId, m.SwimmerId })
                .ToListAsync())
            .GroupBy(m => m.RelayId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.SwimmerId).ToList());
        foreach (var s in swims)
            if (s.RelayId != null && membersByRelay.TryGetValue(s.RelayId.Value, out var memberIds))
                s.MemberSwimmerIds = memberIds;
    }

    /// <summary>
    /// Плитка соревнования в шапке карточки (CompetitionTile) — те же данные, что у
    /// /api/competitions: канонический таб считает общий CompetitionCategories.Canonical,
    /// чемпионат — ручной флаг админки. Своей эвристики по названию тут нет и быть не должно.
    /// </summary>
    private static async Task FillCompetitionTileAsync<T>(SwimmDbContext db, List<T> swims) where T : SwimCardDto
    {
        var competitionIds = swims.Select(s => s.CompetitionId).Distinct().ToList();
        var categoryKeysByComp = (await db.CategoryCompetitions.AsNoTracking()
                .Where(cc => competitionIds.Contains(cc.CompetitionId))
                .Select(cc => new { cc.CompetitionId, cc.Category!.Key })
                .ToListAsync())
            .GroupBy(x => x.CompetitionId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToHashSet());
        var compFlags = await db.Competitions.AsNoTracking()
            .Where(c => competitionIds.Contains(c.Id))
            .Select(c => new
            {
                c.Id, c.IsMasters, c.IsChampionship,
                // Значок серии дня (обложка YouTube): проекция без байтов картинки — только то,
                // из чего собирается публичный адрес. У дня без серии и у серии без значка — null.
                EmblemId = c.SeriesPart != null ? c.SeriesPart.Series.EmblemId : null,
                EmblemSha = c.SeriesPart != null && c.SeriesPart.Series.Emblem != null
                    ? c.SeriesPart.Series.Emblem.Sha256 : null,
            })
            .ToListAsync();
        var flagsById = compFlags.ToDictionary(c => c.Id);

        foreach (var s in swims)
        {
            if (!flagsById.TryGetValue(s.CompetitionId, out var flags)) continue;
            s.IsChampionship = flags.IsChampionship;
            s.EmblemUrl = flags.EmblemId is int emblemId && !string.IsNullOrEmpty(flags.EmblemSha)
                ? SeriesEmblemDto.PublicUrl(emblemId, flags.EmblemSha) : null;
            s.Category = CompetitionCategories.Canonical(
                flags.IsMasters, categoryKeysByComp.GetValueOrDefault(s.CompetitionId));
        }
    }

    /// <summary>Поля строки, которых нет в DTO, но которые нужны PB и SB.</summary>
    private sealed record SwimMeta(
        long Id, int? TimeMillisecond, string? Gender, int BirthYear, string? SuspectReason,
        DateTime CompetitionDate, bool IsMasters, string? StandingKind);

    private static async Task<Dictionary<long, SwimMeta>> LoadMetaAsync<T>(SwimmDbContext db, List<T> swims)
        where T : SwimCardDto
    {
        var resultIds = swims.Select(s => s.ResultId).ToList();
        return (await db.Results.AsNoTracking()
                .Where(r => resultIds.Contains(r.Id))
                .Select(r => new SwimMeta(
                    r.Id,
                    r.TimeMillisecond,
                    r.Swimmer.Gender ?? r.Gender,
                    r.Swimmer.BirthYear,
                    r.SuspectReason,
                    r.CompetitionDate,
                    r.Competition.IsMasters,
                    r.Competition.WaterKind == WaterKinds.OpenWater ? StandingKinds.OpenWater : r.Competition.StandingKindOverride))
                .ToListAsync())
            .ToDictionary(m => m.Id);
    }

    /// <summary>
    /// PB — лучшее время пловца за всё время на (стиль, дистанция, БАССЕЙН), индивидуальные
    /// заплывы. Бассейн входит в ключ, как в общем `SeasonAggregator.DisciplineKey`: 50 вольным
    /// в 25-метровом и в 50-метровом — разные дисциплины (найдено 10.11.2026). Помеченные строки
    /// (SuspectReason, Р76) в эталон не входят и PB не получают — как `SeasonAggregator.IsCountable`.
    /// Индекс (SwimmerId, TimeMillisecond) держит выборку дешёвой.
    /// </summary>
    private static async Task FillPersonalBestsAsync<T>(
        SwimmDbContext db, List<T> swims, List<int> swimmerIds, Dictionary<long, SwimMeta> meta)
        where T : SwimCardDto
    {
        var bests = await db.Results.AsNoTracking()
            .Where(r => swimmerIds.Contains(r.SwimmerId)
                        && r.RelayId == null && !r.TimeFail && r.TimeMillisecond != null
                        && r.SuspectReason == null)
            .GroupBy(r => new { r.SwimmerId, r.StyleId, r.Distance, PoolType = (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType) })
            .Select(g => new { g.Key.SwimmerId, g.Key.StyleId, g.Key.Distance, g.Key.PoolType, Best = g.Min(r => r.TimeMillisecond) })
            .ToListAsync();
        var bestByKey = bests.ToDictionary(b => (b.SwimmerId, b.StyleId, b.Distance, b.PoolType), b => b.Best);

        foreach (var s in swims)
        {
            if (s.IsRelay || s.TimeFail || s.SuspectReason != null) continue;
            if (!meta.TryGetValue(s.ResultId, out var m) || m.TimeMillisecond == null) continue;
            if (bestByKey.TryGetValue((s.SwimmerId, s.StyleId, s.Distance, s.PoolType), out var best) && best == m.TimeMillisecond)
                s.IsPb = true;
        }
    }

    /// <summary>
    /// SB — ОБЩЕЕ правило продукта: «быстрейший в стране в этом сезоне на своей ступени»
    /// (пол × возраст в сезоне × стиль × дистанция × бассейн) при peers &gt;= 2. Эталон — ТА ЖЕ
    /// таблица, что отдаёт /api/season-best/table (`SeasonBestRepository.GetSeasonBestTableAsync`).
    /// Мастерские старты, открытая вода, эстафеты и помеченные SuspectReason в неё не входят,
    /// поэтому такие строки пропускаем сами. При «все сезоны» строка меряется ступенью СВОЕГО
    /// сезона, иначе прошлогоднее время сравнивалось бы с нынешним лидером.
    /// </summary>
    private static async Task FillSeasonBestsAsync<T>(
        ISeasonBestRepository seasonBest, List<T> swims, Dictionary<long, SwimMeta> meta)
        where T : SwimCardDto
    {
        var stepsBySeason = new Dictionary<int, Dictionary<(string Style, string Distance, string Pool, string Gender, int Age), (int TimeMs, int Peers)>>();
        foreach (var year in meta.Values.Select(m => SeasonMath.StartYearOf(m.CompetitionDate)).Distinct())
        {
            var table = await seasonBest.GetSeasonBestTableAsync(year);
            stepsBySeason[year] = table.Data.ToDictionary(
                i => (i.Style, i.Distance, i.PoolType, i.Gender, i.Age),
                i => (i.TimeMs, i.Peers));
        }

        foreach (var s in swims)
        {
            if (s.IsRelay || s.TimeFail) continue;
            if (!meta.TryGetValue(s.ResultId, out var m) || m.TimeMillisecond == null) continue;
            if (m.SuspectReason != null || m.IsMasters || m.StandingKind == StandingKinds.OpenWater) continue;
            var swimSeason = SeasonMath.StartYearOf(m.CompetitionDate);
            if (!stepsBySeason.TryGetValue(swimSeason, out var stepByKey)) continue;
            var gender = NormalizeGender(m.Gender);
            var age = m.BirthYear > 0 ? SeasonMath.AgeInSeason(swimSeason, m.BirthYear) : null;
            if (gender == null || age == null || string.IsNullOrWhiteSpace(s.PoolType)) continue;
            // Ключ таблицы — ступень (с 18 лет одна взрослая, Р84), а не голый возраст.
            if (stepByKey.TryGetValue((s.Style, s.Distance, s.PoolType, gender, SeasonMath.PeerStepAge(age.Value)), out var step)
                && step.Peers >= MinPeersForSeasonBest
                && step.TimeMs == m.TimeMillisecond.Value)
                s.IsSb = true;
        }
    }

    /// <summary>Свод пола к ключу ступени — как в <c>SeasonBestRepository</c>, иначе ключи не сойдутся.</summary>
    private static string? NormalizeGender(string? gender) => gender?.Trim().ToLowerInvariant() switch
    {
        "male" or "m" => "male",
        "female" or "f" => "female",
        _ => null,
    };
}
