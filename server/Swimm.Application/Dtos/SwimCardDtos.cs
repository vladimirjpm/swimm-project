using System.Text.Json.Serialization;

namespace Swimm.Application.Dtos;

/// <summary>
/// Заплыв пловца строкой карточки соревнования — общий формат My media (<see cref="MySwimDto"/>)
/// и публичных заплывов пловца (<c>GET /api/swimmers/{id}/swims</c>, попапы плиток шапки).
/// Здесь всё, что видно на строке, без медиа и реакций юзера: их добавляет только My media.
/// Строки собирает один запрос (<c>SwimCardsQuery</c> в Infrastructure) — двух способов
/// посчитать PB/SB/медаль для одной и той же строки быть не должно.
/// Контракт для клиента — docs/plans/swimmer-hero-kpi-api.md.
/// </summary>
public class SwimCardDto
{
    [JsonPropertyName("result_id")]
    public long ResultId { get; set; }

    [JsonPropertyName("swimmer_id")]
    public int SwimmerId { get; set; }

    /// <summary>
    /// Клуб строки результата (Results.ClubId) — клуб пловца НА МОМЕНТ ЗАПЛЫВА, а не нынешний
    /// из карточки пловца: после перехода логотип в шапке старой карточки остаётся прежним.
    /// У эстафеты это клуб команды. Нужен для логотипа рядом с именем в шапке карточки My media.
    /// </summary>
    [JsonPropertyName("club_id")]
    public int ClubId { get; set; }

    /// <summary>Название клуба — ивритское (Club.Name): названия на витрине по умолчанию на иврите.</summary>
    [JsonPropertyName("club_name")]
    public string ClubName { get; set; } = string.Empty;

    [JsonPropertyName("competition_id")]
    public int CompetitionId { get; set; }

    /// <summary>Событие многодневки (Competition.EventId); null — однодневное соревнование.</summary>
    [JsonPropertyName("event_id")]
    public int? EventId { get; set; }

    [JsonPropertyName("competition_name")]
    public string CompetitionName { get; set; } = string.Empty;

    /// <summary>dd/MM/yyyy (как у Competition.Date).</summary>
    [JsonPropertyName("competition_date")]
    public string CompetitionDate { get; set; } = string.Empty;

    [JsonPropertyName("pool_type")]
    public string PoolType { get; set; } = string.Empty;

    /// <summary>Канонический таб соревнования (CompetitionCategories.Canonical) — для плитки в шапке карточки.</summary>
    [JsonPropertyName("category")]
    public string? Category { get; set; }

    /// <summary>Чемпионат Израиля (ручной флаг Competition.IsChampionship) — кубок в плитке.</summary>
    [JsonPropertyName("is_championship")]
    public bool IsChampionship { get; set; }

    /// <summary>
    /// Публичный адрес значка серии турнира (серия дня — Competition.SeriesPart.Series), собран
    /// через <see cref="SeriesEmblemDto.PublicUrl"/>. null — день не привязан к серии или у серии
    /// нет значка (обычное состояние). Нужен обложке YouTube в My media.
    /// </summary>
    [JsonPropertyName("emblem_url")]
    public string? EmblemUrl { get; set; }

    /// <summary>Пол ПЛОВЦА (Results.Gender — фоллбек): ключ ступени рекорда и season best.</summary>
    [JsonPropertyName("gender")]
    public string Gender { get; set; } = string.Empty;

    /// <summary>Год рождения — ось возраста для ступени рекорда (RecordAgeAxis).</summary>
    [JsonPropertyName("birth_year")]
    public int? BirthYear { get; set; }

    /// <summary>Возраст события из протокола («45», «13») — та же роль, что у ResultDto.event_style_age.</summary>
    [JsonPropertyName("event_style_age")]
    public string EventStyleAge { get; set; } = string.Empty;

    /// <summary>ISO-дата заплыва (день многодневного может отличаться от даты соревнования).</summary>
    [JsonPropertyName("date")]
    public string Date { get; set; } = string.Empty;

    [JsonPropertyName("distance")]
    public string Distance { get; set; } = string.Empty;

    [JsonPropertyName("style")]
    public string Style { get; set; } = string.Empty;

