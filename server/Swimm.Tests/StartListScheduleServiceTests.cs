using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Плановый обход стартовых протоколов (docs/plans/start-list-plan.md, шаг С10).
///
/// Логика живёт в сервисе, а не внутри <c>BackgroundService</c>, специально: фоновому
/// сервису в слое API положено быть расписанием, а не бизнес-логикой — иначе он сам ходит
/// в <c>SwimmDbContext</c> мимо правила «API инжектит только интерфейсы Application».
/// Поэтому обход проверяется здесь, без ссылки тестов на веб-проект.
/// </summary>
public class StartListScheduleServiceTests
{
    // «Сегодня» по Израилю, как у самого обхода (П3): с 22:00 до 24:00 UTC это уже завтра.
    private static readonly DateTime Today = Swimm.Application.Mapping.StartListSweepRules.IsraelToday(DateTime.UtcNow);

    // Уровень 1 (loglig-request-levels-plan §2.3, §2.7). Слот 00:00 — уже наступил в любое время суток, тест не
    // зависит от часа прогона.
    private static readonly Swimm.Application.Mapping.StartListSweepOptions L1Midnight =
        Swimm.Application.Mapping.StartListSweepOptions.Default with { L1FarSlots = "0", L1NearSlots = "0", L1StartDaySlots = "0" };

    private sealed class Harness : IAsyncDisposable
    {
        public required ServiceProvider Provider { get; init; }
        public required Mock<IStartListPullService> Pull { get; init; }
        public required Mock<ICompetitionDiscoveryService> Discovery { get; init; }

        public StartListScheduleService Service => new(
            Provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<StartListScheduleService>.Instance);

        public ValueTask DisposeAsync() => Provider.DisposeAsync();
    }

    private static Harness Build(
        string dbName,
        IEnumerable<DiscoveredCompetition> rows,
        Action<Mock<IStartListPullService>>? setupPull = null,
        Action<SwimmDbContext>? seed = null)
    {
        var pull = new Mock<IStartListPullService>();
        pull.Setup(p => p.PullAsync(It.IsAny<int>(), It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, StartListPullOptions _, CancellationToken _) => Report(id));
        setupPull?.Invoke(pull);

        var discovery = new Mock<ICompetitionDiscoveryService>();
        discovery.Setup(d => d.RefreshUpcomingDetailsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((3, 1));

        var services = new ServiceCollection();
        services.AddDbContext<SwimmDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddSingleton(pull.Object);
        services.AddSingleton(discovery.Object);
        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
            db.DiscoveredCompetitions.AddRange(rows);
            seed?.Invoke(db);
            db.SaveChanges();
        }

        return new Harness { Provider = provider, Pull = pull, Discovery = discovery };
    }

    private static StartListPullReport Report(int orgCompId) => new(
        orgCompId, 1, StartListPullStatus.Ok, null, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, DateTime.UtcNow);

    private static DiscoveredCompetition Comp(
        int orgCompId, int? logligId, int daysFromToday,
        string status = DiscoveredCompetitionStatus.New) =>
        new()
        {
            OrgCompId = orgCompId,
            LogligId = logligId,
            Name = $"Старт {orgCompId}",
            Status = status,
            DateStart = Today.AddDays(daysFromToday),
            DateEnd = Today.AddDays(daysFromToday)
        };

