using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Application.Validation;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.DataChecks;
using Xunit;
using Record = Swimm.Domain.Entities.Record;

namespace Swimm.Tests;

/// <summary>
/// Открытая вода — площадка соревнования (<c>Competition.WaterKind</c>), а не третья длина
/// бассейна (docs/plans/open-water-course-plan.md). Здесь — правило «вне сущности один токен
/// курса», идентичность соревнования при импорте и защиты: море не получает бассейновых
/// рекордов, не идёт пачкой и автоматом, роль зачёта у него своя.
///
/// ⚠ CHECK <c>CK_Competitions_WaterKind_PoolType</c> InMemory не видит — он проверен на живом
/// Postgres (см. итог в плане).
/// </summary>
public class OpenWaterCourseTests
{
    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private sealed class NullCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveAsync(string key) => Task.CompletedTask;
        public Task InvalidateAllAsync() => Task.CompletedTask;
    }

    // ── токен курса ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("pool", "25m", "25m")]
    [InlineData("pool", "50m", "50m")]
    [InlineData("openwater", "", "openwater")]
    [InlineData("openwater", "25m", "openwater")] // площадка главнее мусора в длине
    [InlineData("pool", "", "")]
    public void Course_GluesTwoFieldsIntoOneToken(string waterKind, string poolType, string expected) =>
        Assert.Equal(expected, WaterKinds.Course(waterKind, poolType));

    [Theory]
    [InlineData("25m", "pool", "25m")]
    [InlineData("50m", "pool", "50m")]
    [InlineData("openwater", "openwater", "")]
    [InlineData(" OpenWater ", "openwater", "")]
    public void Split_IsInverseOfCourse(string course, string waterKind, string poolType)
    {
        Assert.Equal((waterKind, poolType), WaterKinds.Split(course));
        Assert.Equal(course.Trim().ToLowerInvariant(), WaterKinds.Course(waterKind, poolType));
    }

    [Theory]
    [InlineData("אליפות ישראל במים פתוחים", true)]
    [InlineData("משחה מים פתוחים אילת", true)]
    [InlineData("Eilat Open Water 2026", true)]
    [InlineData("OpenWater cup", true)]
    [InlineData("צליחת הכנרת", true)]            // заплыв через озеро (compID 16884)
    [InlineData("צליחה מסורתית", true)]
    [InlineData("אליפות ישראל לנוער ובוגרים", false)]
    [InlineData("הצלחה לכולם", false)]           // «успех» — другой корень, не цепляется
    [InlineData("אליפות ישראל 3 ק\"מ", false)] // 3 км плавают и в бассейне — дистанцию не смотрим
    [InlineData("ליגת הנוער", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsOpenWaterName_LooksOnlyAtTheWords(string? name, bool expected) =>
        Assert.Equal(expected, WaterKinds.IsOpenWaterName(name));

    [Theory]
    [InlineData("25m", true)]
    [InlineData("50m", true)]
    [InlineData("openwater", true)]
    [InlineData("", false)]
    [InlineData("openm", false)]
    [InlineData("33m", false)]
    public void IsValidCourse_PoolLengthsAndOpenWaterOnly(string course, bool expected) =>
        Assert.Equal(expected, WaterKinds.IsValidCourse(course));

    [Theory]
    [InlineData("25", "25m", false)]
    [InlineData("25m", "25m", false)]
    [InlineData(" 50 M ", "50m", false)]
    [InlineData("openwater", "openwater", false)]
    [InlineData("OpenWater", "openwater", false)]
    [InlineData("", "", false)]
    [InlineData(null, "", false)]
    // Раньше нормализация дописывала «m» к чему угодно: «open» становился «openm» и ложился в ключ.
    [InlineData("open", "", true)]
    [InlineData("33", "", true)]
    [InlineData("sea", "", true)]
    public void NormalizeCourse_UnknownStaysEmpty_NoLetterAppended(string? raw, string expected, bool expectedUnknown)
    {
        Assert.Equal(expected, JsonImportService.NormalizeCourse(raw, out var unknown));
        Assert.Equal(expectedUnknown, unknown);
    }

    // ── роль зачёта ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StandingKind_OpenWaterCourse_IsOpenWater_WhateverTheChampionshipFlag(bool isChampionship) =>
        Assert.Equal(StandingKinds.OpenWater,
            StandingKinds.Resolve(isChampionship, WaterKinds.OpenWater, null));

    [Fact]
    public void StandingKind_Override_StillBeatsTheCourse()
    {
        Assert.Null(StandingKinds.Resolve(true, WaterKinds.OpenWater, StandingKinds.None));
        // Старый маркер у морского дня остаётся (бэкфилл его не снимает) — ответ тот же.
        Assert.Equal(StandingKinds.OpenWater,
            StandingKinds.Resolve(true, WaterKinds.OpenWater, StandingKinds.OpenWater));
    }

    // ── превью, пачка, автозатягивание ──────────────────────────────────────────

    [Fact]
    public void Preview_SuggestsOpenWater_ByRowNameOrDayTitle()
    {
        var byRow = PoolTypeChooser.OpenWaterByName(["אליפות ישראל במים פתוחים", "יום 1"]);
        Assert.NotNull(byRow);
        Assert.Equal(WaterKinds.OpenWater, byRow!.PoolType);
        Assert.Equal(PoolTypeSources.Name, byRow.Source);

        var byDay = PoolTypeChooser.OpenWaterByName([null, "Open Water Eilat — day 2"]);
        Assert.Equal(WaterKinds.OpenWater, byDay!.PoolType);

        Assert.Null(PoolTypeChooser.OpenWaterByName(["אליפות ישראל 3 ק\"מ", null]));
    }

    [Fact]
    public void LakeCrossing_IsOpenWater_InPreview_Calendar_AndBulkClassifier()
    {
        // compID 16884 «צליחת הכנרת»: календарь знал это слово, а превью — нет, и пачка завела бы
        // заплыв через озеро бассейном 25 м (умолчание лиг). Правило теперь одно.
        const string name = "צליחת הכנרת";

        var choice = PoolTypeChooser.OpenWaterByName([name]);
        Assert.Equal(WaterKinds.OpenWater, choice!.PoolType);
        Assert.Contains("צליחת", choice.Reason);
        Assert.Equal(CompetitionCalendarBuilder.LooksLikeOpenWater(name), WaterKinds.IsOpenWaterName(name));

        var (verdict, reasons) = BulkPullClassifier.Classify(
            PreviewWithCourse(choice.PoolType), Regulation(), isChampionshipByName: false);
        Assert.Equal(BulkPullVerdict.NeedsReview, verdict);
        Assert.Contains(BulkPullClassifier.OpenWaterReason, reasons);

        // Контр-кейс: обычная лига не цепляется ни одним из трёх.
        const string league = "ליגת הנוער מחזור 3";
        Assert.Null(PoolTypeChooser.OpenWaterByName([league]));
        Assert.False(CompetitionCalendarBuilder.LooksLikeOpenWater(league));
    }

    private static DiscoveryPreviewResult PreviewWithCourse(string? course)
    {
        var parsed = new ParsedCompetition
        {
            Format = "IsrOrg",
            ResultsJson = "[]",
            ResultCount = 100,
            Competitions = [new ParsedCompetitionSummary("День 1", "01/11/2025", 100)],
            Warnings = []
        };
        var flags = new CompetitionFlagSuggestion(
            IsAward: true, IsChampionship: false, IsMasters: false, ClubPointsDisabled: false,
            PoolType: course, RegulationUrl: null,
            Reasons: new Dictionary<string, string>(), CategoryKeys: []);
        return new DiscoveryPreviewResult(
            Guid.NewGuid(), parsed, ["he"], null, [], new ImportRecordPreviewDto { Count = 0 }, null, flags);
    }

    private static RegulationFetchDto Regulation() =>
        new(true, "https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3185",
            new RegulationAnalysisDto(true, false, false, [], PoolType: null));

    [Fact]
    public void BulkPull_OpenWater_AlwaysNeedsAHuman()
    {
        var (verdict, reasons) = BulkPullClassifier.Classify(
            PreviewWithCourse(WaterKinds.OpenWater), Regulation(), isChampionshipByName: false);

        Assert.Equal(BulkPullVerdict.NeedsReview, verdict);
        Assert.Contains(BulkPullClassifier.OpenWaterReason, reasons);
    }

    [Fact]
    public void BulkPull_PoolRow_IsNotTouchedByTheOpenWaterRule()
    {
        var (verdict, reasons) = BulkPullClassifier.Classify(
            PreviewWithCourse("25m"), Regulation(), isChampionshipByName: false);

        Assert.Equal(BulkPullVerdict.Clean, verdict);
        Assert.DoesNotContain(BulkPullClassifier.OpenWaterReason, reasons);
    }

    [Fact]
    public void ResultsAuto_OpenWater_IsBlocked_EvenWhenEverythingElseIsClean()
    {
        var input = new ResultsAutoGateInput(
            BulkPullVerdict.Clean, [], IsChampionship: false, DaysInFile: 1,
            new CompetitionProgressSummary([new EventProgress("1600 חופשי", false, 10, 10, true)]),
            RegulationPoolType: "25m",
            new VenuePoolLookup(VenuePoolLookupStatus.NotInDirectory, null, null, null, null),
            IsOpenWater: true);

        var decision = ResultsAutoRules.Decide(input);

        Assert.Equal(ResultsAutoVerdicts.Blocked, decision.Verdict);
        Assert.Equal([BulkPullClassifier.OpenWaterReason], decision.Reasons);
    }

    // ── рекорды ─────────────────────────────────────────────────────────────────

    [Fact]
    public void RecordsDetector_OpenWaterRow_GivesNothing_EvenWithAMatchingRecord()
    {
        // Справочник знает 1500 вольным в 25 м. Морской заплыв на «1500» с курсом openwater
        // (до поля ему доставался условный «25m» парсера) рекордом не становится.
        Record rec = new()
        {
            RegionType = "country", RegionCode = "ISR", Category = "age", AgeKey = "14",
            Gender = "male", PoolType = "25m", Style = "freestyle", Distance = "1500m",
            Time = "20:00.00", HolderName = "Holder"
        };
        RecordCandidateRow Row(string pool, long id) => new(
            id, 100, "First", "Last", "Club", "freestyle", "1500", "male", pool,
            2012, new DateTime(2026, 4, 27, 0, 0, 0, DateTimeKind.Utc), 900_000, "15:00.00", 1, false, "");

        Assert.Empty(CompetitionRecordsDetector.Detect([rec], [Row(WaterKinds.OpenWater, 1)]));
        Assert.Empty(CompetitionRecordsDetector.Detect([rec], [Row("", 2)]));
        // Контроль: тот же заплыв в бассейне рекорд бьёт — защита не глушит детектор целиком.
        Assert.Single(CompetitionRecordsDetector.Detect([rec], [Row("25m", 3)]));
    }

    // ── импорт: идентичность соревнования ───────────────────────────────────────

    private const string SeaName = "אליפות ישראל במים פתוחים";

    private static object Item(string competition, string date, string? pool, string lastName = "Cohen") => new
    {
        country = "ISR",
        competition,
        date,
        event_style_name = "Freestyle",
        event_style_len = "1600",
        event_style_gender = "male",
        pool_type = pool,
        position = 1,
        heat = 1,
        lane = 1,
        last_name = lastName,
        first_name = "Tal",
        birth_year = 2010,
        club = "Club",
        time = "0:25:19.14"
    };

    private static Stream ToStream(params object[] items) =>
        new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(items)));

    [Fact]
    public async Task Import_NewCompetition_OpenWaterByName_HasNoPool()
    {
        await using var db = CreateDb(nameof(Import_NewCompetition_OpenWaterByName_HasNoPool));

        // Парсер пишет условный «25m» — название говорит обратное, и побеждает название.
        var result = await new JsonImportService(db, new NullCache())
            .ImportAsync(ToStream(Item(SeaName, "27/04/2026", "25m")));

        Assert.Empty(result.ErrorMessages);
        var comp = await db.Competitions.SingleAsync();
        Assert.Equal(WaterKinds.OpenWater, comp.WaterKind);
        Assert.Equal("", comp.PoolType);
    }

    [Fact]
    public async Task Import_ChosenCourse_BeatsTheName_BothWays()
    {
        await using var db = CreateDb(nameof(Import_ChosenCourse_BeatsTheName_BothWays));
        var service = new JsonImportService(db, new NullCache());

        // Человек в превью сказал «это бассейн 50 м», хотя в названии открытая вода.
        await service.ImportAsync(ToStream(Item(SeaName, "27/04/2026", "25m")),
            eventOptions: new ImportEventOptions(null, null, PoolType: "50m"));
        // И наоборот: название молчит, человек выбрал открытую воду.
        await service.ImportAsync(ToStream(Item("משחה אילת", "28/04/2026", "25m", "Levi")),
            eventOptions: new ImportEventOptions(null, null, PoolType: WaterKinds.OpenWater));

        var byDate = await db.Competitions.ToDictionaryAsync(c => c.Date);
        Assert.Equal((WaterKinds.Pool, "50m"), (byDate["27/04/2026"].WaterKind, byDate["27/04/2026"].PoolType));
        Assert.Equal((WaterKinds.OpenWater, ""), (byDate["28/04/2026"].WaterKind, byDate["28/04/2026"].PoolType));
    }

    [Fact]
    public async Task Reimport_AfterVenueChangedToOpenWater_UpdatesTheSameCompetition_NoDuplicate()
    {
        // Ровно шесть дней прода: лежали бассейном «25m», бэкфилл сделал их открытой водой.
        // Файл по-прежнему несёт «25m» парсера — переимпорт обязан узнать соревнование.
        await using var db = CreateDb(nameof(Reimport_AfterVenueChangedToOpenWater_UpdatesTheSameCompetition_NoDuplicate));
        db.Competitions.Add(new Competition
        {
            Name = SeaName, Date = "27/04/2026", PoolType = "", WaterKind = WaterKinds.OpenWater,
        });
        await db.SaveChangesAsync();
        var service = new JsonImportService(db, new NullCache());

        // Ручной путь (/Admin/Import): курса никто не выбирал.
        var manual = await service.ImportAsync(ToStream(Item(SeaName, "27/04/2026", "25m")));
        // Путь Discovery: человек подтвердил предложенную площадку и перезапись.
        var discovery = await service.ImportAsync(ToStream(Item(SeaName, "27/04/2026", "25m", "Levi")),
            eventOptions: new ImportEventOptions(null, null, OverwriteExisting: true, PoolType: WaterKinds.OpenWater));

        Assert.Empty(manual.ErrorMessages);
        Assert.Empty(discovery.ErrorMessages);
        var comp = await db.Competitions.SingleAsync();
        Assert.Equal(WaterKinds.OpenWater, comp.WaterKind);
        // Оба прохода писали в него же (перезапись заменяет строки дня — считать их незачем).
        Assert.NotEmpty(await db.Results.ToListAsync());
        Assert.All(await db.Results.ToListAsync(), r => Assert.Equal(comp.Id, r.CompetitionId));
    }

    [Fact]
    public async Task Reimport_ByCompId_KeepsVenueOfTheExistingDay()
    {
        // День найден по штампу сайта и дате. Площадку у лежащего дня импорт не меняет —
        // даже если человек в превью выбрал другую: это правка соревнования, не импорта.
        await using var db = CreateDb(nameof(Reimport_ByCompId_KeepsVenueOfTheExistingDay));
        var ev = new CompetitionEvent { Name = SeaName, OrgCompId = 16809 };
        db.CompetitionEvents.Add(ev);
        await db.SaveChangesAsync();
        db.Competitions.Add(new Competition
        {
            Name = SeaName, Date = "27/04/2026", PoolType = "", WaterKind = WaterKinds.OpenWater,
            EventId = ev.Id, OrgCompId = 16809, DayNumber = 1,
        });
        await db.SaveChangesAsync();

        var result = await new JsonImportService(db, new NullCache()).ImportAsync(
            ToStream(Item("другое имя", "27/04/2026", "25m")),
            eventOptions: new ImportEventOptions(ev.Id, null, PoolType: "25m"), orgCompId: 16809);

        Assert.Empty(result.ErrorMessages);
        var comp = await db.Competitions.SingleAsync();
        Assert.Equal((WaterKinds.OpenWater, ""), (comp.WaterKind, comp.PoolType));
    }

    [Fact]
    public async Task Preview_FindsExistingOpenWaterDay_ForFileWithParserDefaultPool()
    {
        await using var db = CreateDb(nameof(Preview_FindsExistingOpenWaterDay_ForFileWithParserDefaultPool));
        db.Competitions.Add(new Competition
        {
            Name = SeaName, Date = "27/04/2026", PoolType = "", WaterKind = WaterKinds.OpenWater,
        });
        await db.SaveChangesAsync();
        var service = new JsonImportService(db, new NullCache());

        var byName = await service.FindExistingCompetitionsAsync(
            [new ParsedCompetitionSummary(SeaName, "27/04/2026", 10, "25m")]);
        Assert.NotNull(Assert.Single(byName).ExistingCompetitionId);

        // Человек выбрал в превью бассейн — тогда это ДРУГОЕ соревнование, и превью честно говорит «новое».
        var asPool = await service.FindExistingCompetitionsAsync(
            [new ParsedCompetitionSummary(SeaName, "27/04/2026", 10, "25m")], chosenCourse: "50m");
        Assert.Null(Assert.Single(asPool).ExistingCompetitionId);
    }

    [Fact]
    public async Task Import_PoolSwim_3km_StaysPool()
    {
        // Контр-кейс: чемпионат на 3 км плывут в бассейне — по дистанции площадку не угадываем.
        await using var db = CreateDb(nameof(Import_PoolSwim_3km_StaysPool));

        await new JsonImportService(db, new NullCache())
            .ImportAsync(ToStream(Item("אליפות ישראל 3 ק\"מ", "10/01/2026", "25m")));

        var comp = await db.Competitions.SingleAsync();
        Assert.Equal((WaterKinds.Pool, "25m"), (comp.WaterKind, comp.PoolType));
    }

    [Fact]
    public async Task Import_NewPoolCompetition_WithoutPool_IsRefused_NotDefaulted()
    {
        await using var db = CreateDb(nameof(Import_NewPoolCompetition_WithoutPool_IsRefused_NotDefaulted));

        var result = await new JsonImportService(db, new NullCache())
            .ImportAsync(ToStream(Item("ליגת הנוער", "10/01/2026", "open")));

        Assert.NotEmpty(result.ErrorMessages);
        Assert.Empty(db.Competitions);
    }

    // ── что уезжает на витрину ──────────────────────────────────────────────────

    [Fact]
    public async Task ResultsApi_PoolTypeCarriesTheCourse_NotTheEmptyPool()
    {
        // Пойман вживую 04.12.2026: строки моря уезжали с pool_type "" — клиент принял бы это за
        // «бассейн неизвестен» и не узнал бы открытую воду.
        await using var db = CreateDb(nameof(ResultsApi_PoolTypeCarriesTheCourse_NotTheEmptyPool));
        await new JsonImportService(db, new NullCache()).ImportAsync(ToStream(
            Item(SeaName, "27/04/2026", "25m"),
            Item("ליגת הנוער", "28/04/2026", "50m", "Levi")));

        var byCompetition = await db.Results.Select(ResultMapping.ToDto)
            .ToDictionaryAsync(r => r.CompetitionName, r => r.PoolType);

        Assert.Equal(WaterKinds.OpenWater, byCompetition[SeaName]);
        Assert.Equal("50m", byCompetition["ליגת הנוער"]);
    }

    // ── админка ─────────────────────────────────────────────────────────────────

    private static CompetitionInputDto Input(string course) => new()
    {
        Name = "TestComp", Date = "01/01/2024", PoolType = course, Country = "ISR", CategoryKeys = []
    };

    [Fact]
    public async Task Admin_Create_OpenWater_StoresVenueAndEmptyPool()
    {
        await using var db = CreateDb(nameof(Admin_Create_OpenWater_StoresVenueAndEmptyPool));

        var result = await new CompetitionAdminRepository(db).CreateAsync(Input(WaterKinds.OpenWater));

        Assert.True(result.Success, result.Error);
        var comp = await db.Competitions.SingleAsync();
        Assert.Equal((WaterKinds.OpenWater, ""), (comp.WaterKind, comp.PoolType));
    }

    [Fact]
    public async Task Admin_Update_BackToPool_RestoresPoolLength()
    {
        await using var db = CreateDb(nameof(Admin_Update_BackToPool_RestoresPoolLength));
        var repo = new CompetitionAdminRepository(db);
        var id = (await repo.CreateAsync(Input(WaterKinds.OpenWater))).Id;

        var result = await repo.UpdateAsync(id, Input("50m"));

        Assert.True(result.Success, result.Error);
        var comp = await db.Competitions.SingleAsync();
        Assert.Equal((WaterKinds.Pool, "50m"), (comp.WaterKind, comp.PoolType));
    }

    [Fact]
    public async Task Admin_QuickUpdate_SetsVenueOnAllDays_AndKeepsStandingOverride()
    {
        // До правки быстрая панель молча стирала «роль в зачёте» — у моря это был единственный маркер.
        await using var db = CreateDb(nameof(Admin_QuickUpdate_SetsVenueOnAllDays_AndKeepsStandingOverride));
        db.CompetitionEvents.Add(new CompetitionEvent { Id = 5, Name = SeaName });
        db.Competitions.AddRange(
            new Competition { Id = 1, Name = SeaName, Date = "27/04/2026", PoolType = "25m", EventId = 5, DayNumber = 1, StandingKindOverride = StandingKinds.OpenWater },
            new Competition { Id = 2, Name = SeaName, Date = "28/04/2026", PoolType = "25m", EventId = 5, DayNumber = 2, StandingKindOverride = StandingKinds.None });
        await db.SaveChangesAsync();

        var result = await new CompetitionAdminRepository(db).QuickUpdateAsync(new CompetitionQuickEditDto
        {
            CompetitionId = 1, PoolType = WaterKinds.OpenWater, IsAward = true,
        });

        Assert.True(result.Success, result.Error);
        var days = await db.Competitions.OrderBy(c => c.Id).ToListAsync();
        Assert.All(days, d => Assert.Equal((WaterKinds.OpenWater, ""), (d.WaterKind, d.PoolType)));
        Assert.Equal(StandingKinds.OpenWater, days[0].StandingKindOverride);
        Assert.Equal(StandingKinds.None, days[1].StandingKindOverride);
    }

    // ── проверки реестра ────────────────────────────────────────────────────────

    [Fact]
    public async Task Health_PoolTypeUnknown_CatchesBrokenPairs_Only()
    {
        await using var db = CreateDb(nameof(Health_PoolTypeUnknown_CatchesBrokenPairs_Only));
        db.Competitions.AddRange(
            new Competition { Id = 1, Name = "ok25", Date = "01/01/2026", PoolType = "25m" },
            new Competition { Id = 2, Name = "ok sea", Date = "02/01/2026", PoolType = "", WaterKind = WaterKinds.OpenWater },
            new Competition { Id = 3, Name = "мусор", Date = "03/01/2026", PoolType = "openm" },
            new Competition { Id = 4, Name = "пусто", Date = "04/01/2026", PoolType = "" },
            new Competition { Id = 5, Name = "море с длиной", Date = "05/01/2026", PoolType = "25m", WaterKind = WaterKinds.OpenWater });
        await db.SaveChangesAsync();

        var outcome = await new CompetitionPoolTypeUnknownCheck(db).RunAsync();

        Assert.Equal([3, 4, 5], outcome.Items.Select(i => i.EntityId!.Value).Order());
    }

    [Fact]
    public async Task Health_VenueVsName_FlagsBothDirections()
    {
        await using var db = CreateDb(nameof(Health_VenueVsName_FlagsBothDirections));
        db.Competitions.AddRange(
            new Competition { Id = 1, Name = SeaName, Date = "01/01/2026", PoolType = "", WaterKind = WaterKinds.OpenWater },
            new Competition { Id = 2, Name = "ליגה", Date = "02/01/2026", PoolType = "25m" },
            // Название про море, а записан бассейном.
            new Competition { Id = 3, Name = SeaName, Date = "03/01/2026", PoolType = "25m" },
            // Открытая вода, а название молчит — переимпорт без выбора площадки промахнётся.
            new Competition { Id = 4, Name = "משחה אילת", Date = "04/01/2026", PoolType = "", WaterKind = WaterKinds.OpenWater },
            // Название дня молчит, но подзаголовок говорит — это согласовано.
            new Competition { Id = 5, Name = "אילת", SubName = "Open water", Date = "05/01/2026", PoolType = "", WaterKind = WaterKinds.OpenWater });
        await db.SaveChangesAsync();

        var outcome = await new CompetitionWaterKindNameMismatchCheck(db).RunAsync();

        Assert.Equal([3, 4], outcome.Items.Select(i => i.EntityId!.Value).Order());
    }
}
