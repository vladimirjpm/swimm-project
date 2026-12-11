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

    /// <summary>
    /// То же без строк, которые человек принял «как есть» на /Admin/Health (источник не обновит
    /// никогда — NED 4×50 в/с ж: NR 2009, WR 2020). Это и есть «ждём источник» для строки состояния
    /// дашборда и пробы ожидающих (решение Влада 11.12.2026): давние отставания в «ждём» не входят.
    /// </summary>
    Task<IReadOnlyList<CountryRecordBehindWorldDto>> ListWaitingAsync(CancellationToken ct = default) => ListAsync(ct);
}
