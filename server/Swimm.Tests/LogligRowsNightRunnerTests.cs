using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Swimm.API.Services;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Ночь :2053 (этап 2б, loglig-2b-night-queue-spec §7): постановка всегда; уровень 1 / выключатель / «закрыт до» — ночь
/// не идёт; иначе шаги в порядке таблицы, каждому — его остаток, под пометкой цели; первый отказ обрывает ночь.
/// Шаги — фейки (их работа — в своих тестах), сеть не нужна.
/// </summary>
public class LogligRowsNightRunnerTests
{
    private sealed class FakeStep(string row, World world) : ILogligNightStep
    {
        public string Row => row;
        public int? Room { get; private set; }
        public string? Purpose { get; private set; }
        public int Spend { get; init; } = 1;
        public string? Refuse { get; init; }

        public Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct)
        {
            Room = room;
            Purpose = Loglig2053Purpose.Current;
            world.Calls.Add(row);
            for (var i = 0; i < Spend; i++) Loglig2053Stop.CountSent();
            if (Refuse is { } why) Loglig2053Stop.Note(why);
            return Task.FromResult(new LogligNightStepReport(row, 0, $"{LogligNightRules.Label(row)} ok"));
        }
    }

    private sealed class World
    {
        public readonly List<string> Calls = [];
        public readonly Dictionary<string, int> Rooms = new()
        {
            [Loglig2053Rows.ClubNew] = 2, [Loglig2053Rows.HeatPages] = 20, [Loglig2053Rows.GenderCard] = 10,
            [Loglig2053Rows.Verify] = 3, [Loglig2053Rows.Scale] = 24, [Loglig2053Rows.Splits] = 40, [Loglig2053Rows.ClubRepeat] = 2,
        };
        public readonly Mock<ILogligNightQueue> Queue = new();
        public readonly Dictionary<string, DateTime> Blocked = new();
        public readonly AdminSettingsService Settings = new(new MemoryCache(Options.Create(new MemoryCacheOptions())));
        public readonly Dictionary<string, FakeStep> Steps = new();

        public World(int level = 2)
        {
            Settings.Update(LogligLevels.SettingKey, level.ToString());
            Settings.Update(LogligCardGenderRule.SettingKey, "true");   // в реестре по умолчанию false
            Queue.Setup(q => q.EnqueueAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LogligNightEnqueueReport(3, 1, 0, 0));
            Queue.Setup(q => q.CountsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LogligNightQueueCounts(5, 1, 0, 0, 10, 2));
            foreach (var row in LogligNightRules.Rows) Steps[row] = new FakeStep(row, this);
        }

        public FakeStep this[string row] { set => Steps[row] = value; }

        public LogligRowsNightRunner Runner()
        {
            var budget = new Mock<ILoglig2053Budget>();
            budget.Setup(b => b.RoomAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string row, CancellationToken _) => Rooms.GetValueOrDefault(row));
            var pace = new Mock<IOutboundPaceStatus>();
            pace.Setup(p => p.BlockedHosts).Returns(Blocked);
            var services = new ServiceCollection()
                .AddScoped(_ => Queue.Object)
                .AddSingleton<ISettingsService>(Settings);
            foreach (var step in Steps.Values) services.AddScoped<ILogligNightStep>(_ => step);
            var sp = services.BuildServiceProvider();
            return new LogligRowsNightRunner(sp.GetRequiredService<IServiceScopeFactory>(), budget.Object, pace.Object,
                NullLogger<LogligRowsNightRunner>.Instance);
        }
    }

    [Fact]
    public async Task Level1_OnlyEnqueue_NoSteps()
    {
        var w = new World(level: 1);

        var report = await w.Runner().RunAsync();

        Assert.Empty(w.Calls);
        Assert.Equal(LogligNightRules.LevelOneText, report.NotRunning);
        w.Queue.Verify(q => q.EnqueueAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal($"поставлено 4, ночь не идёт: {LogligNightRules.LevelOneText} · в очереди 5", LogligNightRules.Summary(report));
    }

    [Fact]
    public async Task SwitchedOffOrBlocked_NotRunning()
    {
        var off = new World();
        off.Settings.Update(OutboundPaceRules.Loglig2053ManualKey, "false");   // вне фона — ручной выключатель
        var r1 = await off.Runner().RunAsync();
        Assert.Contains("Loglig2053ManualEnabled", r1.NotRunning);
        Assert.Empty(off.Calls);

        var blocked = new World();
        blocked.Blocked[LogligNightRules.BlockKey] = DateTime.UtcNow.AddHours(2);
        var r2 = await blocked.Runner().RunAsync();
        Assert.Contains("закрыт до", r2.NotRunning);
        Assert.Empty(blocked.Calls);
    }

    [Fact]
    public async Task Steps_InTableOrder_EachWithItsRoomAndPurpose_RequestsCounted()
    {
        var w = new World();
        w[Loglig2053Rows.HeatPages] = new FakeStep(Loglig2053Rows.HeatPages, w) { Spend = 7 };

        var report = await w.Runner().RunAsync();

        Assert.Equal([Loglig2053Rows.ClubNew, Loglig2053Rows.HeatPages, Loglig2053Rows.GenderCard, Loglig2053Rows.Verify, Loglig2053Rows.Scale,
            Loglig2053Rows.Splits, Loglig2053Rows.ClubRepeat],
            w.Calls);
        Assert.All(w.Steps.Values, s => Assert.Equal(s.Row, s.Purpose));
        Assert.Equal((2, 20, 24), (w.Steps[Loglig2053Rows.ClubNew].Room, w.Steps[Loglig2053Rows.HeatPages].Room, w.Steps[Loglig2053Rows.Scale].Room));
        Assert.Equal(13, report.Requests);   // 1 + 7 + 1 + 1 + 1 + 1 + 1 — по обработчику очереди
        Assert.Null(report.Stopped);
        Assert.StartsWith("запросов 13 · поставлено 4 · клуб ok · страницы ok", LogligNightRules.Summary(report));
    }

    [Fact]
    public async Task SmallRoom_StepNotReached_VerifyBelow3_ScaleBelow24_Zero()
    {
        var w = new World();
        w.Rooms[Loglig2053Rows.Verify] = 2;
        w.Rooms[Loglig2053Rows.Scale] = 23;
        w.Rooms[Loglig2053Rows.GenderCard] = 0;

        var report = await w.Runner().RunAsync();

        Assert.Equal([Loglig2053Rows.ClubNew, Loglig2053Rows.HeatPages, Loglig2053Rows.Splits, Loglig2053Rows.ClubRepeat], w.Calls);
        var texts = report.Steps.ToDictionary(s => s.Row, s => s.Text);
        Assert.Equal("пол: не дошли — остаток 0 / число вида 0", texts[Loglig2053Rows.GenderCard]);
        Assert.Equal("проверка id: не дошли — остаток 2, нужно от 3", texts[Loglig2053Rows.Verify]);
        Assert.Equal("шкала: не дошли — остаток 23, нужно от 24", texts[Loglig2053Rows.Scale]);
    }

    [Fact]
    public async Task Refusal_StopsTheNight_RestNotReached()
    {
        var w = new World();
        w[Loglig2053Rows.HeatPages] = new FakeStep(Loglig2053Rows.HeatPages, w) { Refuse = "дневной потолок 60 из 60" };

        var report = await w.Runner().RunAsync();

        Assert.Equal([Loglig2053Rows.ClubNew, Loglig2053Rows.HeatPages], w.Calls);
        Assert.Equal("дневной потолок 60 из 60", report.Stopped);
        Assert.All(report.Steps.Skip(2), s => Assert.Contains("ночь оборвана", s.Text));
        Assert.Contains("ночь оборвана: дневной потолок 60 из 60", LogligNightRules.Summary(report));
    }

    [Fact]
    public async Task Toggles_SwitchOffTheirSteps()
    {
        var w = new World();
        w.Settings.Update(JobNames.Get(JobNames.SwimmerClubCheck).EnabledKey, "false");
        w.Settings.Update(JobNames.Get(JobNames.LogligVerify).EnabledKey, "false");
        w.Settings.Update(LogligCardGenderRule.SettingKey, "false");

        var report = await w.Runner().RunAsync();

        Assert.Equal([Loglig2053Rows.HeatPages, Loglig2053Rows.Scale, Loglig2053Rows.Splits], w.Calls);
        Assert.Contains("выключено (SwimmerClubCheckEnabled)", report.Steps.Single(s => s.Row == Loglig2053Rows.ClubNew).Text);
    }

    [Fact]
    public async Task DryRun_NoEnqueue_NoSteps_SaysWhatWouldRun()
    {
        var w = new World();
        w.Rooms[Loglig2053Rows.Verify] = 1;

        var report = await w.Runner().RunAsync(dryRun: true);

        Assert.Empty(w.Calls);
        w.Queue.Verify(q => q.EnqueueAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.Equal("клуб: пошёл бы, остаток 2", report.Steps[0].Text);
        Assert.Contains("не дошли", report.Steps.Single(s => s.Row == Loglig2053Rows.Verify).Text);
    }

    [Fact]
    public async Task Enqueue_OnlyQueue()
    {
        var w = new World(level: 1);
        var r = await w.Runner().EnqueueAsync();
        Assert.Equal(3, r.Added);
        Assert.Empty(w.Calls);
    }
}
