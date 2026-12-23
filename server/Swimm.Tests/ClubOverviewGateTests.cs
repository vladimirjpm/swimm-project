using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Swimm.API.Controllers;
using Swimm.API.Hosting;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Обзоров клубов считается не больше <see cref="ReadApiRules.ClubOverviewConcurrent"/> разом (или числа из
/// /Admin/Settings): двадцать клубов, открытых сразу, не занимают все подключения базы.
/// </summary>
public class ClubOverviewGateTests
{
    [Fact]
    public async Task ManyClubsAtOnce_BuildsAreLimited_AndAllAnswered()
    {
        int running = 0, peak = 0;
        var gate = new object();
        var overview = new Mock<IClubOverviewRepository>();
        overview.Setup(o => o.GetOverviewAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int?>(),
                It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int?>()))
            .Returns(async () =>
            {
                lock (gate) peak = Math.Max(peak, ++running);
                await Task.Delay(30);
                lock (gate) running--;
                return new ClubOverviewDto();
            });
        var clubs = new Mock<IClubPublicRepository>();
        clubs.Setup(c => c.ResolveClubIdAsync(It.IsAny<int>())).ReturnsAsync((int id) => id);
        var cache = new MemoryCacheService(new MemoryCache(new MemoryCacheOptions()));
        var overviewGate = new ClubOverviewGate(null);

        var answers = await Task.WhenAll(Enumerable.Range(1, 20).Select(id =>
            new ClubsPublicController(clubs.Object, overview.Object, cache, overviewGate)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            }.GetOverview(id)));

        Assert.Equal(20, answers.Length);
        Assert.DoesNotContain(answers, a => a is NotFoundResult);
        Assert.Equal(ReadApiRules.ClubOverviewConcurrent, peak);
        Assert.Equal((0, 0), overviewGate.Snapshot);
    }

    [Fact]
    public async Task LimitComesFromSettings_AndChangesWithoutRestart()
    {
        var limit = 1;
        var settings = new Mock<ISettingsService>();
        settings.Setup(s => s.GetValue(ReadApiRules.ClubOverviewConcurrentKey, 0)).Returns(() => limit);
        var overviewGate = new ClubOverviewGate(settings.Object);

        var first = new TaskCompletionSource<int>();
        var a = overviewGate.RunAsync(() => first.Task, CancellationToken.None);
        var b = overviewGate.RunAsync(() => Task.FromResult(2), CancellationToken.None);
        Assert.Equal((1, 1), overviewGate.Snapshot);   // лимит 1: второй ждёт

        limit = 2;
        var c = overviewGate.RunAsync(() => Task.FromResult(3), CancellationToken.None);
        Assert.Equal(3, await c);                      // подняли до 2 — новый расчёт проходит сразу

        first.SetResult(1);
        Assert.Equal((1, 2), (await a, await b));
        Assert.Equal((0, 0), overviewGate.Snapshot);
    }

    [Fact]
    public async Task VisitorWhoLeft_DoesNotHoldTheQueue_AndFailedBuildFreesThePlace()
    {
        var settings = new Mock<ISettingsService>();
        settings.Setup(s => s.GetValue(ReadApiRules.ClubOverviewConcurrentKey, 0)).Returns(1);
        var overviewGate = new ClubOverviewGate(settings.Object);

        var first = new TaskCompletionSource<int>();
        var a = overviewGate.RunAsync(() => first.Task, CancellationToken.None);
        using var gone = new CancellationTokenSource();
        var b = overviewGate.RunAsync(() => Task.FromResult(2), gone.Token);
        gone.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
        Assert.Equal((1, 0), overviewGate.Snapshot);

        first.SetException(new InvalidOperationException("база недоступна"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => a);
        Assert.Equal((0, 0), overviewGate.Snapshot);
        Assert.Equal(4, await overviewGate.RunAsync(() => Task.FromResult(4), CancellationToken.None));
    }
}
