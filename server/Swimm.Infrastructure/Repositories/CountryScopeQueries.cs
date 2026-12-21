using Swimm.Application.Constants;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Repositories;

/// <summary>
/// Отбор по стране соревнования для запросов EF — правило <see cref="CountryScope"/> в SQL:
/// своя страна = ISR или страна не задана.
/// </summary>
internal static class CountryScopeQueries
{
    /// <param name="key">Ключ <see cref="CountryScope.Key"/>: null — без отбора.</param>
    public static IQueryable<ResultRecord> InCountry(this IQueryable<ResultRecord> query, string? key)
    {
        if (key is null) return query;
        return CountryScope.IsHome(key)
            ? query.Where(r => r.Competition.Country == null || r.Competition.Country.CountryCode == CountryCodes.Israel)
            : query.Where(r => r.Competition.Country != null && r.Competition.Country.CountryCode == key);
    }

    /// <summary>Только свои соревнования — для списков, которые по смыслу израильские.</summary>
    public static IQueryable<ResultRecord> HomeCompetitions(this IQueryable<ResultRecord> query) =>
        query.InCountry(CountryCodes.Israel);

    public static IQueryable<Competition> InCountry(this IQueryable<Competition> query, string? key)
    {
        if (key is null) return query;
        return CountryScope.IsHome(key)
            ? query.Where(c => c.Country == null || c.Country.CountryCode == CountryCodes.Israel)
            : query.Where(c => c.Country != null && c.Country.CountryCode == key);
    }
}
