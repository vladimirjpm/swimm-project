using System.Text.Json.Serialization;

namespace Swimm.Application.Dtos;

/// <summary>
/// Страница строк протокола — ответ <c>/api/results</c> и <c>/api/hub-groups/{slug}/results</c>. Раньше был
/// анонимным объектом; тип нужен реестру наших выводов (<c>DerivedFieldRules</c>, З3б), чтобы тест сверял пути с
/// настоящими полями. Имена и порядок полей — прежние, JSON тот же байт-в-байт.
/// </summary>
public sealed record ResultsPageDto(
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("pageSize")] int PageSize,
    [property: JsonPropertyName("hasMore")] bool HasMore,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("data")] IReadOnlyList<ResultDto> Data);
