using System.Text.Json.Serialization;

namespace Swimm.Application.Dtos;

/// <summary>Страна в фильтре витрины: код alpha-3, название и число дней соревнований под ней.</summary>
public sealed record CompetitionCountryDto(
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("competitions")] int Competitions);
