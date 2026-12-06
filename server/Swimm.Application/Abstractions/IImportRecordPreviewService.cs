using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// «Сколько рекордов побьёт этот файл» — считается на превью импорта, до «Применить»
/// (docs/data-integrity.md §12, Б2).
///
/// Диагноз, а не запрет: импорт не блокируется, рекорды случаются. Но десяток рекордов
/// разом почти всегда значит, что протокол разобрался неверно, и увидеть это до записи
/// в БД дешевле, чем разбирать инцидент потом.
/// </summary>
public interface IImportRecordPreviewService
{
    /// <summary>
    /// Считает по тому же JSON, который потом уйдёт в <c>ImportAsync</c> — то есть по тем
    /// самым строкам, а не по их пересказу. Не бросает: любая ошибка возвращается в
    /// <see cref="ImportRecordPreviewDto.Error"/>, потому что прибор не имеет права
    /// сорвать превью импорта.
    /// </summary>
    /// <param name="poolType">
    /// Бассейн, который превью предложит форме импорта («25m»/«50m»/«openwater»): из регламента или
    /// справочника бассейнов. В файле бассейна нет — «25m» парсера это умолчание, и без этого
    /// параметра 50-метровый старт сверялся с рекордами короткой воды (compID 485, 06.12.2026).
    /// null — бассейн не определён: считаем по файлу и говорим об этом (<see cref="ImportRecordPreviewDto.PoolAssumed"/>).
    /// </param>
    Task<ImportRecordPreviewDto> AnalyzeAsync(string resultsJson, CancellationToken ct = default, string? poolType = null);
}
