using Microsoft.EntityFrameworkCore;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// «Сколько рекордов побьёт файл» на превью импорта (docs/data-integrity.md §12, Б2).
///
/// Живой случай, ради которого проверка появилась: 200 вольным за 01:53.09 у 13-летнего.
/// Рекорд ступени 13 — 01:59.85, то есть файл «бьёт» его почти на семь секунд. Настоящий
/// рекорд редок; увидеть такое ДО «Применить» дешевле, чем разбирать инцидент потом.
/// </summary>
public class ImportRecordPreviewServiceTests
{
    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name).Options);

    private static Swimm.Domain.Entities.Record AgeRecord(string ageKey, string time, string holder = "גל כהן גרומי") => new()
    {
        RegionType = "country", RegionCode = "ISR", Category = "age", AgeKey = ageKey,
        Gender = "male", PoolType = "25m", Style = "freestyle", Distance = "200m",
        Time = time, HolderName = holder
    };

    private static string Json(string time, int birthYear = 2012, string distance = "200") => $$"""
        [{
          "competition": "מוקדמות אליפות צעירים",
          "date": "01/02/2025",
          "event_style_name": "freestyle",
          "event_style_len": "{{distance}}",
          "event_style_gender": "male",
          "pool_type": "25m",
          "position": 1, "heat": 1, "lane": 4,
          "last_name": "ורדי איתן", "first_name": "אפרים",
          "birth_year": {{birthYear}},
          "club": "מכבי ירושלים",
          "time": "{{time}}"
        }]
        """;

    [Fact]
    public async Task ImpossibleSwim_ShowsUpAsRecordBreak_WithTheRecordItBeats()
    {
        await using var db = CreateDb(nameof(ImpossibleSwim_ShowsUpAsRecordBreak_WithTheRecordItBeats));
        db.Records.Add(AgeRecord("13", "01:59.85"));
        await db.SaveChangesAsync();

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(Json("01:53.09"));

        Assert.Null(result.Error);
        Assert.Equal(1, result.Count);
        var row = Assert.Single(result.Rows);
        // Старый рекорд обязателен: «побьёт 1 рекорд» без него — цифра, которую нечем проверить.
        Assert.Equal("01:59.85", row.RecordTime);
        Assert.Equal("Age 13 record", row.Kind);
        Assert.Contains("ורדי איתן", row.SwimmerName);
        // Адрес строки в файле — по нему галочка «пометить сомнительным» попадает
        // ровно в этот заплыв (см. ImportPayloadSuspectFlags).
        Assert.Equal(0, row.RowIndex);
    }

    [Fact]
    public async Task RowIndex_PointsAtTheRightRow_WhenTheRecordBreakerIsNotFirst()
    {
        // Строка-нарушитель второй в файле: индекс обязан быть 1, иначе галочка в превью
        // пометит чужой заплыв — тихо и незаметно.
        await using var db = CreateDb(nameof(RowIndex_PointsAtTheRightRow_WhenTheRecordBreakerIsNotFirst));
        db.Records.Add(AgeRecord("13", "01:59.85"));
        await db.SaveChangesAsync();

        var json = $"[{Json("02:14.30")[1..^1]},{Json("01:53.09")[1..^1]}]";

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(json);

        var row = Assert.Single(result.Rows);
        Assert.Equal(1, row.RowIndex);
        Assert.Equal("01:53.09", row.Time);
    }

    [Fact]
    public async Task NormalSwim_BreaksNothing()
    {
        await using var db = CreateDb(nameof(NormalSwim_BreaksNothing));
        db.Records.Add(AgeRecord("13", "01:59.85"));
        await db.SaveChangesAsync();

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(Json("02:14.30"));

        Assert.Null(result.Error);
        Assert.Equal(0, result.Count);
    }

    [Fact]
    public async Task EmptyRecordsTable_SaysSoInsteadOfReportingZero()
    {
        // «Сверять не с чем» и «рекордов не побито» — разные вещи; ноль тут успокаивал бы зря.
        await using var db = CreateDb(nameof(EmptyRecordsTable_SaysSoInsteadOfReportingZero));

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(Json("01:53.09"));

        Assert.NotNull(result.Error);
        Assert.Equal(0, result.Count);
    }

    [Fact]
    public async Task BrokenJson_DoesNotThrow()
    {
        // Прибор не имеет права сорвать превью импорта.
        await using var db = CreateDb(nameof(BrokenJson_DoesNotThrow));

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync("{ это не json ");

        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task RelaysAndFailedSwims_AreIgnored()
    {
        // Эстафеты вне скоупа детектора (маппинг стилей неоднозначен), DQ/DNS рекордов не бьют.
        await using var db = CreateDb(nameof(RelaysAndFailedSwims_AreIgnored));
        db.Records.Add(AgeRecord("13", "01:59.85"));
        await db.SaveChangesAsync();

        var json = """
            [{
              "date": "01/02/2025", "event_style_name": "freestyle", "event_style_len": "200",
              "event_style_gender": "male", "pool_type": "25m",
              "last_name": "A", "first_name": "B", "birth_year": 2012, "club": "C",
              "time": "01:40.00", "is_relay": true
            },{
              "date": "01/02/2025", "event_style_name": "freestyle", "event_style_len": "200",
              "event_style_gender": "male", "pool_type": "25m",
              "last_name": "D", "first_name": "E", "birth_year": 2012, "club": "C",
              "time": "01:41.00", "time_fail": true
            }]
            """;

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(json);

        Assert.Equal(0, result.Count);
    }

    [Fact]
    public async Task RelayRecordBreak_CarriesTeamAndLegs_NotJustFirstSwimmer()
    {
        // 16862, 28.11.2026: «проплыл: רום קינן · 4X200 freestyle · 07:25.31» читалось как личный
        // заплыв. У эстафеты превью должно знать команду и состав по порядку этапов.
        await using var db = CreateDb(nameof(RelayRecordBreak_CarriesTeamAndLegs_NotJustFirstSwimmer));
        db.Records.Add(new Swimm.Domain.Entities.Record
        {
            RegionType = "country", RegionCode = "ISR", Category = "open", Gender = "male",
            PoolType = "25m", Style = "freestyle", Distance = "4X200m", Time = "07:28.94",
            HolderName = "דניאל אייכל, שון וורונקוב, שון פומברג, איתי רוזנפלד"
        });
        await db.SaveChangesAsync();

        var json = """
            [{
              "date": "28/11/2026", "event_style_name": "freestyle", "event_style_len": "4X200",
              "event_style_gender": "male", "pool_type": "25m", "position": 1, "heat": 1, "lane": 4,
              "last_name": "קינן", "first_name": "רום", "birth_year": 2008,
              "club": "אלומה עירוני הוד השרון", "time": "07:25.31", "is_relay": true,
              "relay_team_name": "אלומה עירוני הוד השרון",
              "relay_swimmers": [
                {"order": 2, "last_name": "ארז", "first_name": "מורן", "birth_year": 2007},
                {"order": 1, "last_name": "קינן", "first_name": "רום", "birth_year": 2008},
                {"order": 3, "last_name": "דרור", "first_name": "ארז", "birth_year": 2006},
                {"order": 4, "last_name": "שילר", "first_name": "יהונתן", "birth_year": 2005}
              ]
            }]
            """;

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(json);

        var row = Assert.Single(result.Rows);
        Assert.True(row.IsRelay);
        Assert.Equal("אלומה עירוני הוד השרון", row.TeamName);
        Assert.Equal("רום קינן, מורן ארז, ארז דרור, יהונתן שילר", row.RelayMembers);
    }

    [Fact]
    public async Task IndividualRecordBreak_HasNoRelayFields()
    {
        await using var db = CreateDb(nameof(IndividualRecordBreak_HasNoRelayFields));
        db.Records.Add(AgeRecord("13", "01:59.85"));
        await db.SaveChangesAsync();

        var row = Assert.Single((await new ImportRecordPreviewService(db).AnalyzeAsync(Json("01:53.09"))).Rows);

        Assert.False(row.IsRelay);
        Assert.Null(row.TeamName);
        Assert.Null(row.RelayMembers);
    }

    // compID 485 (06.12.2026): летний чемпионат в Вингейте, 50 м. В файле бассейна нет — парсер
    // пишет «25m» по умолчанию, и превью «било» рекорды короткой воды. Бассейн, предложенный
    // превью (регламент / справочник), сильнее умолчания файла.
    [Fact]
    public async Task ChosenPool_OverridesParserDefault_SoLongCourseSwimIsNotCheckedAgainstShortCourse()
    {
        await using var db = CreateDb(nameof(ChosenPool_OverridesParserDefault_SoLongCourseSwimIsNotCheckedAgainstShortCourse));
        db.Records.Add(AgeRecord("13", "01:59.85"));                 // 25 м
        var longCourse = AgeRecord("13", "01:50.00");
        longCourse.PoolType = "50m";
        db.Records.Add(longCourse);
        await db.SaveChangesAsync();

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(Json("01:53.09"), poolType: "50m");

        Assert.Null(result.Error);
        Assert.Equal(0, result.Count);
        Assert.Equal("50m", result.PoolType);
        Assert.False(result.PoolAssumed);
    }

    [Fact]
    public async Task ChosenPool_RowsCarryIt_ForTheLogligCardCheck()
    {
        await using var db = CreateDb(nameof(ChosenPool_RowsCarryIt_ForTheLogligCardCheck));
        var longCourse = AgeRecord("13", "01:59.85");
        longCourse.PoolType = "50m";
        db.Records.Add(longCourse);
        await db.SaveChangesAsync();

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(Json("01:53.09"), poolType: "50m");

        Assert.Equal("50m", Assert.Single(result.Rows).PoolType);
    }

    [Fact]
    public async Task NoChosenPool_CountsByFileDefault_AndSaysTheCountIsConditional()
    {
        await using var db = CreateDb(nameof(NoChosenPool_CountsByFileDefault_AndSaysTheCountIsConditional));
        db.Records.Add(AgeRecord("13", "01:59.85"));
        await db.SaveChangesAsync();

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(Json("01:53.09"));

        Assert.Equal(1, result.Count);
        Assert.Equal("25m", result.PoolType);
        Assert.True(result.PoolAssumed);
    }

    [Fact]
    public async Task ChosenOpenWater_SkipsPoolRecords_WithANote()
    {
        await using var db = CreateDb(nameof(ChosenOpenWater_SkipsPoolRecords_WithANote));
        db.Records.Add(AgeRecord("13", "01:59.85"));
        await db.SaveChangesAsync();

        var result = await new ImportRecordPreviewService(db).AnalyzeAsync(Json("01:53.09"), poolType: "openwater");

        Assert.Equal(0, result.Count);
        Assert.Equal(ImportRecordPreviewService.OpenWaterNote, result.Note);
    }
}
