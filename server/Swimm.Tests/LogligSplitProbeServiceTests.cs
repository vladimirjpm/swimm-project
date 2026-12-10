using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.LogligBudget;
using Xunit;

namespace Swimm.Tests;

/// <summary>Сервис пробы промежуточных (этап 2а): InMemory + фейковые провайдер и источник, на loglig никто не ходит.</summary>
public class LogligSplitProbeServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 18, 0, 0, TimeSpan.Zero);

    private sealed record AuditRow(string Action, string EntityId, string Summary);

    private sealed class Rig
    {
        public SwimmDbContext Db { get; } = new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Mock<ICompetitionDiscoveryProvider> Provider { get; } = new();
        public Mock<ILogligSplitProbeSource> Source { get; } = new();
        public AdminSettingsService Settings { get; } = new(new MemoryCache(Options.Create(new MemoryCacheOptions())));
        public List<AuditRow> Audit { get; } = [];
        public List<string?> Purposes { get; } = [];

        public LogligSplitProbeService Service(int level)
        {
            Settings.Update(LogligLevels.SettingKey, level.ToString());
            var audit = new Mock<IAdminAuditService>();
            audit.Setup(a => a.LogAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(),
                    It.IsAny<object?>(), It.IsAny<CancellationToken>()))
                .Callback((string action, string _, string? id, string? summary, object? _, CancellationToken _) =>
                    Audit.Add(new AuditRow(action, id!, summary!)))
                .Returns(Task.CompletedTask);
            var actor = new Mock<ICurrentActor>();
            actor.SetupGet(a => a.Name).Returns("auto:results-auto");
            return new LogligSplitProbeService(Db, Provider.Object, Source.Object, Settings, audit.Object, actor.Object,
                NullLogger<LogligSplitProbeService>.Instance, new KitClock(Now));
        }

        /// <summary>Однодневное соревнование compID <paramref name="org"/>, loglig-id = org + 1000, результат затянут вчера.</summary>
        public void Meet(int id, int org, bool championship = false, int importedHoursAgo = 24)
        {
            Db.Competitions.Add(new Competition
            {
                Id = id, OrgCompId = org, Name = $"м{id}", Date = "09/12/2026", PoolType = "25m", IsChampionship = championship,
            });
            Db.DiscoveredCompetitions.Add(new DiscoveredCompetition
            {
                OrgCompId = org, Name = $"м{id}", LogligId = org + 1000, DateStart = new DateTime(2026, 12, 9), DateEnd = new DateTime(2026, 12, 9),
            });
            Db.Results.Add(new ResultRecord
            {
                Id = id * 100, CompetitionId = id, SwimmerId = 1, StyleId = 1, CompetitionDate = new DateTime(2026, 12, 9),
                Distance = "200", Gender = "male", TimeOriginal = "02:10.00",
            });
            Db.ImportHistory.Add(new ImportHistory
            {
                CompetitionId = id, ImportFileName = "f.pdf", ImportDate = Now.UtcDateTime.AddHours(-importedHoursAgo),
            });
            Db.SaveChanges();
        }

        public void Grid(int logligId, params (int Id, string Distance)[] rows) =>
            Provider.Setup(p => p.FetchDisciplineGridAsync(logligId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(rows.Select(r => new LogligDisciplineGridRowDto(
                    r.Id, r.Id, "", "", "freestyle", r.Distance, "M", "", false, null, null, 10, 10)).ToList());

        public void SourceReturns(LogligSplitProbeStep step) =>
            Source.Setup(s => s.ProbeDisciplineAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Callback(() => Purposes.Add(Loglig2053Purpose.Current))
                .ReturnsAsync(step);
    }

    [Fact]
    public async Task Championship_IsYesWithoutAnyRequest_AuditedOnce()
    {
        var rig = new Rig();
        rig.Meet(1, 500, championship: true);

        var report = await rig.Service(2).ProbePendingAsync(5);

        Assert.Equal(1, report.Yes);
        Assert.Equal(0, report.Requests);
        rig.Provider.VerifyNoOtherCalls();
        rig.Source.VerifyNoOtherCalls();
        var c = rig.Db.Competitions.Single();
        Assert.True(c.LogligHasSplits);
        Assert.NotNull(c.LogligSplitsProbedAt);
        var audit = Assert.Single(rig.Audit);
        Assert.Equal(LogligSplitProbeRules.AuditAction, audit.Action);
    }

    [Fact]
    public async Task Level2_OnePdfRequestUnderProbePurpose_AnswerWrittenToEveryDayOfTheRun()
    {
        var rig = new Rig();
        rig.Db.CompetitionEvents.Add(new CompetitionEvent { Id = 7, Name = "ев" });
        rig.Db.Competitions.Add(new Competition { Id = 2, EventId = 7, Name = "д2", Date = "10/12/2026", PoolType = "25m" });
        rig.Meet(1, 500);
        rig.Db.Competitions.Single(c => c.Id == 1).EventId = 7;
        rig.Db.DiscoveredCompetitions.Single().DateEnd = new DateTime(2026, 12, 10);
        rig.Db.SaveChanges();
        rig.Grid(1500, (11, "100"), (12, "400"), (13, "200"));
        rig.SourceReturns(LogligSplitProbeStep.Yes);

        var report = await rig.Service(2).ProbePendingAsync(5);

        Assert.Equal((1, 1), (report.Yes, report.Requests));
        // Самая длинная личная дисциплина, один запрос, пометка цели — «проба».
        rig.Source.Verify(s => s.ProbeDisciplineAsync(1500, 12, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal([Loglig2053Rows.Probe], rig.Purposes);
        Assert.All(rig.Db.Competitions, c => Assert.True(c.LogligHasSplits));
        Assert.Single(rig.Audit);
    }

    [Fact]
    public async Task Level3_TwoEmptyDisciplines_IsNo_FirstWithLapsStops()
    {
        var rig = new Rig();
        rig.Meet(1, 500);
        rig.Grid(1500, (11, "100"), (12, "400"), (13, "200"));
        rig.SourceReturns(LogligSplitProbeStep.Empty);

        var report = await rig.Service(3).ProbePendingAsync(5);

        Assert.Equal((0, 1, 2), (report.Yes, report.No, report.Requests));
        Assert.False(rig.Db.Competitions.Single().LogligHasSplits);
    }

    [Fact]
    public async Task PdfMissing_RaisesTries_NoAnswerYet()
    {
        var rig = new Rig();
        rig.Meet(1, 500);
        rig.Grid(1500, (12, "400"));
        rig.SourceReturns(LogligSplitProbeStep.PdfMissing);

        var report = await rig.Service(2).ProbePendingAsync(5);

        Assert.Equal(1, report.Unanswered);
        var c = rig.Db.Competitions.Single();
        Assert.Null(c.LogligHasSplits);
        Assert.Equal(1, c.LogligSplitsProbeTries);
    }

    [Fact]
    public async Task CapRefusal429_StopsThePass_TriesUntouched_RestNotReached()
    {
        var rig = new Rig();
        rig.Meet(1, 500, importedHoursAgo: 1);
        rig.Meet(2, 501, importedHoursAgo: 48);
        rig.Grid(1500, (12, "400"));
        rig.Grid(1501, (12, "400"));
        rig.Source.Setup(s => s.ProbeDisciplineAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("потолок", null, HttpStatusCode.TooManyRequests));

        var report = await rig.Service(2).ProbePendingAsync(5);

        Assert.Single(report.Results);
        Assert.Equal(1, report.NotReached);
        Assert.NotNull(report.StopReason);
        Assert.All(rig.Db.Competitions, c => Assert.Equal((null, 0), (c.LogligHasSplits, c.LogligSplitsProbeTries)));
        rig.Source.Verify(s => s.ProbeDisciplineAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task MaxRequests_CompetitionNotStartedWhenNotEnoughForAllItsDisciplines()
    {
        var rig = new Rig();
        rig.Meet(1, 500, importedHoursAgo: 1);
        rig.Meet(2, 501, importedHoursAgo: 48);
        rig.Grid(1500, (12, "400"), (13, "200"));
        rig.Grid(1501, (12, "400"), (13, "200"));
        rig.SourceReturns(LogligSplitProbeStep.Yes);

        // Уровень 3: на соревнование до 2 запросов. Остаток 2 → первое идёт (тратит 1), остаток 1 < 2 → второе не начато.
        var report = await rig.Service(3).ProbePendingAsync(2);

        Assert.Equal((1, 1, 1), (report.Results.Count, report.Requests, report.NotReached));
    }

    [Fact]
    public async Task Level1_NoProbe_AndOutOfWindowOrAnsweredAreNotWaiting()
    {
        var rig = new Rig();
        rig.Meet(1, 500);
        rig.Meet(2, 501, importedHoursAgo: 24 * 20);   // вне окна
        rig.Meet(3, 502);
        rig.Db.Competitions.Single(c => c.Id == 3).LogligHasSplits = false;
        rig.Db.SaveChanges();

        Assert.Same(LogligSplitProbeReport.Empty, await rig.Service(1).ProbePendingAsync(5));
        Assert.Equal([500], await rig.Service(2).ListPendingAsync());
        Assert.Equal(1, await rig.Service(2).PendingCountAsync(Now.UtcDateTime));
    }
}
