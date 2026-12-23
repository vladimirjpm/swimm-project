namespace Swimm.Application.Constants;

/// <summary>Ключи кэша, которые знает не только тот, кто кладёт запись: собирать и узнавать — только здесь.</summary>
public static class CacheKeys
{
    /// <summary>Начало ключа лидеров сезона для страниц клубов (см. <see cref="ClubSeasonLeadersKey"/>).</summary>
    public const string ClubSeasonLeaders = "club-season-leaders:";

    /// <summary>Место бассейна в ключе, когда фильтра бассейна нет.</summary>
    private const string AllPools = "all";

    /// <summary>
    /// Ключ лидеров сезона: <c>club-season-leaders:{сезон}:{бассейн|all}:{начало}-{конец}</c>.
    /// Кладёт <c>ClubPublicRepository</c>, следит за наличием прогрев (<c>SeasonLeadersKeeper</c>).
    /// </summary>
    public static string ClubSeasonLeadersKey(int seasonYear, string? pool, DateTime start, DateTime endExclusive) =>
        $"{ClubSeasonLeaders}{seasonYear}:{pool ?? AllPools}:{start:yyyyMMdd}-{endExclusive:yyyyMMdd}";

    /// <summary>Запись лидеров сезона без фильтра бассейна — её берут обзор клуба и season best.</summary>
    public static bool IsClubSeasonLeadersAllPools(string key) =>
        key.StartsWith(ClubSeasonLeaders, StringComparison.Ordinal)
        && key.AsSpan(ClubSeasonLeaders.Length).ToString().Split(':') is [_, AllPools, ..];
}
