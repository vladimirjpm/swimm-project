using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Национальные рекорды, медленнее мирового своего же пловца (правило
/// <see cref="Swimm.Application.Mapping.CountryRecordBehindOwnWorld"/>). Один источник для
/// проверки данных <c>records.country-slower-than-own-wr</c> и списка на /Admin/Import.
/// </summary>
public interface ICountryRecordsBehindWorldQuery
{
    Task<IReadOnlyList<CountryRecordBehindWorldDto>> ListAsync(CancellationToken ct = default);
}
