using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Domain;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories.SwimCards;

namespace Swimm.Infrastructure.Repositories;

/// <summary>
/// Агрегат «My media v3»: заплывы favorite-пловцов за сезон + медиа юзера + реакции.
/// Всё через RW-контекст (Sys_-таблицы). Фильтры только по Id/датам — по урокам перфа
/// никаких JOIN по Name. Объём одного сезона нескольких пловцов мал (сотни строк),
/// поэтому донасыщение (медиа, реакции, PB) — отдельными точечными запросами.
/// </summary>
public class MySwimsRepository : IMySwimsRepository
{
    private readonly SwimmDbContext _db;
    private readonly ISeasonBestRepository _seasonBest;
    private readonly IShowcaseSeasonProvider _showcase;

    public MySwimsRepository(
        SwimmDbContext db, ISeasonBestRepository seasonBest, IShowcaseSeasonProvider showcase)
    {
        _db = db;
        _seasonBest = seasonBest;
        _showcase = showcase;
    }

    public async Task<MySwimsResponseDto> GetMySwimsAsync(int userId, int? season, bool allSeasons = false)
    {
        // 1. Favorite-пловцы (чипы). Primary первым — как в дизайне.
        var swimmers = await _db.UserFavorites
            .AsNoTracking()
            .Where(f => f.UserId == userId && f.TargetType == "swimmer" && f.SwimmerId != null)
            .OrderByDescending(f => f.IsPrimary)
            .ThenBy(f => f.SortOrder)
            .Select(f => new MySwimmerDto
            {
                Id = f.SwimmerId!.Value,
                Name = (f.Swimmer!.LastName + " " + f.Swimmer.FirstName).Trim(),
                IsPrimary = f.IsPrimary,
            })
            .ToListAsync();

        // Дефолт — сезон ПОСЛЕДНЕГО старта моих пловцов (решение Влада 26.10.2026): после старта
        // родитель приходит загрузить видео, и свежий заплыв обязан быть на экране. Витринный
        // сезон остаётся только запасным — когда заплывов нет вовсе (1 сентября календарная
        // граница уводила страницу в пустой сезон, docs/season-boundary-rule.md).
        var showcaseSeason = await _showcase.CurrentStartYearAsync();
        var response = new MySwimsResponseDto
        {
            Swimmers = swimmers,
            Season = season ?? showcaseSeason,
            AllSeasons = allSeasons,
        };
        if (swimmers.Count == 0) return response;

        var swimmerIds = swimmers.Select(s => s.Id).ToList();

        // 2. Сезоны с результатами (для селекта Season) — год+месяц, свёртка в сезон в памяти.
        var yearMonths = await _db.Results
            .AsNoTracking()
            .Where(r => swimmerIds.Contains(r.SwimmerId)
                        || (r.RelayId != null && _db.RelayMembers.Any(m =>
                                m.RelayId == r.RelayId && swimmerIds.Contains(m.SwimmerId))))
            .Select(r => new { r.CompetitionDate.Year, r.CompetitionDate.Month })
            .Distinct()
            .ToListAsync();
        response.Seasons = yearMonths
            .Select(ym => SeasonMath.StartYearOf(new DateTime(ym.Year, ym.Month, 1)))
            .Distinct()
            .OrderByDescending(y => y)
            .ToList();
        if (season is null && response.Seasons.Count > 0) response.Season = response.Seasons[0];

        // 3. Строки заплывов — ОБЩИЙ запрос с публичной страницей пловца (SwimCardsQuery):
        //    состав (эстафеты по членству), плитка соревнования, PB, SB. Здесь сверху только
        //    медиа и реакции юзера.
        var swims = await SwimCardsQuery.LoadAsync<MySwimDto>(
            _db, _seasonBest, swimmerIds, allSeasons ? null : response.Season);
        response.Swims = swims;
        var resultIds = swims.Select(s => s.ResultId).ToList();

        // 5. Всё медиа юзера одной выборкой; раскладка по уровням.
        var media = await _db.UserMedia
            .AsNoTracking()
            .Where(m => m.UserId == userId)
            .OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id)
            .Select(m => new UserMediaDto
            {
                Id = m.Id,
                SwimmerId = m.SwimmerId,
                Level = m.Level,
                MediaType = m.MediaType,
                SourceType = m.SourceType,
                Url = m.Url,
                ResultId = m.ResultId,
                CompetitionId = m.CompetitionId,
                EventId = m.Competition != null ? m.Competition.EventId : null,
                CreatedAt = m.CreatedAt,
                SwimmerName = (m.Swimmer.LastName + " " + m.Swimmer.FirstName).Trim(),
                ResultLabel = m.ResultRecord != null
                    ? m.ResultRecord.Style.Name + " " + m.ResultRecord.Distance + " · "
                      + m.ResultRecord.Competition.Date
                    : null,
                CompetitionName = m.Competition != null ? m.Competition.Name : null,
                CompetitionDate = m.Competition != null ? m.Competition.Date : null,
                ModerationState = m.ModerationState,
            })
            .ToListAsync();

        // 6. Реакции: ❤ по медиа юзера и 🎉 по заплывам сезона (счётчик + мой флаг).
        var mediaIds = media.Select(m => m.Id).ToList();
        if (mediaIds.Count > 0)
        {
            var likes = await _db.UserReactions
                .AsNoTracking()
                .Where(x => x.Kind == "like" && x.MediaId != null && mediaIds.Contains(x.MediaId.Value))
                .GroupBy(x => x.MediaId!.Value)
                .Select(g => new { MediaId = g.Key, Count = g.Count(), Mine = g.Any(x => x.UserId == userId) })
                .ToListAsync();
            var likesById = likes.ToDictionary(l => l.MediaId);
            foreach (var m in media)
            {
                if (!likesById.TryGetValue(m.Id, out var l)) continue;
                m.LikesCount = l.Count;
                m.MyLike = l.Mine;
            }
        }

        if (resultIds.Count > 0)
        {
            var cheers = await _db.UserReactions
                .AsNoTracking()
                .Where(x => x.Kind == "congrats" && x.ResultId != null && resultIds.Contains(x.ResultId.Value))
                .GroupBy(x => x.ResultId!.Value)
                .Select(g => new { ResultId = g.Key, Count = g.Count(), Mine = g.Any(x => x.UserId == userId) })
                .ToListAsync();
            var cheersById = cheers.ToDictionary(c => c.ResultId);
            foreach (var s in swims)
            {
                if (!cheersById.TryGetValue(s.ResultId, out var c)) continue;
                s.CongratsCount = c.Count;
                s.MyCheer = c.Mine;
            }
        }

        // 7. Раскладка медиа: к заплыву (в строки), к соревнованию, свободные (Unlinked).
        var byResult = media.Where(m => m.Level == "result" && m.ResultId != null)
            .ToLookup(m => m.ResultId!.Value);
        foreach (var s in swims)
            s.Media = byResult[s.ResultId].ToList();

        response.CompetitionMedia = media.Where(m => m.Level == "competition").ToList();
        response.UnlinkedMedia = media.Where(m => m.Level == "swimmer").ToList();

        return response;
    }
}
