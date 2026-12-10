using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.API.Services;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Прогон ночной службы loglig-rows-night: по каждому старту шаг игроков (trigger night), за ним пол;
/// сбой одного старта не останавливает следующих; бюджет ночи — остаток на следующую ночь.
/// </summary>
public class LogligRowsNightRunnerTests
{
    private static readonly DateTime At = new(2026, 12, 7, 20, 0, 0, DateTimeKind.Utc);

    private sealed class World
    {
        public readonly Mock<ILogligRowsNightService> Plan = new();
        public readonly Mock<ILogligRowPlayerService> Rows = new();
        public readonly Mock<ILogligCardGenderService> Genders = new();
        public readonly Mock<ICompetitionLoglig2053Marks> Marks = new();
        public readonly Dictionary<string, bool> Settings = new();

        public World(params LogligRowsNightDay[] days)
        {
            Plan.Setup(p => p.PendingDaysAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(days);
            Rows.Setup(r => r.StampAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
                .ReturnsAsync(new LogligRowPlayerReport(true, "ok", Requests: 36, Written: 200, LinkedCards: 3));
            Rows.Setup(r => r.StampDayAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
                .ReturnsAsync(new LogligRowPlayerReport(true, "ok дня", Requests: 10, Written: 50));
            var g = new LogligCardGenderReport(2, 1, 4, 0, 0, 0, 0, 0, 2, 0, 0, "пол ok", []);
            Genders.Setup(s => s.FillAfterImportAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(g);
            Genders.Setup(s => s.FillDayAfterImportAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync(g);
        }

        public LogligRowsNightRunner Runner(TimeSpan? budget = null)
        {
            var settings = new Mock<ISettingsService>();
            settings.Setup(s => s.GetValue(It.IsAny<string>(), It.IsAny<bool>()))
                .Returns((string key, bool fallback) => Settings.TryGetValue(key, out var v) ? v : fallback);
            var sp = new ServiceCollection()
                .AddScoped(_ => Plan.Object)
                .AddScoped(_ => Rows.Object)
                .AddScoped(_ => Genders.Object)
                .AddScoped(_ => Marks.Object)
                .AddSingleton(settings.Object)
                .BuildServiceProvider();
            return new LogligRowsNightRunner(sp.GetRequiredService<IServiceScopeFactory>(), NullLogger<LogligRowsNightRunner>.Instance)
            {
                RunBudget = budget ?? TimeSpan.FromMinutes(60),
            };
        }
    }

    [Fact]
    public async Task EachCompetition_RowPlayersThenGender_WithNightTrigger()
    {
        var w = new World(
            new(21, 500, 500, 41431, null, At), new(22, null, 500, 41431, null, At),   // одно соревнование, два дня
            new(1911, null, 465, 9961, 9963, At));                                      // день-сосед
        var order = new List<string>();
        w.Rows.Setup(r => r.StampAsync(500, LogligRowsNightRules.Trigger, It.IsAny<CancellationToken>(), LogligRowPlayerRules.ReadBudget))
            .Callback(() => order.Add("rows:500"))
            .ReturnsAsync(new LogligRowPlayerReport(true, "ok", Requests: 36, Written: 200, LinkedCards: 3));
        w.Genders.Setup(s => s.FillAfterImportAsync(500, It.IsAny<CancellationToken>()))
            .Callback(() => order.Add("gender:500"))
            .ReturnsAsync(new LogligCardGenderReport(2, 1, 4, 0, 0, 0, 0, 0, 2, 0, 0, "пол ok", []));

        var report = await w.Runner().RunAsync();

        Assert.Equal(["rows:500", "gender:500"], order);
        w.Rows.Verify(r => r.StampAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()), Times.Once);
        w.Rows.Verify(r => r.StampDayAsync(1911, 9963, LogligRowsNightRules.Trigger, It.IsAny<CancellationToken>(), LogligRowPlayerRules.ReadBudget), Times.Once);
        w.Genders.Verify(s => s.FillDayAfterImportAsync(1911, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal((2, 2, 0, 0), (report.Pending, report.Done, report.Failed, report.NotReached));
        Assert.Equal((36 + 2 + 10 + 2, 250, 3, 2), (report.Requests, report.RowsWritten, report.CardsLinked, report.GenderSet));
    }

    [Fact]
    public async Task GenderToggleOff_OnlyRowPlayers()
    {
        var w = new World(new LogligRowsNightDay(21, 500, null, 41431, null, At));
        w.Settings[LogligCardGenderRule.SettingKey] = false;

        var report = await w.Runner().RunAsync();

        Assert.Equal(1, report.Done);
        w.Genders.Verify(s => s.FillAfterImportAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // Сбой (исключение или «не состоялся») одного старта — в счёт «не удалось», следующий идёт, пол у сбойного не берём.
    [Fact]
    public async Task Failure_DoesNotStopNext()
    {
        var w = new World(new(1, 101, null, 1, null, At), new(2, 102, null, 2, null, At.AddMinutes(1)),
            new(3, 103, null, 3, null, At.AddMinutes(2)));
        w.Rows.Setup(r => r.StampAsync(101, It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ThrowsAsync(new HttpRequestException("loglig 429"));
        w.Rows.Setup(r => r.StampAsync(102, It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .ReturnsAsync(new LogligRowPlayerReport(false, "у соревнования нет loglig-id"));

        var report = await w.Runner().RunAsync();

        Assert.Equal((3, 1, 2), (report.Pending, report.Done, report.Failed));
        w.Genders.Verify(s => s.FillAfterImportAsync(103, It.IsAny<CancellationToken>()), Times.Once);
        w.Genders.Verify(s => s.FillAfterImportAsync(It.IsIn(101, 102), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Contains(report.Lines, l => l.StartsWith("compID 102: игроки не записаны — у соревнования нет loglig-id"));
    }

    [Fact]
    public async Task BudgetSpent_NextCompetitionWaitsForNextNight()
    {
        var w = new World(new(1, 101, null, 1, null, At), new(2, 102, null, 2, null, At.AddMinutes(1)));
        w.Rows.Setup(r => r.StampAsync(101, It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()))
            .Returns(async () => { await Task.Delay(80); return new LogligRowPlayerReport(true, "ok"); });

        var report = await w.Runner(TimeSpan.FromMilliseconds(30)).RunAsync();

        Assert.Equal((2, 1, 1), (report.Pending, report.Done, report.NotReached));
        w.Rows.Verify(r => r.StampAsync(102, It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<TimeSpan?>()), Times.Never);
        Assert.Contains(report.Lines, l => l.Contains("compID 102") && l.Contains("следующей ночью"));
    }

    [Fact]
    public async Task NothingPending_NoLogligCalls()
    {
        var w = new World();

        var report = await w.Runner().RunAsync();

        Assert.Equal(0, report.Pending);
        Assert.Empty(w.Rows.Invocations);
        Assert.Empty(w.Genders.Invocations);
    }

    // Уровень 1 (10.12.2026): без запросов к loglig дни обхода помечаются «затянуто без :2053».
    [Fact]
    public async Task MarkPending_MarksDays_NoLogligCalls()
    {
        var w = new World(new(21, 500, 500, 41431, null, At), new(22, null, 500, 41431, null, At), new(23, 600, 600, 41500, null, At));
        w.Marks.Setup(m => m.MarkAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<CancellationToken>())).ReturnsAsync(3);

        Assert.Equal(3, await w.Runner().MarkPendingAsync());

        w.Marks.Verify(m => m.MarkAsync(It.Is<IReadOnlyCollection<int>>(ids => ids.Order().SequenceEqual(new[] { 21, 22, 23 })),
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Empty(w.Rows.Invocations);
        Assert.Empty(w.Genders.Invocations);
    }

    [Fact]
    public async Task MarkPending_NothingPending_NoMarks()
    {
        var w = new World();

        Assert.Equal(0, await w.Runner().MarkPendingAsync());
        Assert.Empty(w.Marks.Invocations);
    }
}
