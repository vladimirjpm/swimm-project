using Microsoft.EntityFrameworkCore;
using Swimm.Application.Constants;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// «Своя» страна в идентификаторах справочника <c>Countries</c> — для мест, которым нужна страна
/// соревнования числом, а не кодом (подбор правила очков, <see cref="CompetitionRuleResolver"/>).
/// У большинства израильских дней страна в базе не задана; по правилу витрины (Р142 п. 7,
/// <see cref="CountryScope"/>) «не задана» значит «своя».
/// </summary>
public static class HomeCountry
{
    /// <summary>Id своей страны; null — в справочнике её нет (чистая база, тесты).</summary>
    public static Task<int?> IdAsync(IQueryable<Country> countries, CancellationToken ct = default) =>
        countries.Where(c => c.CountryCode == CountryCodes.Israel).Select(c => (int?)c.Id).FirstOrDefaultAsync(ct);

    /// <summary>Действующая страна соревнования: заданная, иначе своя.</summary>
    public static int? Effective(int? competitionCountryId, int? homeCountryId) => competitionCountryId ?? homeCountryId;
}
