using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

public class AdminSettingsServiceTests
{
    // Реальный MemoryCache — AdminSettingsService использует его только для инвалидации
    // кеша схемы при Update(); нам достаточно живого экземпляра без Assert-ов по кешу.
    private static AdminSettingsService Build() =>
        new(new MemoryCache(Options.Create(new MemoryCacheOptions())));

    // ── GetAll: все дефолты при инициализации ───────────────────────────────

    [Fact]
    public void GetAll_OnInit_ContainsAllDefaults()
    {
        var svc = Build();

        var all = svc.GetAll();

        // 6 базовых + 3 HubGroups (фаза 8.1) + 2 Discovery (фаза 6: Enabled/IntervalHours)
        // + RecordAgeAxis (ось возраста для сверки с рекордами) + DebugDetails (общий
        // тумблер отладочных подробностей) — оба 2026-08-22
        // + LogligStampOnImport (штамповка loglig-id пловцам после импорта, 2026-08-23)
        // + StartListEnabled/StartListDaysAhead (автозабор стартового протокола, С10)
        // + HubGroupMaxPerCoach (лимит групп для роли Coach, 2026-09-10)
        // + FavoritesMaxSwimmers/FavoritesMaxClubs (лимиты избранного, 2026-09-10)
        // + CacheRowPrecision/CacheHitVerifyPercent (точность сброса кэша, К4б.3, 2026-09-14)
        // + CacheColumnPrecision (служебные колонки, К4б.6, 2026-09-14)
        // + 4 потолка групп и рубильник самозаписи (HubGroupQuotaRules, Ш3.0, 2026-09-28)
        // + MediaReportHideThreshold (порог жалоб «Report», Р62, 2026-09-29)
        // + LogligVerifyEnabled/LogligVerifyIntervalHours (ночная сверка loglig-id — джоб читал
        //   их и раньше, но в реестре их не было; план деплоя §8.2, 2026-10-14).
        // + RecordTickerEnabled (бегущая лента внизу витрин, дефолт false, 2026-10-16)
        // + RecordsCheckEnabled/RecordsCheckIntervalHours (проверка источников рекордов по
        //   расписанию, records-freshness-plan §4, 2026-11-16)
        // + ContentDefaultCanAddPhotos/CanAddVideos/CanPublish (политика прав на контент,
        //   content-permissions-plan, 2026-11-18)
        // + SwimmerClubCheckEnabled/SwimmerClubCheckIntervalHours (сверка смены клуба с loglig, Р98, 2026-11-18)
        // + StartListIntervalHours (свой шаг обхода стартовых протоколов, П3, 2026-11-20)
        // + ResultsAutoMode/ResultsAutoEnabled/ResultsAutoIntervalHours (results-auto, П5, 2026-11-20)
        // + SplitAttachOnImport (доклейка промежуточных сама после импорта, 2026-11-23)
        // + LogligRowPlayersOnImport (игрок loglig у строки после импорта, Р122, 2026-11-24)
        // + LogligGenderOnImport (пол с карточки loglig после импорта, Р125, 2026-11-25)
        // + NoShowTwinAutoMerge (автосклейка двойников по неявкам, 25.11.2026)
        // + LogligRequestGapMs/LogligBlockPauseMinutes (темп запросов к loglig, 06.12.2026)
        // + ResultsAutoMailEnabled/ResultsAutoMailIntervalHours/ResultsAutoMailTo (сводка results-auto, П6, 07.12.2026)
        // − LogligStampOnImport, + LogligRowsNightEnabled/LogligRowsNightIntervalHours (игроки loglig ночью, 08.12.2026)
        // + ReadApiDiversityStage2/SwimmersPerHour/CompetitionsPerHour (защита API, ступень по разнообразию, 08.12.2026)
        // + ReadApiIpDailyLimits (свой суточный лимит на адрес, З3г, 08.12.2026)
        // + RowPlayerTwinAutoMerge (склейка дублей по игроку loglig, Р137, 09.12.2026)
        // + ResultsAutoFromLocalHour (results-auto только вечером, 09.12.2026) — убрана вместе с вечерним окном (11.12.2026)
        // + Loglig2053ManualEnabled/Loglig2053JobsEnabled (выключатели loglig.com:2053, 09.12.2026)
        // + LogligLevel, StartListL1WindowDays/FarSlots/NearSlots/StartDaySlots, ResultsAutoL1Slots/RowsPerSlot
        //   (уровни запросов к loglig.com:2053, 10.12.2026)
        // + AzureInboxScanEnabled (обход папки Azure, И1, 11.12.2026)
        // + Loglig2053DayCapL1/L2/L3 (дневной потолок :2053, 10.12.2026)
        // − шесть интервалов start-list, StartListMode, ResultsAutoScope, ResultsAutoFromLocalHour (убраны 11.12.2026, строки в базе остаются безвредными)
        // + RecordsWaitingProbeEnabled (проба ожидающих национальных рекордов, 11.12.2026)
        // + Loglig2053ProbeEnabled/Loglig2053ProbeIntervalHours/Loglig2053ProbeOnly/Loglig2053ProbeUserAgent (проба темпа :2053, 16.12.2026)
        // + Loglig2053ProbeBlockCheckMinutes, Loglig2053ProbeSeriesEnabled/Max/GapSeconds (замер блока и серия пробы, 16.12.2026)
        // + RecordsWaitingAutoRunEnabled (автозапуск прогона всех стран по пробе, 17.12.2026)
        // − Loglig2053ProbeBlockCheckMinutes (замер блока убран 17.12.2026: «при 429 не делаешь больше запросов»; строка в базе безвредна)
        // + ReadApiBotLimits/BotStage1-3PerHour/BotDiversityPerHour, ReadApiPagePaceStage2/PerMinute (потолок ботов и темп страниц, З3д, 18.12.2026)
        // + SourceDocsEnabled/IntervalHours/CompetitionGapHours/PerRun/RequestGapMs/Filter (документы внешних источников, 20.12.2026)
        // + ReadApiBotKeepSeoBody (роботу на ступени 2 SEO-тело остаётся, 21.12.2026)
        // + SourceDocsImportEnabled/SourceDocsImportPerRun (автоматический внос протоколов источников, 21.12.2026)
        // + SourceDocsEventDocsPerRun/EventDocsGapMs/EventDocKinds (документы со страницы соревнования, 21.12.2026)
        // + SourceDocsCalendarFilter/SourceDocsImportFilter (календарь будущих стартов, внос по сериям, 22.12.2026)
        // + InboxFirstTasks (закрепить задания «что качать» первыми, 22.12.2026)
        // + SourceCalendarEnabled/SourceCalendarIntervalHours (календарь swim4you — своя задача, 22.12.2026)
        // + ReadApiBotConcurrentPerClient/Total/WaitSeconds (одновременные запросы ботов, 22.12.2026)
        // + ClubOverviewConcurrent (сколько обзоров клубов считается разом, 23.12.2026)
        // + StartListEveningProgramme (вечерняя программа до посева финалов, 23.12.2026)
        Assert.Equal(111, all.Count);
        Assert.True(svc.Update("StartListEveningProgramme", "16923/2026-12-24: 814 17:07 50 breaststroke male"));
        Assert.False(svc.Update("StartListEveningProgramme", "16923/2026-12-24: 814 17:07 50 brass male"));
        Assert.True(svc.Update("StartListEveningProgramme", ""));
        Assert.True(svc.Update("InboxFirstTasks", "grid16015, comp16923.RESULTS"));
        Assert.False(svc.Update("InboxFirstTasks", "grid-16015.html"));
        Assert.True(svc.Update("InboxFirstTasks", ""));
        Assert.Equal("false", svc.Get("Loglig2053ProbeOnly")!.Value);
        Assert.Equal(("false", "3"), (svc.Get("Loglig2053ProbeEnabled")!.Value, svc.Get("Loglig2053ProbeIntervalHours")!.Value));
        Assert.Equal("neutral", svc.Get("Loglig2053ProbeUserAgent")!.Value);
        Assert.Equal(("false", "60", "6"), (
            svc.Get("Loglig2053ProbeSeriesEnabled")!.Value, svc.Get("Loglig2053ProbeSeriesMax")!.Value,
            svc.Get("Loglig2053ProbeSeriesGapSeconds")!.Value));
        Assert.Null(svc.Get("Loglig2053ProbeBlockCheckMinutes"));
        Assert.False(svc.Update("Loglig2053ProbeSeriesMax", "301"));
        Assert.False(svc.Update("Loglig2053ProbeSeriesMax", "0"));
        Assert.False(svc.Update("Loglig2053ProbeSeriesGapSeconds", "601"));
    }

