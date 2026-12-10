using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.LogligNight;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Шаг ночи <c>splits</c> (этап 3): остаток соблюдается, элемент дочитывается за две ночи, все запросы идут под видом
/// «промежуточные», отказ останавливает ночь (прочитанное доклеено), «все пусты» ставит ответ «нет». Сеть — подставная.
/// </summary>
public class LogligNightSplitsStepTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 0, 30, 0, DateTimeKind.Utc);

    private sealed class FakeSource(int disciplines) : ISplitSourceProvider
    {
        public List<string?> Purposes { get; } = [];
        public List<int> Asked { get; } = [];
        public int? StopAfter { get; set; }

        public Task<SplitSource> FetchAsync(int logligId, CancellationToken ct = default, bool askAll = false) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SplitSourceDiscipline>> PlanAsync(int logligId, CancellationToken ct = default)
        {
            Purposes.Add(Loglig2053Purpose.Current);
            return Task.FromResult<IReadOnlyList<SplitSourceDiscipline>>(Enumerable.Range(1, disciplines)
                .Select(i => new SplitSourceDiscipline(i, false, "freestyle", "100", "cat", "male")).ToList());
        }

        public Task<SplitSourcePortion> FetchPortionAsync(
            int logligId, IReadOnlyList<SplitSourceDiscipline> ids, int max, CancellationToken ct = default)
        {
            Purposes.Add(Loglig2053Purpose.Current);
            var take = ids.Take(Math.Min(max, StopAfter ?? int.MaxValue)).Select(d => d.DisciplineId).ToList();
            Asked.AddRange(take);
            var stopped = StopAfter is int s && ids.Count > s && max > s;
            return Task.FromResult(new SplitSourcePortion(new SplitSource([], [], "порция"), take, [], stopped));
        }
    }

    private static SwimmDbContext Db(bool someSplitsStored)
    {
        var db = new SwimmDbContext(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Competitions.Add(new Competition { Id = 1, OrgCompId = 1505, Name = "c", Date = "01/12/2026", PoolType = "25m", LogligHasSplits = true });
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition { OrgCompId = 1505, Name = "c", LogligId = 9505 });
        db.Results.Add(Row(1, ""));
        if (someSplitsStored) db.Results.Add(Row(2, "31.5;34.0"));
        db.LogligNightQueue.Add(new LogligNightItem
        {
            Kind = Loglig2053Rows.Splits, OrgCompId = 1505, LogligId = 9505, State = LogligNightQueueRules.Pending, QueuedAt = Now,
        });
        db.SaveChanges();
        return db;
    }

    private static ResultRecord Row(long id, string split) => new()
    {
        Id = id, CompetitionId = 1, SwimmerId = 1, ClubId = 1, StyleId = 1, CompetitionDate = new DateTime(2026, 12, 1),
        Distance = "100", Gender = "male", Heat = 1, Lane = 4, TimeOriginal = "1:00.00", TimeMillisecond = 60000, TimeSplit = split,
    };

    private static (LogligNightSplitsStep Step, Mock<ISplitAttachService> Attach) Step(SwimmDbContext db, FakeSource source)
    {
        var attach = new Mock<ISplitAttachService>();
        attach.Setup(a => a.AttachSourceAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<SplitSource>(), true,
                It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyCollection<int>?>()))
            .ReturnsAsync(new SplitAttachResult(true, 9505, [new SplitAttachDay(1, "c", "01/12/2026", 0, 3)],
                new SplitAttachReport(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), "ok"));
        return (new LogligNightSplitsStep(db, source, attach.Object, new Mock<IAdminAuditService>().Object,
            NullLogger<LogligNightSplitsStep>.Instance), attach);
    }

    [Fact]
    public async Task TwoNights_RoomRespected_ItemFinishedOnSecond_AllRequestsUnderSplitsPurpose()
    {
        await using var db = Db(someSplitsStored: true);
        var source = new FakeSource(5);
        var (step, attach) = Step(db, source);

        using var purpose = Loglig2053Purpose.Begin(Loglig2053Rows.Splits);
        var first = await step.RunAsync(3, CancellationToken.None);          // сетка + 2 дисциплины
        var afterFirst = await db.LogligNightQueue.AsNoTracking().SingleAsync();
        var second = await step.RunAsync(10, CancellationToken.None);        // сетка + 3 оставшиеся
        var afterSecond = await db.LogligNightQueue.AsNoTracking().SingleAsync();

        Assert.Equal(3, first.Requests);
        Assert.Equal((LogligNightQueueRules.Partial, "[3,4,5]", 5), (afterFirst.State, afterFirst.PagesJson, afterFirst.PagesTotal));
        Assert.Contains("compID 1505 — 2 из 5, осталось 3", first.Text);
        Assert.Equal(4, second.Requests);
        Assert.Equal((LogligNightQueueRules.Done, 2, 7), (afterSecond.State, afterSecond.Nights, afterSecond.Requests));
        Assert.Equal([1, 2, 3, 4, 5], source.Asked);                         // прочитанное второй раз не запрашивается
        Assert.All(source.Purposes, p => Assert.Equal(Loglig2053Rows.Splits, p));
        attach.Verify(a => a.AttachSourceAsync(1, 9505, It.IsAny<SplitSource>(), true, It.IsAny<CancellationToken>(),
            It.IsAny<IReadOnlyCollection<int>?>()), Times.Exactly(2));
        Assert.True((await db.Competitions.AsNoTracking().SingleAsync()).LogligHasSplits);   // отрезки в базе есть
    }

    [Fact]
    public async Task Refusal_StopsTheNight_WhatWasReadStaysAttached()
    {
        await using var db = Db(someSplitsStored: true);
        var source = new FakeSource(5) { StopAfter = 2 };
        var (step, attach) = Step(db, source);

        var report = await step.RunAsync(10, CancellationToken.None);

        Assert.True(report.Stopped);
        var item = await db.LogligNightQueue.AsNoTracking().SingleAsync();
        Assert.Equal((LogligNightQueueRules.Partial, "[3,4,5]"), (item.State, item.PagesJson));
        attach.Verify(a => a.AttachSourceAsync(1, 9505, It.IsAny<SplitSource>(), true, It.IsAny<CancellationToken>(),
            It.IsAny<IReadOnlyCollection<int>?>()), Times.Once);
    }

    [Fact]
    public async Task AllDisciplinesRead_NoSplitsAnywhere_AnswerBecomesNo()
    {
        await using var db = Db(someSplitsStored: false);
        var (step, _) = Step(db, new FakeSource(2));

        await step.RunAsync(10, CancellationToken.None);

        var comp = await db.Competitions.AsNoTracking().SingleAsync();
        Assert.Equal(false, comp.LogligHasSplits);
        Assert.NotNull(comp.LogligSplitsProbedAt);
        Assert.Equal(LogligNightQueueRules.Done, (await db.LogligNightQueue.AsNoTracking().SingleAsync()).State);
    }

    [Fact]
    public async Task SplitsAlreadyStored_ClosesWithoutRequests()
    {
        await using var db = Db(someSplitsStored: false);
        db.Results.Single().TimeSplit = "31.5;34.0";      // ручная доклейка успела
        db.SaveChanges();
        var source = new FakeSource(3);
        var (step, _) = Step(db, source);

        var report = await step.RunAsync(10, CancellationToken.None);

        Assert.Equal(0, report.Requests);
        Assert.Empty(source.Purposes);
        Assert.Equal(LogligNightQueueRules.Done, (await db.LogligNightQueue.AsNoTracking().SingleAsync()).State);
    }

    [Fact]
    public void Level2Table_SplitsAndClubRepeat_AreZero() =>
        Assert.All([Loglig2053Rows.Splits, Loglig2053Rows.ClubRepeat], k => Assert.Equal(0, Loglig2053Rows.Get(k).Default(2)));
}