    [JsonPropertyName("style_id")]
    public int StyleId { get; set; }

    [JsonPropertyName("is_relay")]
    public bool IsRelay { get; set; }

    /// <summary>Внутреннее — для донасыщения членства эстафеты; наружу не сериализуется.</summary>
    [JsonIgnore]
    public int? RelayId { get; set; }

    /// <summary>
    /// SwimmerId всех ног эстафеты (для эстафет). Клиент матчит чип-фильтр и счётчики по
    /// членству, т.к. строка эстафеты привязана к одному «владельцу», но принадлежит всем.
    /// У индивидуальных заплывов пусто.
    /// </summary>
    [JsonPropertyName("member_swimmer_ids")]
    public List<int> MemberSwimmerIds { get; set; } = new();

    /// <summary>
    /// Место, КАК НАПЕЧАТАНО в протоколе — включая предварительные заплывы: пловцу важно
    /// видеть, что утром он был первым. Медаль из этого числа выводить нельзя, для неё есть
    /// <see cref="IsAward"/>.
    /// </summary>
    [JsonPropertyName("place")]
    public int? Place { get; set; }

    /// <summary>Тип заплыва (`prelim` / `final` / …) — пометка `[prelim]` у места и вход
    /// правила медали (`HelperResults.isMedalPlace`).</summary>
    [JsonPropertyName("heat_type")]
    public string? HeatType { get; set; }

    /// <summary>Раунд (`final-open` = секция «כללי» без возрастной категории) — вход того же
    /// правила: за «כללי» медалей не дают (Р43).</summary>
    [JsonPropertyName("round")]
    public string? Round { get; set; }

    /// <summary>Соревнование вообще вручает медали (`Competition.IsAward`) — вход того же
    /// правила: на лиге мест 1–3 сколько угодно, а наград нет.</summary>
    [JsonPropertyName("is_award")]
    public bool IsAward { get; set; }

    [JsonPropertyName("points")]
    public int Points { get; set; }

    [JsonPropertyName("time")]
    public string Time { get; set; } = string.Empty;

    /// <summary>Инвариант И11: DTO со временем несёт и качество. null — заплыв в порядке.</summary>
    [JsonPropertyName("suspect_reason")]
    public string? SuspectReason { get; set; }

    [JsonPropertyName("time_fail")]
    public bool TimeFail { get; set; }

    /// <summary>Пометка протокола у строки без времени: NS/DNS (не стартовал), DQ…, DNF. Без неё
    /// витрина писала «DSQ» и неявке (Сабина ברנצב, 100 вольным 24.10.2026).</summary>
    [JsonPropertyName("time_fail_note")]
    public string? TimeFailNote { get; set; }

    /// <summary>Личный рекорд: лучшее время пловца за всё время на (стиль, дистанция, бассейн), индивидуальные
    /// заплывы; помеченные SuspectReason (Р76) его не получают и в эталон не входят.</summary>
    [JsonPropertyName("is_pb")]
    public bool IsPb { get; set; }

    /// <summary>SB по общему правилу продукта: быстрейший в стране в сезоне на своей ступени (peers &gt;= 2),
    /// тот же эталон, что /api/season-best/table. Может стоять вместе с IsPb — чип выбирает клиент (SB сильнее).</summary>
    [JsonPropertyName("is_sb")]
    public bool IsSb { get; set; }
}

/// <summary>Ответ <c>GET /api/swimmers/{id}/swims</c>.</summary>
public class SwimmerSwimsResponseDto
{
    [JsonPropertyName("swimmer_id")]
    public int SwimmerId { get; set; }

    /// <summary>Стартовый год сезона (2025 → 2025/26); null — вся карьера (<c>?season=all</c>)
    /// или у пловца нет заплывов.</summary>
    [JsonPropertyName("season")]
    public int? Season { get; set; }

    /// <summary>Запрошены только строки с медалью (<c>?medals=true</c>).</summary>
    [JsonPropertyName("medals_only")]
    public bool MedalsOnly { get; set; }

    /// <summary>Свежие сверху (дата заплыва ↓, затем id строки).</summary>
    [JsonPropertyName("swims")]
    public List<SwimCardDto> Swims { get; set; } = new();
}
