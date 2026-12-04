using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Domain;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Repositories.SwimCards;

/// <summary>
/// Публичные заплывы пловца (<see cref="ISwimCardsRepository"/>): общий <see cref="SwimCardsQuery"/>
/// под read-контекстом. Кэш ответа — в контроллере (<c>CachedJson</c>), метки таблиц ставятся сами.
/// </summary>
public class SwimCardsRepository : ISwimCardsRepository
{
    private readonly SwimmReadDbContext _read;
    private readonly ISeasonBestRepository _seasonBest;

    public SwimCardsRepository(SwimmReadDbContext read, ISeasonBestRepository seasonBest)
    {
        _read = read;
        _seasonBest = seasonBest;
    }

    public async Task<List<SwimCardDto>> GetSwimmerSwimsAsync(int swimmerId, int? season, bool medalsOnly)
    {
        if (swimmerId <= 0) return [];

        // Отбор медалей — ДО донасыщения PB/SB: попапу Medals не нужна вся карьера.
        Func<SwimCardDto, bool>? keep = medalsOnly ? IsMedal : null;
        return await SwimCardsQuery.LoadAsync(_read, _seasonBest, [swimmerId], season, keep);
    }

    /// <summary>Единое правило медали (<see cref="MedalRule"/>) — им же считает сводка страницы.</summary>
    public static bool IsMedal(SwimCardDto s) =>
        MedalRule.IsMedal(s.IsAward, s.TimeFail, s.HeatType, s.Round, s.Place);
}
