using System.Text.Json.Serialization;

namespace Swimm.Application.Dtos;

/// <summary>
/// Элемент списка источников для клиентского DDL: одно многодневное событие ИЛИ
/// одно однодневное соревнование. Многодневное событие сворачивается в ОДНУ запись.
/// </summary>
public sealed class CompetitionSourceDto
{
    /// <summary>"event" — многодневное событие; "competition" — однодневное соревнование.</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; init; } = "competition";

    /// <summary>EventId (для kind=event) либо CompetitionId (для kind=competition).</summary>
    [JsonPropertyName("id")]
    public int Id { get; init; }

    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>Дата (для события — первого дня), dd/MM/yyyy.</summary>
    [JsonPropertyName("date")]
    public string Date { get; init; } = string.Empty;

    /// <summary>Дата последнего дня события (null для однодневных и одно­дневных событий).</summary>
    [JsonPropertyName("date_end")]
    public string? DateEnd { get; init; }

    [JsonPropertyName("pool_type")]
    public string PoolType { get; init; } = string.Empty;

    /// <summary>Страна соревнования (alpha-3); пусто — не задана, то есть своя (CountryScope).
    /// У события с днями разных стран — тоже пусто: одной страны у него нет. По ней клиент выбирает,
    /// чьи рекорды показать над таблицей результатов.</summary>
    [JsonPropertyName("country")]
    public string Country { get; init; } = string.Empty;

    [JsonPropertyName("is_masters")]
    public bool IsMasters { get; init; }

    [JsonPropertyName("is_award")]
    public bool IsAward { get; init; }

    /// <summary>Чемпионат Израиля (ручной флаг Competition.IsChampionship; у события — хотя бы
    /// один день). Клиент рисует 🏆 и фильтрует по нему в селекторе соревнования.</summary>
    [JsonPropertyName("is_championship")]
    public bool IsChampionship { get; init; }

    /// <summary>
    /// Адрес значка серии турнира (<c>/api/series-emblems/{id}/{sha256}</c>); null — у соревнования нет
    /// серии или у серии нет значка. Плитка шапки (CompetitionTile) тогда рисует значок сезона.
    /// </summary>
    [JsonPropertyName("emblem_url")]
    public string? EmblemUrl { get; init; }

    [JsonPropertyName("show_combine_all_results")]
    public bool ShowCombineAllResults { get; init; }

    /// <summary>Канонический таб селектора: "kids8_11" (Kids 8–11) | "young11_14" (Young 11–14) |
    /// "juniors" (Juniors/נוער) | "adults" (Adults/בוגרים) | "masters" | null.
    /// Из реального членства (CategoryCompetitions): masters (is_masters/results-masters) >
    /// results-kids-team > results-youth-team > results-junior-results > results-main. null — ни в одной из
    /// канонических (кастомная категория или без категории): клиент показывает такое
    /// соревнование в «All» и в табах кастомных категорий по <see cref="Categories"/>.</summary>
    [JsonPropertyName("category")]
    public string? Category { get; init; }

    /// <summary>Полное членство — сырые Category.Key (включая кастомные вроде
    /// result-maccabiah); у событий — объединение по всем дням.</summary>
    [JsonPropertyName("categories")]
    public IReadOnlyList<string> Categories { get; init; } = [];

    /// <summary>Статус по датам: "live" (идёт сегодня) | "upcoming" (в будущем) | "done".</summary>
    [JsonPropertyName("status")]
    public string Status { get; init; } = "done";

    [JsonPropertyName("day_count")]
    public int DayCount { get; init; }

    /// <summary>Даты дней (dd/MM/yyyy, по возрастанию): для события — все дни, для однодневного —
    /// одна. В paged-режиме клиент берёт опции фильтра по дню отсюда (страница их не покрывает).</summary>
    [JsonPropertyName("day_dates")]
    public IReadOnlyList<string> DayDates { get; init; } = [];

    /// <summary>Id соревнований-дней (Competitions.Id) по порядку дней: для события — все дни,
    /// для однодневного — он сам. Нужен клиенту, чтобы адрес ДНЯ (<c>/competitions/{dayId}</c> —
    /// из поиска, sitemap, по номеру isr.org.il) открывал всё событие, а не один день:
    /// день 1 чемпионата 6594 — это 43 строки из 3968, и это читалось как «не хватает
    /// заплывов» (08.11.2026).</summary>
    [JsonPropertyName("day_ids")]
    public IReadOnlyList<int> DayIds { get; init; } = [];

    [JsonPropertyName("result_count")]
    public int ResultCount { get; init; }

    /// <summary>
    /// «Результаты неполные» (Р114): чего ещё нет — по-английски, подсказка чипа «Partial results».
    /// У события — видимые отметки дней одной строкой (<c>PartialResultsRule.CombineDays</c>).
    /// null — протокол полный или принят как есть.
    /// </summary>
    [JsonPropertyName("partial_results")]
    public string? PartialResults { get; init; }
}
