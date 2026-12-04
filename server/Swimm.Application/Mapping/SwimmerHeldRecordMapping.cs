using Swimm.Application.Dtos;
using Swimm.Domain;

namespace Swimm.Application.Mapping;

/// <summary>
/// Официальный рекорд пловца (<see cref="HeldRecordRow"/>) → <see cref="SwimmerHeldRecordDto"/>.
/// Один маппинг на профиль (<c>records</c> + <c>recordsHeld</c>) и на <c>GET /api/swimmers/{id}/records</c>:
/// список и счётчик обязаны совпадать, а две копии маппинга со временем разошлись бы полями.
/// </summary>
public static class SwimmerHeldRecordMapping
{
    /// <summary>
    /// Класс бейджа — зеркало клиентского <c>recordKindOf</c> (club-record-wall.tsx): мировой
    /// живёт в <c>RegionType</c>, поэтому проверяется первым; затем мастерс; открытая
    /// категория — национальный (золото); остальное — возрастной.
    /// </summary>
    public static string KindOf(string regionType, string category) =>
        regionType == "world" ? "world"
        : category == "masters" ? "masters"
        : category == "open" ? "national"
        : "age";

    /// <summary>Ступень для надписи бейджа («age 12», «masters 45-49», «open»); разбирает её
    /// клиентский <c>recordBadgeStep</c>.</summary>
    public static string ScopeOf(string category, string ageKey) =>
        string.IsNullOrWhiteSpace(ageKey) ? category : $"{category} {ageKey}";

    /// <summary>
    /// Сезон установления рекорда (решение Влада 04.12.2026, docs/swimmer-achievements-tile.md):
    /// дата соревнования, найденного <see cref="RecordMeetMatcher"/>; соревнования нет — дата
    /// справочника, только когда она строго <c>dd/MM/yyyy</c> (в базе живут и «7/27/2024», и
    /// строки вне любого формата — их не угадываем). Иначе null: рекорд считается лишь «за всё время».
    /// </summary>
    public static int? SeasonOf(RecordMeet? meet, string? recordDate)
    {
        if (meet?.Date is DateTime d) return SeasonMath.StartYearOf(d);
        return DateTime.TryParseExact(recordDate?.Trim(), "dd/MM/yyyy",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed)
            ? SeasonMath.StartYearOf(parsed)
            : null;
    }

    public static List<SwimmerHeldRecordDto> ToDtos(IEnumerable<HeldRecordRow> rows) =>
        rows.Select(ToDto).ToList();

    public static SwimmerHeldRecordDto ToDto(HeldRecordRow r) => new()
    {
        Kind = KindOf(r.RegionType, r.Category),
        Scope = ScopeOf(r.Category, r.AgeKey),
        RegionType = r.RegionType,
        RegionCode = r.RegionCode,
        Category = r.Category,
        AgeKey = r.AgeKey,
        Gender = r.Gender,
        PoolType = r.PoolType,
        Stroke = r.Style,
        // Справочник пишет «200m», протокол — «200». Клиент рисует дистанцию одной
        // плитой для обоих источников, поэтому «m» снимаем здесь — та же нормализация,
        // что в SeasonAggregator.DisciplineKey.
        Distance = r.Distance.TrimEnd('m', 'M'),
        Time = r.Time,
        Date = r.RecordDate,
        Season = SeasonOf(r.Meet, r.RecordDate),
        // И11: время рекорда несёт признак качества (Sys_RecordIssues).
        Quality = r.IssueReason is null
            ? null
            : new SwimQualityDto { Kind = "record", Reason = r.IssueReason },
        RelayLeadOff = r.RelayLeadOff,
        RelayTeam = r.RelayTeam,
        RelayHolders = r.RelayHolders,
        Meet = r.Meet is null
            ? null
            : new SwimmerHeldRecordMeetDto
            {
                CompetitionId = r.Meet.CompetitionId,
                EventId = r.Meet.EventId,
                Name = r.Meet.Name,
                IsChampionship = r.Meet.IsChampionship,
                ResultId = r.Meet.ResultId,
            },
        WorldRecord = r.WorldRecord is null
            ? null
            : new SwimmerWorldRecordDto
            {
                Kind = r.WorldRecord.Kind,
                Band = r.WorldRecord.Band,
                Time = r.WorldRecord.Time,
                Date = r.WorldRecord.Date,
                Holder = r.WorldRecord.Holder,
                CountryCode = r.WorldRecord.HolderCountry,
                Quality = r.WorldRecord.IssueReason is null
                    ? null
                    : new SwimQualityDto { Kind = "record", Reason = r.WorldRecord.IssueReason },
            },
    };
}