    [Fact]
    public async Task Run_PullsOnlyFutureStartsThatHaveLogligId()
    {
        await using var h = Build(nameof(Run_PullsOnlyFutureStartsThatHaveLogligId),
        [
            Comp(1, logligId: 100, daysFromToday: 3),      // берём
            Comp(2, logligId: null, daysFromToday: 3),     // без loglig-id — тянуть нечем
            Comp(3, logligId: 300, daysFromToday: -5),     // прошедший — не наше дело
            Comp(4, logligId: 400, daysFromToday: 99),     // за окном
            Comp(5, logligId: 500, daysFromToday: 3, status: DiscoveredCompetitionStatus.Ignored)
        ]);

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(1, report.Total);
        Assert.Equal(1, report.Pulled);
        h.Pull.Verify(p => p.PullAsync(1, It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        h.Pull.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Run_RefreshesDetailsFirst_AndReportsTheirCounts()
    {
        // Сперва добываем logligId тем, у кого его нет (С2) — без этого весь конвейер
        // стартового протокола у будущего старта начать нечем.
        await using var h = Build(nameof(Run_RefreshesDetailsFirst_AndReportsTheirCounts),
            [Comp(1, logligId: 100, daysFromToday: 2)]);

        var report = await h.Service.RunAsync(daysAhead: 7);

        h.Discovery.Verify(d => d.RefreshUpcomingDetailsAsync(7, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(3, report.DetailsChecked);
        Assert.Equal(1, report.DetailsResolved);
    }

    [Fact]
    public async Task Run_OneFailingCompetition_DoesNotStopTheSweep()
    {
        await using var h = Build(nameof(Run_OneFailingCompetition_DoesNotStopTheSweep),
            [Comp(1, 100, 1), Comp(2, 200, 2), Comp(3, 300, 3)],
            pull => pull.Setup(p => p.PullAsync(2, It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new HttpRequestException("сеть отвалилась")));

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(3, report.Total);
        Assert.Equal(2, report.Pulled);   // упавшее не засчитано, остальные прошли
        Assert.Equal(1, report.Failed);
    }

    [Fact]
    public async Task Run_PullWithErrorStatus_IsCountedAsFailed_NotPulled()
    {
        // 09.12.2026: loglig ответил 429 — забор вернул строку error без исключения, а итог гласил
        // «забрано 10 из 10».
        await using var h = Build(nameof(Run_PullWithErrorStatus_IsCountedAsFailed_NotPulled),
            [Comp(1, 100, 1), Comp(2, 200, 2)],
            pull => pull.Setup(p => p.PullAsync(2, It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Report(2) with { Status = StartListPullStatus.Error, Error = "429" }));

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(2, report.Due);
        Assert.Equal(1, report.Pulled);
        Assert.Equal(1, report.Failed);
    }

    [Fact]
    public async Task Run_Cancellation_StopsImmediately_NotSwallowed()
    {
        // Отмену глотать нельзя: при остановке приложения обход обязан прекратиться сразу,
        // а не логировать по предупреждению на каждое оставшееся соревнование.
        using var cts = new CancellationTokenSource();
        await using var h = Build(nameof(Run_Cancellation_StopsImmediately_NotSwallowed),
            [Comp(1, 100, 1), Comp(2, 200, 2), Comp(3, 300, 3)],
            pull => pull.Setup(p => p.PullAsync(It.IsAny<int>(), It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((int id, StartListPullOptions _, CancellationToken _) => { cts.Cancel(); return Report(id); }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => h.Service.RunAsync(daysAhead: 14, ct: cts.Token, options: L1Midnight));

        h.Pull.Verify(p => p.PullAsync(It.IsAny<int>(), It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Run_NothingToPull_IsQuiet()
    {
        await using var h = Build(nameof(Run_NothingToPull_IsQuiet), []);

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(0, report.Total);
        Assert.Equal(0, report.Pulled);
        h.Pull.VerifyNoOtherCalls();
    }

    // ── П3: частота по близости старта (StartListSweepRules) ─────────────

    private static StartListPull PullRow(int orgCompId, TimeSpan ago, string status = StartListPullStatus.Ok, int entries = 50) =>
        new() { OrgCompId = orgCompId, PulledAt = DateTime.UtcNow - ago, Status = status, Events = 10, Entries = entries };

    [Fact]
    public async Task Run_SkipsRecentlyPulled_AndCountsThemAsTooEarly()
    {
        await using var h = Build(nameof(Run_SkipsRecentlyPulled_AndCountsThemAsTooEarly),
            [Comp(1, 100, 3), Comp(2, 200, 3), Comp(3, 300, 1)],
            seed: db => db.StartListPulls.AddRange(
                PullRow(1, TimeSpan.FromSeconds(30)),                                // дальний, слот только что закрыт — рано
                PullRow(2, TimeSpan.FromHours(30)),                                   // дальний, вчера — пора
                PullRow(3, TimeSpan.FromHours(30), StartListPullStatus.Empty, 0))); // ближайший без посева, вчера — пора

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(3, report.Total);
        Assert.Equal(2, report.Due);
        Assert.Equal(1, report.TooEarly);
        Assert.Equal(2, report.Pulled);
        h.Pull.Verify(p => p.PullAsync(2, It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        h.Pull.Verify(p => p.PullAsync(3, It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        h.Pull.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Run_NearStartWithoutLogligId_IsPulled_FarOneWaitsForDetails()
    {
        // Ближайшему без loglig-id забор сам дочитает comp.asp (И-54); дальнему — только
        // суточная догрузка деталей, в Total он не входит.
        await using var h = Build(nameof(Run_NearStartWithoutLogligId_IsPulled_FarOneWaitsForDetails),
            [Comp(1, logligId: null, daysFromToday: 1), Comp(2, logligId: null, daysFromToday: 3)]);

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(1, report.Total);
        h.Pull.Verify(p => p.PullAsync(1, It.IsAny<StartListPullOptions>(), It.IsAny<CancellationToken>()), Times.Once);
        h.Pull.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Run_StartDayAfterFirstHeat_IsLeftAlone()
    {
        await using var h = Build(nameof(Run_StartDayAfterFirstHeat_IsLeftAlone),
            [Comp(1, 100, 0)],
            seed: db => db.CompetitionEntries.Add(new CompetitionEntry
            {
                OrgCompId = 1,
                HeatStartAt = Swimm.Application.Constants.IsraelTime.ToUtc(Today.AddMinutes(1)), // 00:01 по Израилю
            }));

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(1, report.Started);
        Assert.Equal(0, report.Due);
        h.Pull.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Run_FarStartIsProbed_NearAndStartDayArePulledInFull()
    {
        // Ранняя остановка (07.12.2026): дальнему старту — проба первых заплывов, ближайшим и
        // дню старта — полный обход (частичный посев там пропустить нельзя).
        await using var h = Build(nameof(Run_FarStartIsProbed_NearAndStartDayArePulledInFull),
            [Comp(1, 100, 0), Comp(2, 200, 2), Comp(3, 300, 3)]);

        await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        h.Pull.Verify(p => p.PullAsync(1, It.Is<StartListPullOptions>(o => !o.StopEarlyIfNoSeed && o.SheetFirst), It.IsAny<CancellationToken>()), Times.Once);
        h.Pull.Verify(p => p.PullAsync(2, It.Is<StartListPullOptions>(o => !o.StopEarlyIfNoSeed && o.SheetFirst), It.IsAny<CancellationToken>()), Times.Once);
        h.Pull.Verify(p => p.PullAsync(3, It.Is<StartListPullOptions>(o => o.StopEarlyIfNoSeed && o.SheetFirst), It.IsAny<CancellationToken>()), Times.Once);
        h.Pull.VerifyNoOtherCalls();
    }


    [Fact]
    public async Task Run_Level1_OnlyWindowOfThreeDays_SheetByFederationDates()
    {
        await using var h = Build(nameof(Run_Level1_OnlyWindowOfThreeDays_SheetByFederationDates),
            [Comp(1, 100, 0), Comp(2, 200, 3), Comp(3, 300, 4), Comp(4, 400, 10)]);

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(2, report.Pulled);
        foreach (var id in new[] { 1, 2 })
            h.Pull.Verify(p => p.PullAsync(id, It.Is<StartListPullOptions>(o => o.SheetDaysFromFederation && o.SheetFirst),
                It.IsAny<CancellationToken>()), Times.Once);
        h.Pull.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Run_Level1_PulledAfterSlot_WaitsForNextSlot_EvenAfterError()
    {
        // В7: забор после сегодняшнего слота закрывает его, и с ошибкой тоже — повтора через 3 ч нет.
        await using var h = Build(nameof(Run_Level1_PulledAfterSlot_WaitsForNextSlot_EvenAfterError),
            [Comp(1, 100, 1)],
            seed: db => db.StartListPulls.Add(new StartListPull
            {
                OrgCompId = 1, PulledAt = DateTime.UtcNow.AddSeconds(-30), Status = StartListPullStatus.Error,
            }));

        var report = await h.Service.RunAsync(daysAhead: 14, options: L1Midnight);

        Assert.Equal(0, report.Pulled);
        h.Pull.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Plan_Level1_ShowsRowsWithNextCheckAndRequestsPerCheck()
    {
        var multi = Comp(2, 200, 2);
        multi.DateEnd = multi.DateStart.AddDays(2);
        await using var h = Build(nameof(Plan_Level1_ShowsRowsWithNextCheckAndRequestsPerCheck),
            [Comp(1, 100, 1), multi, Comp(3, 300, 6), Comp(4, 400, -2)]);

        var plan = await h.Service.GetPlanAsync(14, L1Midnight);

        Assert.Equal(1, plan.Level);
        Assert.Equal(3, plan.Window);
        Assert.True(plan.AnyDue);
        Assert.Equal([1, 2, 3], plan.Rows.Select(r => r.OrgCompId).Order());       // прошедший — не в таблице
        Assert.Equal("outOfLevelWindow", plan.Rows.Single(r => r.OrgCompId == 3).Verdict);
        Assert.Equal(3, plan.Rows.Single(r => r.OrgCompId == 2).RequestsPerCheck); // SL за 3 даты федерации
        Assert.Equal(1, plan.Rows.Single(r => r.OrgCompId == 1).RequestsPerCheck);
        Assert.All(plan.Rows.Where(r => r.Verdict == "due"), r => Assert.NotNull(r.NextDueAt));
    }

    [Fact]
    public async Task Run_DetailsOnlyOnFirstTickOfTheDay()
    {
        await using var h = Build(nameof(Run_DetailsOnlyOnFirstTickOfTheDay), [Comp(1, 100, 3)]);

        // Прошлый успешный прогон — минуту назад (тот же день по Израилю): догрузки нет.
        var report = await h.Service.RunAsync(daysAhead: 14, previousRunAt: DateTime.UtcNow.AddMinutes(-1));
        Assert.False(report.DetailsRan);
        Assert.Equal(0, report.DetailsChecked);
        h.Discovery.Verify(d => d.RefreshUpcomingDetailsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);

        // Прошлый — двое суток назад: первый тик дня, догрузка идёт.
        report = await h.Service.RunAsync(daysAhead: 14, previousRunAt: DateTime.UtcNow.AddDays(-2));
        Assert.True(report.DetailsRan);
        h.Discovery.Verify(d => d.RefreshUpcomingDetailsAsync(14, It.IsAny<CancellationToken>()), Times.Once);
    }
}
