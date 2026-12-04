using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Публичные заплывы ОДНОГО пловца строками карточки соревнования (<see cref="SwimCardDto"/>) —
/// для попапов плиток шапки страницы пловца (docs/plans/swimmer-hero-kpi-api.md).
/// Тот же запрос строк, что у My media (<see cref="IMySwimsRepository"/>), но без медиа и
/// реакций и через read-контекст: страница открыта всем.
/// </summary>
public interface ISwimCardsRepository
{
    /// <param name="season">Стартовый год сезона; null — вся карьера.</param>
    /// <param name="medalsOnly">Только строки с медалью — по единому правилу <c>MedalRule</c>,
    /// тому же, которым считает медали сводка страницы.</param>
    Task<List<SwimCardDto>> GetSwimmerSwimsAsync(int swimmerId, int? season, bool medalsOnly);
}
