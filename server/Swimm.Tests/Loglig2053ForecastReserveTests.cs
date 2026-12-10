using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.LogligBudget;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Настоящий резерв заборам у потолка дня (docs/plans/loglig-week-budget-plan.md §3, §6): сегодняшняя строка прогноза по
/// дням; сбой прогона — исключение доходит до потолка, и тот считает «резерв = потолок». Сервис прогноза — только база,
/// кэш на 5 минут, исключение не кэшируется. Сеть — только фейки. Декабрь: Израиль UTC+2.
/// </summary>
public class Loglig2053ForecastReserveTests
{
    private static readonly Uri Card = new("https://loglig.com:2053/Players/Details/1");
    private static readonly Uri Sl = new("https://loglig.com:2053/LeagueTable/GenerateSwimmingAllStartList/1");

    private sealed class FakeForecast(Func<LogligDaysForecast> get) : ILogligDayForecastService
    {
        public int Calls { get; private set; }
        public Task<LogligDaysForecast> GetDaysAsync(int days, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(get());
        }
    }

    private static Loglig2053ForecastReserve Reserve(ILogligDayForecastService forecast)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => forecast);
        return new Loglig2053ForecastReserve(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());
    }

    private static LogligDaysForecast Today(LogligMandatory m) =>
        new(DateTime.UtcNow, [new LogligDayForecastDay(new DateOnly(2026, 12, 10), m)]);

    [Fact]
    public async Task Reserve_is_todays_remaining_mandatory()
    {
        var reserve = Reserve(new FakeForecast(() => Today(new LogligMandatory(Sl: 3, Regulation: 2, Standings: 1, Programme: 3))));
        Assert.Equal(9, await reserve.TodayAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Forecast_failure_reaches_budget_and_reserve_becomes_cap()
    {
        var reserve = Reserve(new FakeForecast(() => throw new InvalidOperationException("база лежит")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reserve.TodayAsync(CancellationToken.None));

        var kit = new Loglig2053TestKit(runsPulls: true, reserve: reserve);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Card));
        Assert.Contains("оставлен заборам (ушло 0, заборам 30, потолок 30)", ex.Message);
        await kit.Client.GetAsync(Sl); // обязательный идёт
        Assert.Equal(1, kit.Network.Calls);
    }

    // ── Сервис прогноза: база, кэш, исключение ─────────────────────────

    private sealed class FakeStartLists(Func<StartListSweepPlan> plan) : IStartListScheduleService
    {
        public int Calls { get; private set; }
        public Task<StartListSweepReport> RunAsync(int daysAhead, DateTime? previousRunAt = null, CancellationToken ct = default,
            StartListSweepOptions? options = null) => throw new NotSupportedException();
        public Task<StartListSweepPlan> GetPlanAsync(int daysAhead, StartListSweepOptions options, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(plan());
        }
    }

    private sealed class FakeResultsAuto(IReadOnlyList<ResultsAutoCandidate> rows) : IResultsAutoService
    {
        public Task<ResultsAutoTickReport> RunTickAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResultsAutoTickReport> RunOnceAsync(ResultsAutoRunOptions options, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<ResultsAutoCandidate>> ListCandidatesAsync(CancellationToken ct = default) => Task.FromResult(rows);
    }

    private static SwimmDbContext Db(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options);

    // 10.12 10:00 UTC = 12:00 по Израилю.
    private static readonly KitClock Clock = new(new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero));

    private static StartListSweepPlanRow PlanRow(DateTime dateStart, int perCheck) =>
        new(1, "גביע", dateStart, dateStart, 1, true, false, "tooEarly", null, null, null, null, perCheck, false);

    private static AdminSettingsService Settings(bool results = false)
    {
        var s = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        Assert.True(s.Update(JobNames.Get(JobNames.StartList).EnabledKey, "true"));
        Assert.True(s.Update(OutboundPaceRules.Loglig2053JobsKey, "true"));
        if (results) Assert.True(s.Update(ResultsAutoModes.SettingKey, ResultsAutoModes.Import));
        return s;
    }

    [Fact]
    public async Task Service_failure_is_not_cached_and_result_is_cached_five_minutes()
    {
        var fail = true;
        var tomorrow = new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc);
        var startLists = new FakeStartLists(() => fail
            ? throw new InvalidOperationException("база лежит")
            : new StartListSweepPlan(Clock.Now(), 1, 3, 3, false, [PlanRow(tomorrow, 2)]));
        var cache = new MemoryCache(new MemoryCacheOptions());
        using var db = Db(nameof(Service_failure_is_not_cached_and_result_is_cached_five_minutes));
        var service = new LogligDayForecastService(Settings(), startLists, new FakeResultsAuto([]), new JobRunStore(db), new FakeLogligSplitProbe(), db, cache, Clock);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetDaysAsync(1));
        fail = false;
        var f = await service.GetDaysAsync(1);
        // Старт завтра: слот 06:00 сегодня прошёл без забора — пора сейчас, плюс 20:00; × 2 даты федерации.
        Assert.Equal(4, f.RemainingToday.Sl);
        await service.GetDaysAsync(1);
        Assert.Equal(2, startLists.Calls);
    }

    [Fact]
    public async Task Service_reads_stored_regulation_and_results_rows()
    {
        using var db = Db(nameof(Service_reads_stored_regulation_and_results_rows));
        db.DiscoveredCompetitions.AddRange(
            new DiscoveredCompetition { Id = 1, OrgCompId = 501, Name = "גביע", DateStart = new(2026, 12, 10), DateEnd = new(2026, 12, 10) },
            new DiscoveredCompetition { Id = 2, OrgCompId = 502, Name = "גביע ב", DateStart = new(2026, 12, 11), DateEnd = new(2026, 12, 11) });
        db.CompetitionMeetInfos.Add(new CompetitionMeetInfo { OrgCompId = 501, RegulationAnalysisJson = "{}" });
        await db.SaveChangesAsync();
        ResultsAutoCandidate Row(int id, int day) =>
            new(id, "גביע", "new", Disciplines.Swimming, 100 + id, new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2026, 12, day, 0, 0, 0, DateTimeKind.Utc), false, false, null, null, null);

        var service = new LogligDayForecastService(Settings(results: true),
            new FakeStartLists(() => new StartListSweepPlan(Clock.Now(), 1, 3, 3, false, [])),
            new FakeResultsAuto([Row(1, 10), Row(2, 11)]), new JobRunStore(db), new FakeLogligSplitProbe(), db, new MemoryCache(new MemoryCacheOptions()), Clock);

        var f = await service.GetDaysAsync(2);
        Assert.Equal(3, f.Days[0].Mandatory.Total); // программа, регламент, зачёт
        Assert.Equal(3, f.Days[1].Mandatory.Total); // цена та же: один запрос регламента на заход
    }

    [Fact]
    public async Task Switched_off_2053_for_jobs_reserves_nothing()
    {
        var s = Settings(results: true);
        Assert.True(s.Update(OutboundPaceRules.Loglig2053JobsKey, "false"));
        using var db = Db(nameof(Switched_off_2053_for_jobs_reserves_nothing));
        var startLists = new FakeStartLists(() => throw new InvalidOperationException("не должны спрашивать"));
        var service = new LogligDayForecastService(s, startLists, new FakeResultsAuto([]), new JobRunStore(db), new FakeLogligSplitProbe(), db,
            new MemoryCache(new MemoryCacheOptions()), Clock);
        Assert.Equal(0, (await service.GetDaysAsync(3)).Days.Sum(d => d.Mandatory.Total));
        Assert.Equal(0, startLists.Calls);
    }
}