    [Fact]
    public void LogligPace_Defaults_AndRejectsOutOfRange()
    {
        var svc = Build();

        Assert.Equal("6000", svc.Get(Swimm.Application.Mapping.OutboundPaceRules.GapKey)!.Value);
        Assert.Equal("180", svc.Get(Swimm.Application.Mapping.OutboundPaceRules.BlockPauseKey)!.Value);
        Assert.False(svc.Update(Swimm.Application.Mapping.OutboundPaceRules.GapKey, "-1"));
        Assert.False(svc.Update(Swimm.Application.Mapping.OutboundPaceRules.GapKey, "60001"));
        Assert.True(svc.Update(Swimm.Application.Mapping.OutboundPaceRules.GapKey, "15000"));
        Assert.False(svc.Update(Swimm.Application.Mapping.OutboundPaceRules.BlockPauseKey, "1441"));
        Assert.True(svc.Update(Swimm.Application.Mapping.OutboundPaceRules.BlockPauseKey, "0"));
    }

    [Fact]
    public void Loglig2053ProbeUserAgent_OnlyFromList_NoFreeText()
    {
        var svc = Build();
        const string key = Swimm.Application.Mapping.Loglig2053ProbeUserAgent.SettingKey;

        Assert.False(svc.Update(key, "Mozilla/5.0 (Windows NT 10.0; Win64; x64)"));   // строка браузера — нельзя
        Assert.False(svc.Update(key, "swimhub"));
        Assert.False(svc.Update(key, ""));
        Assert.True(svc.Update(key, "none"));
        Assert.True(svc.Update(key, "neutral"));
        Assert.Equal("neutral", svc.Get(key)!.Value);
    }

