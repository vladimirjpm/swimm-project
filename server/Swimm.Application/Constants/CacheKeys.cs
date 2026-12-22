namespace Swimm.Application.Constants;

/// <summary>Начала ключей кэша, которые знает не только тот, кто кладёт запись.</summary>
public static class CacheKeys
{
    /// <summary>
    /// Лидеры сезона для страниц клубов: <c>club-season-leaders:{сезон}:{бассейн|all}:{начало}-{конец}</c>.
    /// Кладёт <c>ClubPublicRepository</c>, следит за наличием прогрев (<c>SeasonLeadersKeeper</c>).
    /// </summary>
    public const string ClubSeasonLeaders = "club-season-leaders:";
}
