using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Один запрос пробы: PDF промежуточных ОДНОЙ дисциплины loglig, разобранный до «есть ли хоть один пловец с отрезками».
/// Реализация — в Swimm.Parsing (разбор PDF там). Сеть, таймаут, отказ потолка и 429 бросают исключение; «PDF у loglig нет»
/// — не исключение, а <see cref="LogligSplitProbeStep.PdfMissing"/>. Целевая пометка запроса — забота вызывающего.
/// </summary>
public interface ILogligSplitProbeSource
{
    Task<LogligSplitProbeStep> ProbeDisciplineAsync(int logligId, int disciplineId, CancellationToken ct = default);
}
