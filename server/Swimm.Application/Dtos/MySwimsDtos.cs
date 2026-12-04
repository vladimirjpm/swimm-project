using System.Text.Json.Serialization;

namespace Swimm.Application.Dtos;

/* DTO страницы «My media v3» (swim-centric): GET /api/me/swims.
   Группировку по соревнованию и фильтры (кроме сезона) делает клиент —
   объём одного сезона favorite-пловцов мал. */

public class MySwimsResponseDto
{
    /// <summary>Favorite-пловцы юзера (чипы), primary первым.</summary>
    [JsonPropertyName("swimmers")]
    public List<MySwimmerDto> Swimmers { get; set; } = new();

    /// <summary>Сезоны, где у пловцов есть результаты (стартовые годы, по убыванию).</summary>
    [JsonPropertyName("seasons")]
    public List<int> Seasons { get; set; } = new();

    /// <summary>Показаны все сезоны сразу (пункт «All» селектора), а не один.</summary>
    [JsonPropertyName("all_seasons")]
    public bool AllSeasons { get; set; }

    /// <summary>Выбранный сезон (стартовый год, сентябрь–август).</summary>
    [JsonPropertyName("season")]
    public int Season { get; set; }

    [JsonPropertyName("swims")]
    public List<MySwimDto> Swims { get; set; } = new();

    /// <summary>Медиа уровня «соревнование» (📎 в шапке группы) — все сезоны, клиент фильтрует по competition_id.</summary>
    [JsonPropertyName("competition_media")]
    public List<UserMediaDto> CompetitionMedia { get; set; } = new();

    /// <summary>Медиа уровня «пловец» — секция Unlinked.</summary>
    [JsonPropertyName("unlinked_media")]
    public List<UserMediaDto> UnlinkedMedia { get; set; } = new();
}

public class MySwimmerDto
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("is_primary")]
    public bool IsPrimary { get; set; }
}

/// <summary>Строка My media: общий <see cref="SwimCardDto"/> плюс медиа и реакции юзера.</summary>
public class MySwimDto : SwimCardDto
{
    [JsonPropertyName("congrats_count")]
    public int CongratsCount { get; set; }

    [JsonPropertyName("my_cheer")]
    public bool MyCheer { get; set; }

    /// <summary>Медиа юзера, привязанные к этому заплыву (видео и фото).</summary>
    [JsonPropertyName("media")]
    public List<UserMediaDto> Media { get; set; } = new();
}
