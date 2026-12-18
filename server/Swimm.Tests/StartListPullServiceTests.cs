using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Забор стартового протокола (docs/plans/start-list-plan.md, шаг С4): программа дня + заплывы
/// → заявки. Провайдер подменён, сети нет.
/// </summary>
public partial class StartListPullServiceTests
{
    private const int OrgCompId = 16786;
    private const int LogligId = 14208;

    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name).Options);

    /// <summary>Провайдер-заглушка: отдаёт заранее заданные сетку и стартовые протоколы.</summary>
    private sealed class FakeProvider(
        IReadOnlyList<LogligDisciplineGridRowDto> grid,
        Dictionary<int, LogligStartListDto> startLists,
        HashSet<int>? failing = null,
        Func<int, DiscoveredDetails>? details = null) : ICompetitionDiscoveryProvider
    {
        public int DetailsCalls { get; private set; }

        public Task<IReadOnlyList<LogligDisciplineGridRowDto>> FetchDisciplineGridAsync(
            int logligId, CancellationToken ct = default) => Task.FromResult(grid);

        public Task<byte[]> FetchDisciplineSplitPdfAsync(int logligId, int disciplineId, CancellationToken ct = default)
            => throw new NotSupportedException();

        /// <summary>Какие заплывы спрашивали, по порядку (ранняя остановка).</summary>
        public List<int> StartListCalls { get; } = [];

        public Task<LogligStartListDto> FetchStartListAsync(int disciplineId, CancellationToken ct = default)
        {
            StartListCalls.Add(disciplineId);
            if (failing?.Contains(disciplineId) == true)
                throw new InvalidOperationException("сеть отвалилась");
            return Task.FromResult(startLists[disciplineId]);
        }

        /// <summary>Общий лист дня («SL»): null — провайдер его не умеет (как умолчание интерфейса).</summary>
        public Func<DateOnly, LogligStartListSheetDto>? Sheet { get; init; }

        public List<DateOnly> SheetCalls { get; } = [];

        public Task<LogligStartListSheetDto> FetchStartListSheetAsync(int logligId, DateOnly day, CancellationToken ct = default)
        {
            SheetCalls.Add(day);
            return Sheet is null
                ? throw new NotSupportedException("SL не умеем")
                : Task.FromResult(Sheet(day));
        }

        /// <summary>Общий лист всех дней одним запросом («הכל»): в <see cref="SheetCalls"/> — подпись (первый день).</summary>
        public Task<LogligStartListSheetDto> FetchStartListSheetAllAsync(int logligId, DateOnly firstDay, CancellationToken ct = default)
        {
            SheetCalls.Add(firstDay);
            return Sheet is null
                ? throw new NotSupportedException("SL не умеем")
                : Task.FromResult(Sheet(firstDay));
        }

        public Task<IReadOnlyList<DiscoveredListItem>> FetchListAsync(bool finished, int? year = null, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<DiscoveredDetails> FetchDetailsAsync(int orgCompId, CancellationToken ct = default)
        {
            DetailsCalls++;
            return details is null
                ? throw new NotSupportedException("детальную страницу читать не должны")
                : Task.FromResult(details(orgCompId));
        }
        public Task<byte[]> FetchResultsPdfAsync(int logligId, string culture = "he-IL", CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<int>> FetchEventIdsAsync(int logligId, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<LogligEventResultsDto> FetchEventResultsAsync(int eventId, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private static LogligDisciplineGridRowDto Event(
        int disciplineId, int number = 1, string style = "freestyle", string distance = "50",
        string gender = "female", string ageBand = "10", bool relay = false,
        DateTime? startAt = null) =>
        new(disciplineId, number, $"{distance} стиль", $"категория {ageBand}", style, distance,
            gender, ageBand, relay, null, startAt ?? new DateTime(2026, 2, 19, 10, 6, 0), 0, 0);

    private static LogligStartListRowDto Row(
        int heat, int lane, int? logligId, string name, int? year = 2016,
        string club = "Клуб", string? seed = "01:42.72", string? heatStart = "10:06") =>
        new(heat, lane, logligId, name, year, club, seed, "timed-final", heatStart);

    private static LogligStartListDto StartList(params LogligStartListRowDto[] rows) =>
        new("Соревнование", "19/02/2026", "50 стиль", "freestyle", "50", false, rows);

    private static async Task<SwimmDbContext> SeedAsync(string name, Action<SwimmDbContext>? extra = null)
    {
        var db = CreateDb(name);
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition
        {
            OrgCompId = OrgCompId,
            LogligId = LogligId,
            Name = "Чемпионат",
            DateStart = new DateTime(2026, 2, 19),
            DateEnd = new DateTime(2026, 2, 19)
        });
        db.Clubs.Add(new Club { Name = "Клуб", NameEn = "Club" });
        db.Styles.Add(new Style { Name = "freestyle" });
        extra?.Invoke(db);
        await db.SaveChangesAsync();
        return db;
    }

    /// <summary>
    /// Регламент-заглушка. По умолчанию — «ссылки на регламент нет»: это самый частый
    /// живой ответ, и забор обязан работать без него.
    /// </summary>
    private sealed class FakeRegulations(RegulationFetchDto? result = null) : IRegulationFetchService
    {
        public int Calls { get; private set; }

        public Task<RegulationFetchDto> FetchAsync(int logligId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(result ?? new RegulationFetchDto(false, null, null, "регламента нет"));
        }
    }

    private static RegulationFetchDto Championship(bool isChampionship, string url = "https://loglig/reg.pdf") =>
        new(true, url, new RegulationAnalysisDto(false, false, isChampionship, []));

    private static StartListPullService Service(
        SwimmDbContext db, ICompetitionDiscoveryProvider provider,
        IRegulationFetchService? regulations = null) =>
        new(db, provider, regulations ?? new FakeRegulations(), NullLogger<StartListPullService>.Instance);

    // ── :2053 закрыт настройкой (09.12.2026) ────────────────────────────────

    [Fact]
    public async Task Pull_Port2053Off_RefusesWithoutJournalRow_LastPdfPullStaysLast()
    {
        await using var db = await SeedAsync(nameof(Pull_Port2053Off_RefusesWithoutJournalRow_LastPdfPullStaysLast));
        db.StartListPulls.Add(new Swimm.Domain.Entities.StartListPull
        {
            OrgCompId = OrgCompId, PulledAt = DateTime.UtcNow.AddMinutes(-1), Events = 32, Entries = 254, Status = "ok", Error = "Из PDF «SL»",
        });
        await db.SaveChangesAsync();
        var settings = new AdminSettingsService(new Microsoft.Extensions.Caching.Memory.MemoryCache(
            Microsoft.Extensions.Options.Options.Create(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())));
        settings.Update(Swimm.Application.Mapping.OutboundPaceRules.Loglig2053ManualKey, "false");
        var provider = new FakeProvider(SixEvents(), Lists());

        var report = await new StartListPullService(db, provider, new FakeRegulations(), NullLogger<StartListPullService>.Instance, settings: settings)
            .PullAsync(OrgCompId, new StartListPullOptions(), default);

        Assert.Equal(StartListPullStatus.Error, report.Status);
        Assert.Contains("Loglig2053ManualEnabled", report.Error);
        Assert.Empty(provider.StartListCalls);
        var pull = Assert.Single(db.StartListPulls.AsNoTracking());
        Assert.Equal("ok", pull.Status);
    }

    // ── Ранняя остановка у дальних стартов (07.12.2026) ─────────────────────

    /// <summary>Программа из шести заплывов: первая — эстафета, дальше личные 2…6.</summary>
    private static LogligDisciplineGridRowDto[] SixEvents() =>
    [
        Event(1, number: 1, relay: true), Event(2, number: 2), Event(3, number: 3),
        Event(4, number: 4), Event(5, number: 5), Event(6, number: 6)
    ];

    private static Dictionary<int, LogligStartListDto> Lists(params int[] seeded) =>
        Enumerable.Range(1, 6).ToDictionary(
            id => id,
            id => seeded.Contains(id) ? StartList(Row(1, 4, 1000 + id, $"Пловец {id}")) : StartList());

    [Fact]
    public async Task Pull_StopEarly_NoSeed_AsksOnlyFirstThreeIndividualEvents()
    {
        await using var db = await SeedAsync(nameof(Pull_StopEarly_NoSeed_AsksOnlyFirstThreeIndividualEvents));
        var provider = new FakeProvider(SixEvents(), Lists());

        var report = await Service(db, provider).PullAsync(OrgCompId, new StartListPullOptions(StopEarlyIfNoSeed: true), default);

        // Эстафета №1 отодвинута в конец: личные сеют раньше.
        Assert.Equal([2, 3, 4], provider.StartListCalls);
        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Equal(6, report.Events);
        Assert.Equal(3, report.EventsFetched);
        Assert.Contains("ранняя остановка", report.Error);
    }

    [Fact]
    public async Task Pull_StopEarly_SeedInProbe_GoesOnToAllEvents()
    {
        await using var db = await SeedAsync(nameof(Pull_StopEarly_SeedInProbe_GoesOnToAllEvents));
        var provider = new FakeProvider(SixEvents(), Lists(3, 6));

        var report = await Service(db, provider).PullAsync(OrgCompId, new StartListPullOptions(StopEarlyIfNoSeed: true), default);

        Assert.Equal(6, provider.StartListCalls.Count);
        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Equal(2, report.Entries);
    }

    [Fact]
    public async Task Pull_StopEarly_ProbeRequestFailed_GoesOnToAllEvents()
    {
        // Сбой пробы — не «посева нет»: решать по двум ответам из трёх нельзя, идём до конца.
        await using var db = await SeedAsync(nameof(Pull_StopEarly_ProbeRequestFailed_GoesOnToAllEvents));
        var provider = new FakeProvider(SixEvents(), Lists(6), failing: [3]);

        var report = await Service(db, provider).PullAsync(OrgCompId, new StartListPullOptions(StopEarlyIfNoSeed: true), default);

        Assert.Equal(6, provider.StartListCalls.Count);
        Assert.Equal(StartListPullStatus.Partial, report.Status);
        Assert.Equal(1, report.Entries);
    }

    [Fact]
    public async Task Pull_FullMode_NoSeed_AsksEveryEvent()
    {
        // Кнопка и CLI: полный обход, как раньше.
        await using var db = await SeedAsync(nameof(Pull_FullMode_NoSeed_AsksEveryEvent));
        var provider = new FakeProvider(SixEvents(), Lists());

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal([1, 2, 3, 4, 5, 6], provider.StartListCalls);
        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Contains("у всех заплывов пуст", report.Error);
    }

    // ── «Сначала SL» (08.12.2026) ────────────────────────────────────────────

    private static readonly StartListPullOptions SheetFirstFar = new(StopEarlyIfNoSeed: true, SheetFirst: true);

    private static Func<DateOnly, LogligStartListSheetDto> SheetOf(string? fingerprint) =>
        day => new LogligStartListSheetDto(day, fingerprint is null, fingerprint);

    private static string HashOf(string fingerprint) =>
        Swimm.Application.Mapping.StartListSheetRules.Combine(
            [new LogligStartListSheetDto(new DateOnly(2026, 2, 19), false, fingerprint)]).Hash;

    [Fact]
    public async Task Pull_SheetFirst_SheetEmpty_AsksNoEvents()
    {
        await using var db = await SeedAsync(nameof(Pull_SheetFirst_SheetEmpty_AsksNoEvents));
        var provider = new FakeProvider(SixEvents(), Lists()) { Sheet = SheetOf(null) };

        var report = await Service(db, provider).PullAsync(OrgCompId, SheetFirstFar, default);

        Assert.Equal([new DateOnly(2026, 2, 19)], provider.SheetCalls);
        Assert.Empty(provider.StartListCalls);
        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Equal(StartListSheetOutcome.Empty, report.Sheet);
        Assert.Equal(6, report.Events);
        Assert.Null((await db.StartListPulls.SingleAsync()).SourceHash);
    }

    [Fact]
    public async Task Pull_SheetFirst_SameAsLastOk_SkipsEventsAndKeepsCounts()
    {
        await using var db = await SeedAsync(nameof(Pull_SheetFirst_SameAsLastOk_SkipsEventsAndKeepsCounts), d =>
        {
            d.StartListPulls.Add(new StartListPull
            {
                OrgCompId = OrgCompId, PulledAt = DateTime.UtcNow.AddHours(-6), Status = StartListPullStatus.Ok,
                Events = 6, Entries = 40, SourceHash = HashOf("A")
            });
            // Сорвавшийся целиком забор базу не трогал — сравниваем с удачным до него.
            d.StartListPulls.Add(new StartListPull
            {
                OrgCompId = OrgCompId, PulledAt = DateTime.UtcNow.AddHours(-3), Status = StartListPullStatus.Error,
                Error = "сеть"
            });
        });
        var provider = new FakeProvider(SixEvents(), Lists(2)) { Sheet = SheetOf("A") };

        var report = await Service(db, provider).PullAsync(OrgCompId, SheetFirstFar, default);

        Assert.Empty(provider.StartListCalls);
        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Equal(StartListSheetOutcome.Unchanged, report.Sheet);
        Assert.Equal((6, 40, 0, 0, 0), (report.Events, report.Entries, report.Added, report.Removed, report.Moved));
        var row = await db.StartListPulls.OrderByDescending(p => p.Id).FirstAsync();
        Assert.Equal((StartListPullStatus.Ok, 40, HashOf("A")), (row.Status, row.Entries, row.SourceHash));
    }

    [Fact]
    public async Task Pull_SheetFirst_Changed_FullWalkWithoutEarlyStop_StoresHash()
    {
        await using var db = await SeedAsync(nameof(Pull_SheetFirst_Changed_FullWalkWithoutEarlyStop_StoresHash), d =>
            d.StartListPulls.Add(new StartListPull
            {
                OrgCompId = OrgCompId, PulledAt = DateTime.UtcNow.AddHours(-6), Status = StartListPullStatus.Ok,
                Events = 6, Entries = 1, SourceHash = HashOf("A")
            }));
        // Посеяна только эстафета №1 — ранняя остановка её бы не дождалась; SL сказал «посев есть», идём до конца.
        var provider = new FakeProvider(SixEvents(), Lists(1)) { Sheet = SheetOf("B") };

        var report = await Service(db, provider).PullAsync(OrgCompId, SheetFirstFar, default);

        Assert.Equal(6, provider.StartListCalls.Count);
        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Equal(StartListSheetOutcome.Changed, report.Sheet);
        Assert.Equal(1, report.Entries);
        var row = await db.StartListPulls.OrderByDescending(p => p.Id).FirstAsync();
        Assert.Equal(HashOf("B"), row.SourceHash);
    }

    [Fact]
    public async Task Pull_SheetFirst_SameHashButLastWasPartial_WalksEvents()
    {
        await using var db = await SeedAsync(nameof(Pull_SheetFirst_SameHashButLastWasPartial_WalksEvents), d =>
            d.StartListPulls.Add(new StartListPull
            {
                OrgCompId = OrgCompId, PulledAt = DateTime.UtcNow.AddHours(-6), Status = StartListPullStatus.Partial,
                Events = 6, Entries = 1, SourceHash = HashOf("A")
            }));
        var provider = new FakeProvider(SixEvents(), Lists(2)) { Sheet = SheetOf("A") };

        var report = await Service(db, provider).PullAsync(OrgCompId, SheetFirstFar, default);

        Assert.Equal(6, provider.StartListCalls.Count);
        Assert.Equal(StartListSheetOutcome.Changed, report.Sheet);
    }

    [Fact]
    public async Task Pull_SheetFirst_SheetFails_FallsBackToEarlyStopProbe()
    {
        await using var db = await SeedAsync(nameof(Pull_SheetFirst_SheetFails_FallsBackToEarlyStopProbe));
        var provider = new FakeProvider(SixEvents(), Lists());   // Sheet = null → бросает

        var report = await Service(db, provider).PullAsync(OrgCompId, SheetFirstFar, default);

        Assert.Single(provider.SheetCalls);
        Assert.Equal([2, 3, 4], provider.StartListCalls);
        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Equal(StartListSheetOutcome.Failed, report.Sheet);
    }

    [Fact]
    public async Task Pull_SheetFirst_TwoDayProgramme_AsksOneSheetForAllDays()
    {
        // Программа на два дня: общий лист «הכל» — один запрос на все дни (18.12.2026; раньше — по запросу на день).
        await using var db = await SeedAsync(nameof(Pull_SheetFirst_TwoDayProgramme_AsksOneSheetForAllDays));
        LogligDisciplineGridRowDto[] grid =
        [
            Event(1, startAt: new DateTime(2026, 2, 19, 10, 0, 0)),
            Event(2, number: 2, startAt: new DateTime(2026, 2, 20, 10, 0, 0)),
        ];
        var provider = new FakeProvider(grid, Lists()) { Sheet = SheetOf(null) };

        await Service(db, provider).PullAsync(OrgCompId, SheetFirstFar, default);

        Assert.Equal([new DateOnly(2026, 2, 19)], provider.SheetCalls);
    }

    [Fact]
    public async Task Pull_FullMode_NeverAsksSheet()
    {
        await using var db = await SeedAsync(nameof(Pull_FullMode_NeverAsksSheet));
        var provider = new FakeProvider(SixEvents(), Lists(2)) { Sheet = SheetOf("A") };

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Empty(provider.SheetCalls);
        Assert.Equal(StartListSheetOutcome.NotAsked, report.Sheet);
        Assert.Null((await db.StartListPulls.SingleAsync()).SourceHash);
    }

    // ── Основной путь ────────────────────────────────────────────────────────

    /// <summary>
    /// Регрессия: у заплыва не назначено время старта → дата дня берётся из «Входящих»,
    /// а там DateStart приходит из timestamptz с Kind=Utc. Колонка CompDate календарная,
    /// и Npgsql на такой паре бросал ArgumentException — забор падал целиком (пример из
    /// жизни: compID 16787, соседние округа того же чемпионата затянулись нормально).
    /// InMemory-провайдер исключения не бросает, поэтому проверяем сам Kind.
    /// </summary>
    [Fact]
    public async Task Pull_EventWithoutStartTime_CompDateIsCalendarKind()
    {
        await using var db = await SeedAsync(nameof(Pull_EventWithoutStartTime_CompDateIsCalendarKind));
        db.DiscoveredCompetitions.Single().DateStart =
            DateTime.SpecifyKind(new DateTime(2026, 2, 16), DateTimeKind.Utc);
        await db.SaveChangesAsync();

        var provider = new FakeProvider(
            [Event(76321, startAt: null)],
            new() { [76321] = StartList(Row(2, 5, 297591, "אביגייל יבסייב", heatStart: null)) });

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Equal(DateTimeKind.Unspecified, (await db.CompetitionEntries.SingleAsync()).CompDate.Kind);
    }

    [Fact]
    public async Task Pull_WritesEntries_AndKeepsCompetitionsUntouched()
    {
        await using var db = await SeedAsync(nameof(Pull_WritesEntries_AndKeepsCompetitionsUntouched));
        var provider = new FakeProvider(
            [Event(76321)],
            new() { [76321] = StartList(Row(2, 5, 297591, "אביגייל יבסייב")) });

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Equal(1, report.Added);

        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(OrgCompId, entry.OrgCompId);
        Assert.Equal(76321, entry.OrgDisciplineId);
        Assert.Equal(2, entry.Heat);
        Assert.Equal(5, entry.Lane);
        Assert.Equal("50", entry.Distance);
        Assert.Equal("female", entry.Gender);
        Assert.Equal(CompetitionEntryStatus.Entered, entry.Status);

        // Главное решение схемы: справочник соревнований до старта не трогаем, иначе
        // соревнование выпадет из автозабора результатов (BulkPullService).
        Assert.Null(entry.CompetitionId);
        Assert.Equal(0, await db.Competitions.CountAsync());
    }

    [Fact]
    public async Task Pull_ConvertsHeatTimeFromIsraelLocalToUtc()
    {
        await using var db = await SeedAsync(nameof(Pull_ConvertsHeatTimeFromIsraelLocalToUtc));
        var provider = new FakeProvider(
            [Event(76321, startAt: new DateTime(2026, 2, 19, 10, 0, 0))],
            new() { [76321] = StartList(Row(2, 5, 1, "Пловец", heatStart: "10:09")) });

        await Service(db, provider).PullAsync(OrgCompId);

        // Февраль — зимнее время, Израиль UTC+2: 10:09 местного = 08:09 UTC.
        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(new DateTime(2026, 2, 19, 8, 9, 0, DateTimeKind.Utc), entry.HeatStartAt);
    }

    [Fact]
    public async Task Pull_HeatsAheadOfProgramme_ShiftedToProgrammeKeepingSpacing()
    {
        // Р89, И-57: compID 16891 — событие №28 в программе на 18:48, а в Start list у заплывов
        // 00:26 и 00:28. Первый заплыв встаёт на время программы, шаг между заплывами — свой.
        await using var db = await SeedAsync(nameof(Pull_HeatsAheadOfProgramme_ShiftedToProgrammeKeepingSpacing));
        var provider = new FakeProvider(
            [Event(85713, startAt: new DateTime(2026, 2, 19, 18, 48, 0))],
            new() { [85713] = StartList(
                Row(1, 3, 1, "Первый", heatStart: "00:26"),
                Row(2, 3, 2, "Второй", heatStart: "00:28")) });

        await Service(db, provider).PullAsync(OrgCompId);

        // Февраль, UTC+2: 18:48 и 18:50 местного.
        var times = await db.CompetitionEntries.OrderBy(e => e.Heat).Select(e => e.HeatStartAt).ToListAsync();
        Assert.Equal(
            [new DateTime(2026, 2, 19, 16, 48, 0, DateTimeKind.Utc), new DateTime(2026, 2, 19, 16, 50, 0, DateTimeKind.Utc)],
            times);
    }

    [Theory]
    [InlineData(15, 23, 30, "15:23")]   // программа с секундами, заплыв — минуты: не расхождение
    [InlineData(0, 13, 0, "00:13")]     // ночное время и в программе (№9 у 16891) — сверять не с чем
    [InlineData(10, 0, 0, "10:09")]     // заплыв позже программы — обычное дело
    public async Task Pull_HeatsNotAheadOfProgramme_KeptAsPrinted(int hour, int minute, int second, string heat)
    {
        await using var db = await SeedAsync($"{nameof(Pull_HeatsNotAheadOfProgramme_KeptAsPrinted)}_{heat}");
        var provider = new FakeProvider(
            [Event(76321, startAt: new DateTime(2026, 2, 19, hour, minute, second))],
            new() { [76321] = StartList(Row(1, 3, 1, "Пловец", heatStart: heat)) });

        await Service(db, provider).PullAsync(OrgCompId);

        var printed = TimeOnly.Parse(heat);
        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(new DateTime(2026, 2, 19).Add(printed.ToTimeSpan()).AddHours(-2), entry.HeatStartAt);
    }

    [Fact]
    public async Task Pull_TakesDayFromEventStart_NotFromEventRange()
    {
        // У многодневки день заплыва зашит в его собственное время старта — это точнее,
        // чем дата начала всего события.
        await using var db = await SeedAsync(nameof(Pull_TakesDayFromEventStart_NotFromEventRange));
        db.DiscoveredCompetitions.Single().DateEnd = new DateTime(2026, 2, 21);
        await db.SaveChangesAsync();
        var provider = new FakeProvider(
            [Event(1, startAt: new DateTime(2026, 2, 21, 9, 0, 0))],
            new() { [1] = StartList(Row(1, 1, 1, "Пловец", heatStart: "09:00")) });

        await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(new DateTime(2026, 2, 21), (await db.CompetitionEntries.SingleAsync()).CompDate);
    }

    // ── Пловцы ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Pull_MatchesSwimmerByLogligId_NotByName()
    {
        // Имя в источнике только на иврите и печатается иначе, чем у нас, — держаться надо
        // за loglig-id со ссылки.
        await using var db = await SeedAsync(nameof(Pull_MatchesSwimmerByLogligId_NotByName), d =>
            d.Swimmers.Add(new Swimmer
            {
                LastName = "Совсем", FirstName = "Другое", BirthYear = 2016, LogligId = 297591
            }));

        var provider = new FakeProvider(
            [Event(76321)],
            new() { [76321] = StartList(Row(2, 5, 297591, "אביגייל יבסייב")) });

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(0, report.SwimmersCreated);
        var swimmer = await db.Swimmers.SingleAsync();
        Assert.Equal((await db.CompetitionEntries.SingleAsync()).SwimmerId, swimmer.Id);
    }

    [Fact]
    public async Task Pull_StampsLogligIdOnKnownSwimmerThatLacksIt()
    {
        // Побочная выгода забора: у 755 пловцов loglig-id нет, а в заявке он есть всегда.
        await using var db = await SeedAsync(nameof(Pull_StampsLogligIdOnKnownSwimmerThatLacksIt), d =>
            d.Swimmers.Add(new Swimmer { LastName = "כהן", FirstName = "עלמה", BirthYear = 2016 }));

        var provider = new FakeProvider(
            [Event(76321)],
            new() { [76321] = StartList(Row(2, 3, 424242, "עלמה כהן")) });

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(0, report.SwimmersCreated);
        Assert.Equal(1, report.SwimmersStamped);
        var swimmer = await db.Swimmers.SingleAsync();
        Assert.Equal(424242, swimmer.LogligId);
        Assert.Equal("startlist", swimmer.LogligIdSource);
    }

    [Fact]
    public async Task Pull_CreatesNewcomerOnce_EvenAcrossSeveralEvents()
    {
        // Ребёнок записан в три заплыва. Без общей корзины новичков он завёлся бы трижды —
        // и получил бы три карточки вместо одной.
        await using var db = await SeedAsync(nameof(Pull_CreatesNewcomerOnce_EvenAcrossSeveralEvents));
        var provider = new FakeProvider(
            [Event(1, number: 1), Event(2, number: 2), Event(3, number: 3)],
            new()
            {
                [1] = StartList(Row(1, 1, null, "ניב בשן")),
                [2] = StartList(Row(1, 2, null, "ניב בשן")),
                [3] = StartList(Row(1, 3, null, "ניב בשן"))
            });

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(1, report.SwimmersCreated);
        Assert.Equal(1, await db.Swimmers.CountAsync());
        Assert.Equal(3, await db.CompetitionEntries.CountAsync());
    }

    // ── Клубы ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Pull_UnknownClub_GoesToNoClub_AndIsCounted()
    {
        // Клубы из стартового протокола НЕ заводятся: матчинг-по-имени с созданием — это
        // ровно то, что плодило клубы-дубли (инцидент И-13).
        await using var db = await SeedAsync(nameof(Pull_UnknownClub_GoesToNoClub_AndIsCounted));
        var provider = new FakeProvider(
            [Event(76321)],
            new() { [76321] = StartList(Row(1, 1, 1, "Пловец", club: "Клуб, которого у нас нет")) });

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(1, report.ClubsUnmatched);
        Assert.DoesNotContain(await db.Clubs.ToListAsync(), c => c.Name == "Клуб, которого у нас нет");

        var entry = await db.CompetitionEntries.Include(e => e.Club).SingleAsync();
        Assert.Equal("No club", entry.Club.Name);
    }

    // ── Перезабор ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Repull_LaneChange_KeepsEntryIdAndCountsAsMove()
    {
        await using var db = await SeedAsync(nameof(Repull_LaneChange_KeepsEntryIdAndCountsAsMove), d =>
            d.Swimmers.Add(new Swimmer { LastName = "Ф", FirstName = "И", BirthYear = 2016, LogligId = 1 }));

        var before = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(1, 3, 1, "Пловец")) });
        await Service(db, before).PullAsync(OrgCompId);
        var originalId = (await db.CompetitionEntries.SingleAsync()).Id;

        var after = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(2, 5, 1, "Пловец")) });
        var report = await Service(db, after).PullAsync(OrgCompId);

        Assert.Equal(1, report.Moved);
        Assert.Equal(0, report.Added);
        Assert.Equal(0, report.Removed);

        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(originalId, entry.Id);   // заявка не потеряла себя при пересеве
        Assert.Equal(2, entry.Heat);
        Assert.Equal(5, entry.Lane);
    }

    [Fact]
    public async Task Repull_Scratch_RemovesOnlyThatEntry()
    {
        await using var db = await SeedAsync(nameof(Repull_Scratch_RemovesOnlyThatEntry), d =>
        {
            d.Swimmers.Add(new Swimmer { LastName = "А", FirstName = "А", BirthYear = 2016, LogligId = 1 });
            d.Swimmers.Add(new Swimmer { LastName = "Б", FirstName = "Б", BirthYear = 2016, LogligId = 2 });
        });

        var before = new FakeProvider([Event(76321)],
            new() { [76321] = StartList(Row(1, 3, 1, "Первый"), Row(1, 4, 2, "Второй")) });
        await Service(db, before).PullAsync(OrgCompId);

        var after = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(1, 3, 1, "Первый")) });
        var report = await Service(db, after).PullAsync(OrgCompId);

        Assert.Equal(1, report.Removed);
        Assert.Equal(1, report.Unchanged);
        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(3, entry.Lane);
    }

    [Fact]
    public async Task Repull_IsIdempotent()
    {
        await using var db = await SeedAsync(nameof(Repull_IsIdempotent), d =>
            d.Swimmers.Add(new Swimmer { LastName = "Ф", FirstName = "И", BirthYear = 2016, LogligId = 1 }));

        var provider = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(1, 3, 1, "Пловец")) });
        await Service(db, provider).PullAsync(OrgCompId);
        var second = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(0, second.Added);
        Assert.Equal(0, second.Removed);
        Assert.Equal(1, second.Unchanged);
        Assert.Equal(1, await db.CompetitionEntries.CountAsync());
    }

    [Fact]
    public async Task Repull_UnreadDiscipline_IsNotWipedOut()
    {
        // Оборванная сеть на середине не должна выглядеть как «все снялись»: сверка идёт
        // ТОЛЬКО по успешно прочитанным заплывам.
        await using var db = await SeedAsync(nameof(Repull_UnreadDiscipline_IsNotWipedOut), d =>
            d.Swimmers.Add(new Swimmer { LastName = "Ф", FirstName = "И", BirthYear = 2016, LogligId = 1 }));

        var lists = new Dictionary<int, LogligStartListDto>
        {
            [1] = StartList(Row(1, 3, 1, "Пловец")),
            [2] = StartList(Row(1, 4, 1, "Пловец"))
        };
        await Service(db, new FakeProvider([Event(1), Event(2, number: 2)], lists)).PullAsync(OrgCompId);
        Assert.Equal(2, await db.CompetitionEntries.CountAsync());

        var flaky = new FakeProvider([Event(1), Event(2, number: 2)], lists, failing: [2]);
        var report = await Service(db, flaky).PullAsync(OrgCompId);

        Assert.Equal(StartListPullStatus.Partial, report.Status);
        Assert.Equal(0, report.Removed);
        Assert.Equal(2, await db.CompetitionEntries.CountAsync());
    }

    // ── Ожидаемые состояния источника ────────────────────────────────────────

    private static async Task<SwimmDbContext> SeedWithoutLogligIdAsync(string name)
    {
        var db = CreateDb(name);
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition
        {
            OrgCompId = OrgCompId, Name = "Будущий старт",
            DateStart = new DateTime(2026, 10, 22), DateEnd = new DateTime(2026, 10, 22)
        });
        db.Clubs.Add(new Club { Name = "Клуб", NameEn = "Club" });
        db.Styles.Add(new Style { Name = "freestyle" });
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task Pull_WithoutLogligId_ReadsDetailsPageItself_AndPulls()
    {
        // И-54 (compID 16853): iframe на comp.asp был, но страницу дочитывает только фон,
        // а фон живёт лишь в ProdAdmin. Кнопка обязана дочитать её сама, а не слать админа
        // к «Обновить».
        await using var db = await SeedWithoutLogligIdAsync(nameof(Pull_WithoutLogligId_ReadsDetailsPageItself_AndPulls));
        var provider = new FakeProvider(
            [Event(84669, startAt: new DateTime(2026, 10, 22, 16, 30, 0))],
            new() { [84669] = StartList(Row(1, 4, 129737, "הודיה מנשורי")) },
            details: _ => new DiscoveredDetails("ליגה הפועל בית שמש", "בריכת קאנטרי בית שמש", 15748, 1));

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(1, provider.DetailsCalls);
        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Equal(15748, report.LogligId);
        var discovered = await db.DiscoveredCompetitions.SingleAsync();
        Assert.Equal(15748, discovered.LogligId);
        Assert.Equal("בריכת קאנטרי בית שמש", discovered.Venue);
        Assert.Null(discovered.LastError);
        Assert.Equal(1, await db.CompetitionEntries.CountAsync());
    }

    [Fact]
    public async Task Pull_NoIframeOnFreshPage_IsEmptyNotError()
    {
        // Программа ещё не выложена — «тянуть пока нечего», а не сбой: иначе админка
        // краснеет всю неделю до соревнования.
        await using var db = await SeedWithoutLogligIdAsync(nameof(Pull_NoIframeOnFreshPage_IsEmptyNotError));
        var provider = new FakeProvider([], new(),
            details: _ => new DiscoveredDetails("Будущий старт", null, null, 1));

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Contains("федерация её ещё не выложила", report.Error);
        Assert.Equal(0, await db.CompetitionEntries.CountAsync());
    }

    [Fact]
    public async Task Pull_DetailsPageUnreadable_IsErrorWithReason()
    {
        // Сеть/вёрстка — это сбой, и его текст должен дойти до админа, а не утонуть в
        // «нет loglig-id».
        await using var db = await SeedWithoutLogligIdAsync(nameof(Pull_DetailsPageUnreadable_IsErrorWithReason));
        var provider = new FakeProvider([], new(),
            details: _ => throw new InvalidOperationException("isr.org.il/comp.asp: заголовок comp_title не найден"));

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(StartListPullStatus.Error, report.Status);
        Assert.Contains("comp_title", report.Error);
        Assert.Contains("comp_title", (await db.DiscoveredCompetitions.SingleAsync()).LastError);
    }

    [Fact]
    public async Task Pull_KnownLogligId_DoesNotRereadDetailsPage()
    {
        // Детальную страницу дочитываем только когда loglig-id нет: лишний запрос к
        // федерации на каждый плановый забор не нужен.
        await using var db = await SeedAsync(nameof(Pull_KnownLogligId_DoesNotRereadDetailsPage));
        var provider = new FakeProvider([Event(1)], new() { [1] = StartList() });

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Equal(0, provider.DetailsCalls);
    }

    [Fact]
    public async Task Pull_EventDateOutsideCompetitionDays_FallsBackToCompetitionDay()
    {
        // И-54: у compID 16853 (22.10) заплыв №1 стоит в сетке на «15/10/2026 16:30».
        // Поверь мы этой дате — заявки уехали бы на неделю раньше, в прошлое. Такое время
        // считаем неназначенным: день — DateStart, времени старта нет.
        await using var db = await SeedWithoutLogligIdAsync(nameof(Pull_EventDateOutsideCompetitionDays_FallsBackToCompetitionDay));
        (await db.DiscoveredCompetitions.SingleAsync()).LogligId = LogligId;
        await db.SaveChangesAsync();

        var provider = new FakeProvider(
            [Event(84669, startAt: new DateTime(2026, 10, 15, 16, 30, 0))],
            new() { [84669] = StartList(Row(1, 4, 129737, "הודיה מנשורי", heatStart: "16:30")) });

        await Service(db, provider).PullAsync(OrgCompId);

        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(new DateTime(2026, 10, 22), entry.CompDate);
        Assert.Null(entry.HeatStartAt);
    }

    [Theory]
    [InlineData(23, true)]    // день после DateEnd — второй день, которого нет у федерации (16854)
    [InlineData(25, true)]    // край окна: DateEnd + 3
    [InlineData(26, false)]   // дальше — опечатка, а не день соревнования
    public async Task Pull_EventDateShortlyAfterCompetitionEnd_IsTrusted(int day, bool trusted)
    {
        // Р86, поправка 21.10: compID 16854 на isr.org.il — однодневка 23.10, а у loglig
        // заплывы №37–70 стоят на 24.10. Это второй день, а не опечатка.
        await using var db = await SeedWithoutLogligIdAsync($"{nameof(Pull_EventDateShortlyAfterCompetitionEnd_IsTrusted)}_{day}");
        (await db.DiscoveredCompetitions.SingleAsync()).LogligId = LogligId;
        await db.SaveChangesAsync();

        var provider = new FakeProvider(
            [Event(85316, startAt: new DateTime(2026, 10, day, 9, 0, 0))],
            new() { [85316] = StartList(Row(1, 4, 129737, "הודיה מנשורי", heatStart: "09:00")) });

        await Service(db, provider).PullAsync(OrgCompId);

        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(new DateTime(2026, 10, trusted ? day : 22), entry.CompDate);
        Assert.Equal(trusted, entry.HeatStartAt is not null);
    }

    [Fact]
    public async Task Pull_ProgrammePublishedButNotSeeded_IsEmptyNotError()
    {
        await using var db = await SeedAsync(nameof(Pull_ProgrammePublishedButNotSeeded_IsEmptyNotError));
        var provider = new FakeProvider([Event(76321)], new() { [76321] = StartList() });

        var report = await Service(db, provider).PullAsync(OrgCompId);

        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Equal(1, report.Events);
        // Админ должен понять, что заявки у федерации ЕСТЬ и что ждём: посев, а не кнопку.
        Assert.Contains("נרשמים", report.Error);
        Assert.Contains("повторите ближе к старту", report.Error);
    }

    [Fact]
    public async Task Pull_SavesProgrammeTotals_RegisteredAndParticipants()
    {
        await using var db = await SeedAsync(nameof(Pull_SavesProgrammeTotals_RegisteredAndParticipants));
        var provider = new FakeProvider(
            [Event(76321) with { Registered = 5, Participants = 0 }, Event(76322, number: 2) with { Registered = 7, Participants = 0 }],
            new() { [76321] = StartList(), [76322] = StartList() });

        await Service(db, provider).PullAsync(OrgCompId);

        // Суммы граф «סה"כ נרשמים» / «סה"כ משתתפים» — для status_details страницы «что качать».
        var discovered = await db.DiscoveredCompetitions.AsNoTracking().SingleAsync(d => d.OrgCompId == OrgCompId);
        Assert.Equal((12, 0), (discovered.LogligRegistered, discovered.LogligParticipants));
        Assert.NotNull(discovered.LogligCountsAt);
    }

    [Fact]
    public async Task Pull_UnknownCompetition_IsError()
    {
        await using var db = CreateDb(nameof(Pull_UnknownCompetition_IsError));

        var report = await Service(db, new FakeProvider([], new())).PullAsync(999);

        Assert.Equal(StartListPullStatus.Error, report.Status);
        Assert.NotNull(report.Error);
    }

    // ── Журнал ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task EveryPull_WritesJournalRow_EvenWhenNothingCame()
    {
        // «Почему вчера ничего не приехало» иначе не разобрать — та же роль, что у
        // ImportReconciliation для импорта результатов.
        await using var db = CreateDb(nameof(EveryPull_WritesJournalRow_EvenWhenNothingCame));

        await Service(db, new FakeProvider([], new())).PullAsync(777);

        var pull = await db.StartListPulls.SingleAsync();
        Assert.Equal(777, pull.OrgCompId);
        Assert.Equal(StartListPullStatus.Error, pull.Status);
        Assert.NotNull(pull.Error);
    }

    [Fact]
    public async Task SuccessfulPull_JournalCarriesTheCounters()
    {
        await using var db = await SeedAsync(nameof(SuccessfulPull_JournalCarriesTheCounters), d =>
            d.Swimmers.Add(new Swimmer { LastName = "Ф", FirstName = "И", BirthYear = 2016, LogligId = 1 }));

        var provider = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(1, 3, 1, "Пловец")) });
        await Service(db, provider).PullAsync(OrgCompId);

        var pull = await db.StartListPulls.SingleAsync();
        Assert.Equal(StartListPullStatus.Ok, pull.Status);
        Assert.Equal(1, pull.Events);
        Assert.Equal(1, pull.Entries);
        Assert.Equal(1, pull.Added);
        Assert.Null(pull.Error);
    }

    // ── Справка о старте: чемпионат по регламенту + разминка руками (Т1) ──────

    [Fact]
    public async Task Pull_WritesChampionshipFlagFromRegulation()
    {
        await using var db = await SeedAsync(nameof(Pull_WritesChampionshipFlagFromRegulation));
        var provider = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(1, 3, 1, "Пловец")) });

        await Service(db, provider, new FakeRegulations(Championship(true))).PullAsync(OrgCompId);

        var info = await db.CompetitionMeetInfos.SingleAsync();
        Assert.Equal(OrgCompId, info.OrgCompId);
        Assert.True(info.IsChampionship);
        Assert.True(info.ChampionshipEffective);
        Assert.Equal("https://loglig/reg.pdf", info.RegulationUrl);
        Assert.NotNull(info.RegulationCheckedAt);
    }

    /// <summary>
    /// Главное, ради чего заведён <c>IsChampionshipOverride</c>: забор идемпотентен и
    /// запускается до последнего дня. Если бы он писал в то же поле, ручное решение админа
    /// («это не чемпионат») жило бы до следующего прогона. Разминку забор не трогает вовсе —
    /// она вводится руками.
    /// </summary>
    [Fact]
    public async Task Pull_DoesNotOverwriteManualOverrideOrWarmUps()
    {
        var day = new DateTime(2026, 2, 19);
        await using var db = await SeedAsync(nameof(Pull_DoesNotOverwriteManualOverrideOrWarmUps), d =>
            d.CompetitionMeetInfos.Add(new CompetitionMeetInfo
            {
                OrgCompId = OrgCompId,
                IsChampionship = false,
                IsChampionshipOverride = false,
                WarmUps = { new CompetitionWarmUp { OrgCompId = OrgCompId, Date = day, WarmUpAt = new DateTime(2026, 2, 19, 6, 0, 0, DateTimeKind.Utc) } }
            }));

        var provider = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(1, 3, 1, "Пловец")) });
        await Service(db, provider, new FakeRegulations(Championship(true))).PullAsync(OrgCompId);

        var info = await db.CompetitionMeetInfos.Include(m => m.WarmUps).SingleAsync();
        Assert.True(info.IsChampionship);              // что определил забор
        Assert.False(info.IsChampionshipOverride);     // что решил админ
        Assert.False(info.ChampionshipEffective);      // показываем решение админа
        Assert.Equal(new DateTime(2026, 2, 19, 6, 0, 0, DateTimeKind.Utc), info.WarmUps.Single().WarmUpAt);
    }

    /// <summary>
    /// «Регламента нет» — не то же самое, что «не чемпионат»: ссылку на תקנון ставят не всем,
    /// и оборванная сеть не должна менять вид витрины.
    /// </summary>
    [Fact]
    public async Task Pull_RegulationMissing_KeepsPreviousChampionshipFlag()
    {
        await using var db = await SeedAsync(nameof(Pull_RegulationMissing_KeepsPreviousChampionshipFlag), d =>
            d.CompetitionMeetInfos.Add(new CompetitionMeetInfo
            {
                OrgCompId = OrgCompId,
                IsChampionship = true,
                // Смотрели давно — значит пойдём смотреть снова.
                RegulationCheckedAt = DateTime.UtcNow.AddDays(-30)
            }));

        var provider = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(1, 3, 1, "Пловец")) });
        await Service(db, provider).PullAsync(OrgCompId);

        Assert.True((await db.CompetitionMeetInfos.SingleAsync()).IsChampionship);
    }

    /// <summary>Свежую справку не перечитываем: регламент не меняется, а PDF качается.</summary>
    [Fact]
    public async Task Pull_FreshMeetInfo_DoesNotRefetchRegulation()
    {
        await using var db = await SeedAsync(nameof(Pull_FreshMeetInfo_DoesNotRefetchRegulation), d =>
            d.CompetitionMeetInfos.Add(new CompetitionMeetInfo
            {
                OrgCompId = OrgCompId,
                RegulationCheckedAt = DateTime.UtcNow.AddHours(-1)
            }));

        var regulations = new FakeRegulations(Championship(true));
        var provider = new FakeProvider([Event(76321)], new() { [76321] = StartList(Row(1, 3, 1, "Пловец")) });
        await Service(db, provider, regulations).PullAsync(OrgCompId);

        Assert.Equal(0, regulations.Calls);
    }
}