    [Fact]
    public void MediaReportHideThreshold_DefaultsTo3_AndRejectsOutOfRange()
    {
        var svc = Build();

        Assert.Equal("3", svc.Get(Swimm.Application.Mapping.MediaReportRules.HideThresholdKey)!.Value);
        Assert.False(svc.Update(Swimm.Application.Mapping.MediaReportRules.HideThresholdKey, "0"));
        Assert.False(svc.Update(Swimm.Application.Mapping.MediaReportRules.HideThresholdKey, "101"));
        Assert.True(svc.Update(Swimm.Application.Mapping.MediaReportRules.HideThresholdKey, "5"));
    }

    [Fact]
    public void CacheSettings_ColumnPrecisionOnByDefault_AndSwitchesOff()
    {
        var prod = Build();
        var dev = new AdminSettingsService(new MemoryCache(Options.Create(new MemoryCacheOptions())), development: true);

        // Включена с приёмки К4б.6 (решение Влада 14.09.2026) — в любой среде.
        Assert.Equal("true", prod.Get(CacheSettings.ColumnPrecision)!.Value);
        Assert.Equal("true", dev.Get(CacheSettings.ColumnPrecision)!.Value);

        // Аварийный рычаг работает: выключается.
        Assert.True(prod.Update(CacheSettings.ColumnPrecision, "false"));
        Assert.False(prod.GetValue(CacheSettings.ColumnPrecision, true));
        Assert.False(prod.Update(CacheSettings.ColumnPrecision, "maybe"));
    }

    [Fact]
    public void CacheSettings_RowPrecisionOn_VerifyPercentByEnvironment_Range0To100()
    {
        var prod = Build();
        var dev = new AdminSettingsService(new MemoryCache(Options.Create(new MemoryCacheOptions())), development: true);

        // Сужение включено по умолчанию с приёмки К4б.5 (§8-5) — и на проде, и в Development;
        // сверка в Development ощутимая, на проде выключена.
        Assert.Equal("true", prod.Get(CacheSettings.RowPrecision)!.Value);
        Assert.Equal("true", dev.Get(CacheSettings.RowPrecision)!.Value);
        Assert.Equal("0", prod.Get(CacheSettings.HitVerifyPercent)!.Value);
        Assert.Equal("20", dev.Get(CacheSettings.HitVerifyPercent)!.Value);

        Assert.False(prod.Update(CacheSettings.HitVerifyPercent, "-1"));
        Assert.False(prod.Update(CacheSettings.HitVerifyPercent, "101"));
        Assert.True(prod.Update(CacheSettings.HitVerifyPercent, "100"));
        // Аварийный рычаг работает: выключается.
        Assert.True(prod.Update(CacheSettings.RowPrecision, "false"));
        Assert.Equal("false", prod.Get(CacheSettings.RowPrecision)!.Value);
    }

    [Fact]
    public void FavoritesLimits_Default30And3_Range1To200()
    {
        var svc = Build();

        Assert.Equal("30", svc.Get("FavoritesMaxSwimmers")!.Value);
        Assert.Equal("3", svc.Get("FavoritesMaxClubs")!.Value);

        foreach (var key in new[] { "FavoritesMaxSwimmers", "FavoritesMaxClubs" })
        {
            // Ноль — это не лимит, а «избранное выключено», другая фича; 201 — опечатка.
            Assert.False(svc.Update(key, "0"));
            Assert.False(svc.Update(key, "201"));
            Assert.False(svc.Update(key, "many"));
            Assert.True(svc.Update(key, "1"));
            Assert.True(svc.Update(key, "200"));
            Assert.Equal("200", svc.Get(key)!.Value);
        }
    }

