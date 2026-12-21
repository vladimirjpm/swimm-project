using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Календарь сезона для главной <c>/competitions</c> (docs/plans/competitions-home-plan.md, Б1).
/// Правила сборки — <c>CompetitionCalendarBuilder</c>; здесь только чтение из базы.
/// </summary>
public interface ICompetitionCalendarRepository
{
    /// <param name="season">Год начала сезона (сентябрь–август).</param>
    /// <param name="today">«Сегодня» по Asia/Jerusalem — от него статусы live/upcoming/done.</param>
    Task<CompetitionCalendarDto> GetSeasonAsync(int season, DateOnly today, CancellationToken ct = default,
        string? countryKey = null);

    /// <summary>
    /// Страны, у которых на витрине есть соревнования, — для фильтра страны. Своя страна (Израиль)
    /// есть всегда и стоит первой; дни без страны считаются израильскими (<c>CountryScope</c>).
    /// </summary>
    Task<IReadOnlyList<CompetitionCountryDto>> GetCountriesAsync(CancellationToken ct = default);
}
