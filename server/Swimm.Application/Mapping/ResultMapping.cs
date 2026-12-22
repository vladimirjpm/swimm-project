using Swimm.Application.Constants;
using System.Linq.Expressions;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;

namespace Swimm.Application.Mapping;

/// <summary>
/// Единая проекция результата заплыва в DTO.
/// Это <see cref="Expression"/>, а не обычная функция, — чтобы EF Core транслировал её
/// в SQL (JOIN на справочники) внутри <c>.Select(...)</c>, без загрузки сущностей в память.
/// </summary>
public static class ResultMapping
{
    public static readonly Expression<Func<ResultRecord, ResultDto>> ToDto = r => new ResultDto
    {
        Id = r.Id,
        // Флаг атлета в UI: страна пловца → страна результата (сборная из протокола,
        // напр. Uruguay на Маккабиаде) → страна соревнования (легаси-фоллбек).
        Country = r.Swimmer.Country != null ? r.Swimmer.Country.CountryCode
            : r.Country != null ? r.Country.CountryCode
            : r.Competition.Country != null ? r.Competition.Country.CountryCode : "",
        CompetitionName = r.Competition.Name,
        IsMasters = r.Competition.IsMasters,
        IsAward = r.Competition.IsAward,
        IsChampionship = r.Competition.IsChampionship,
        ShowCombineAllResults = r.Competition.ShowCombineAllResults,
        AgeGroup = r.AgeGroup,
        Date = r.Competition.Date,
        EventId = r.Competition.EventId,
        CompetitionId = r.CompetitionId,
        EventName = r.Competition.Event != null ? r.Competition.Event.Name : null,
        DayNumber = r.Competition.DayNumber,
        SubName = r.Competition.SubName,
        // Event ОТЛОЖЕН: в БД не хранится — остаётся пустым (см. ResultDto.Event).
        StyleName = r.Style.Name,
        Distance = r.Distance,
        Gender = r.Gender,
        EventStyleAge = r.EventStyleAge,
        EventCategory = r.EventCategory,
        HeatType = r.HeatType,
        Round = r.Round,
        SuspectReason = r.SuspectReason,
        // Наружу едет КУРС (25m | 50m | openwater), а не длина бассейна: у открытой воды длины
        // нет, и пустой pool_type клиент принял бы за «бассейн неизвестен». Инлайн, а не
        // WaterKinds.Course(...) — выражение транслируется в SQL.
        PoolType = r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType,
        Position = r.Position,
        PositionAgeGroup = r.PositionAgeGroup,
        CombinedPlace = r.CombinedPlace,
        // Очки не считаются здесь: шкала правила — это JOIN на Entries, в SQL-проекцию его
        // тянуть незачем. Проекция несёт лишь Id правила, а очки проставляются в памяти
        // (ResultRepository.ApplyClubPoints) — правил единицы, страница максимум 500 строк.
        PointRuleClubsId = r.Competition.PointRuleClubsId,
        CompetitionCountryId = r.Competition.CountryId,
        CompetitionCountry = r.Competition.Country != null ? r.Competition.Country.CountryCode : null,
        SeriesPoints = r.SeriesPoints,
        IsBestResult = r.IsBestResult,
        BestTimeMs = r.BestTimeMs,
        Heat = r.Heat,
        Lane = r.Lane,
        SwimmerId = r.SwimmerId,
        LastName = r.Swimmer.LastName,
        FirstName = r.Swimmer.FirstName,
        LastNameEn = r.Swimmer.LastNameEn,
        FirstNameEn = r.Swimmer.FirstNameEn,
        BirthYear = r.Swimmer.BirthYear,
        ClubId = r.ClubId,
        // Клуб как напечатан в протоколе (Р97): строка помнит прежнее название клуба — его и
        // показываем, текущее — подсказкой «now: …». EF переводит в LEFT JOIN на ClubNames.
        ClubName = r.ClubName != null ? r.ClubName.Name : r.Club.Name,
        ClubNameEn = r.ClubName != null ? r.ClubName.NameEn : r.Club.NameEn,
        ClubNameNow = r.ClubName != null ? r.Club.Name : null,
        TimeMillisecond = r.TimeMillisecond,
        TimeOriginal = r.TimeOriginal,
        TimeSplit = r.TimeSplit,
        TimeFail = r.TimeFail,
        TimeFailNote = r.TimeFailNote,
        // Пара-очки наружу как FINA не отдаём (Р67): клиент сам сравнивает эти очки (лучший у
        // клуба, личная полоса) — 0 плюс флаг, по которому строка пишет «para» вместо числа.
        InternationalPoints = r.IsParaPoints ? 0 : r.InternationalPoints,
        ParaPoints = r.IsParaPoints,
        Note = r.Note,
        IsRelay = r.RelayId != null,
        RelayTeamName = r.Relay != null ? r.Relay.TeamName : null,
        RelaySwimmersName = r.Relay != null ? r.Relay.SwimmersName : null,
        // Членство ног — для клиентских скоупов my/favorites (docs/relays.md: матчить
        // эстафету по RelayMembers, не по SwimmerId владельца строки)
        MemberSwimmerIds = r.Relay != null
            ? r.Relay.Members.Select(m => m.SwimmerId).ToList()
            : null,
        RelaySwimmers = r.Relay != null
            ? r.Relay.Members.OrderBy(m => m.LegOrder).Select(m => new RelaySwimmerDto
            {
                Order = m.LegOrder,
                SwimmerId = m.SwimmerId,
                LastName = m.Swimmer.LastName,
                FirstName = m.Swimmer.FirstName,
                LastNameEn = m.Swimmer.LastNameEn,
                FirstNameEn = m.Swimmer.FirstNameEn,
                BirthYear = m.Swimmer.BirthYear,
                SplitTime = m.SplitTime,
            }).ToList()
            : null,
        Gallery = r.Gallery != null
            ? r.Gallery.Items.Select(i => new GalleryItemDto
            {
                Type = i.Type,
                SourceType = i.SourceType,
                Url = i.Url,
                Code = i.Code
            }).ToList()
            : null
    };
}
