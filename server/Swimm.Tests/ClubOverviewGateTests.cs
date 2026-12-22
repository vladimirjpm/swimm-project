using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Moq;
using Swimm.API.Controllers;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Обзоров клубов считается не больше <see cref="ClubsPublicController.MaxConcurrentOverviews"/> разом
/// (инцидент 22.12.2026: робот открыл 20 клубов сразу и занял все соединения базы).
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

        var answers = await Task.WhenAll(Enumerable.Range(1, 20).Select(id =>
            new ClubsPublicController(clubs.Object, overview.Object, cache)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
            }.GetOverview(id)));

        Assert.Equal(20, answers.Length);
        Assert.DoesNotContain(answers, a => a is NotFoundResult);
        Assert.Equal(ClubsPublicController.MaxConcurrentOverviews, peak);
    }
}