    [Fact]
    public void RecordAgeAxis_DefaultsToCalendar_AndAcceptsOnlyKnownValues()
    {
        var svc = Build();

        // Дефолт — ось федерации: справочник ведёт она, и по умолчанию мы сверяемся в её оси.
        Assert.Equal("calendar", svc.Get("RecordAgeAxis")!.Value);

        Assert.True(svc.Update("RecordAgeAxis", "season"));
        Assert.Equal("season", svc.GetValue("RecordAgeAxis", "calendar"));

        // Опечатка молча переключила бы правило рекордов — валидируем явно.
        Assert.False(svc.Update("RecordAgeAxis", "sezon"));
        Assert.Equal("season", svc.GetValue("RecordAgeAxis", "calendar"));
    }

    // ── Get: существующий ключ возвращает запись ─────────────────────────────

    [Theory]
    [InlineData("MaintenanceMode")]
    [InlineData("SchemaCacheTTL")]
    [InlineData("ForceRefresh")]
    [InlineData("ShowSystemTables")]
    [InlineData("DefaultSchema")]
    [InlineData("ResultsLoadMode")]
    [InlineData("HubGroupCreationPolicy")]
    [InlineData("HubGroupMaxPerUser")]
    [InlineData("HubGroupMaxPerCoach")]
    [InlineData("HubGroupVisibility")]
    [InlineData("DiscoveryEnabled")]
    [InlineData("DiscoveryIntervalHours")]
    [InlineData("StartListIntervalHours")]
    public void Get_ExistingKey_ReturnsNonNull(string key)
    {
        var svc = Build();

        Assert.NotNull(svc.Get(key));
    }

    // ── Get: несуществующий ключ возвращает null ─────────────────────────────

    [Fact]
    public void Get_MissingKey_ReturnsNull()
    {
        var svc = Build();

        Assert.Null(svc.Get("NonExistentKey"));
    }

    // ── GetValue: корректный int парсится ────────────────────────────────────

    [Fact]
    public void GetValue_ValidIntKey_ReturnsParsedValue()
    {
        var svc = Build();

        var value = svc.GetValue<int>("SchemaCacheTTL", -1);

        Assert.Equal(10, value);
    }

    // ── GetValue: отсутствующий ключ — возвращается fallback ─────────────────

    [Fact]
    public void GetValue_MissingKey_ReturnsFallback()
    {
        var svc = Build();

        var value = svc.GetValue<int>("NonExistentKey", 42);

        Assert.Equal(42, value);
    }

    // ── Update: валидное bool-значение — true ────────────────────────────────

    [Fact]
    public void Update_ValidBoolValue_ReturnsTrueAndPersists()
    {
        var svc = Build();

        var ok = svc.Update("MaintenanceMode", "true");

        Assert.True(ok);
        Assert.Equal("true", svc.Get("MaintenanceMode")!.Value);
    }

    // ── Update: некорректный тип — false, значение не меняется ───────────────

    [Fact]
    public void Update_InvalidBoolValue_ReturnsFalse()
    {
        var svc = Build();

        var ok = svc.Update("MaintenanceMode", "notabool");

        Assert.False(ok);
        Assert.Equal("false", svc.Get("MaintenanceMode")!.Value);
    }

    // ── Update: несуществующий ключ — false ──────────────────────────────────

    [Fact]
    public void Update_MissingKey_ReturnsFalse()
    {
        var svc = Build();

        var ok = svc.Update("GhostKey", "value");

        Assert.False(ok);
    }

    // ── Update: ResultsLoadMode — только full/paged/client ────────────────────

    [Theory]
    [InlineData("full")]
    [InlineData("paged")]
    [InlineData("client")]
    public void Update_ResultsLoadMode_ValidValue_ReturnsTrue(string value)
    {
        var svc = Build();

        var ok = svc.Update("ResultsLoadMode", value);

        Assert.True(ok);
        Assert.Equal(value, svc.Get("ResultsLoadMode")!.Value);
    }

    [Theory]
    [InlineData("FULL")] // регистр важен — клиент сравнивает строго
    [InlineData("pagedd")]
    [InlineData("")]
    public void Update_ResultsLoadMode_InvalidValue_ReturnsFalse(string value)
    {
        var svc = Build();

        var ok = svc.Update("ResultsLoadMode", value);

        Assert.False(ok);
        Assert.Equal("client", svc.Get("ResultsLoadMode")!.Value);
    }
}
