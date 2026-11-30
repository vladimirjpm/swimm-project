using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Swimm.API.Controllers;
using Swimm.Application.Abstractions;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Стартовый протокол: «данных нет» — 204, а не 404 (решение Влада 29.11.2026), как у планов дорожек
/// (<see cref="LanePlanGetEndpointTests"/>). Протокол ещё не опубликован, пловца нет в заявках, у
/// пользователя нет плана — витрина спрашивает это постоянно, и 404 забивали таблицу ошибок
/// Application Insights. Удаление несуществующего плана остаётся 404 — это настоящая ошибка запроса.
/// </summary>
public class StartListNoDataEndpointTests
{
    private const int OrgCompId = 1495;
    private const int SwimmerId = 7180;
    private const int UserId = 5;

    private static StartListController PublicController()
    {
        var repo = new Mock<IStartListPublicRepository>();
        repo.Setup(r => r.ExistsAsync(It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        repo.Setup(r => r.GetSwimmerAcrossAsync(It.IsAny<IReadOnlyCollection<int>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Swimm.Application.Dtos.StartListSwimmerDto?)null);
        return new StartListController(repo.Object, Mock.Of<ICacheService>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private static void AssertNoData(StartListController c, IActionResult result)
    {
        Assert.IsType<NoContentResult>(result);
        // Тот же короткий кэш, что у данных: повторный вопрос в пределах 30 с не доходит до сервера.
        Assert.Equal("public, max-age=30", c.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Programme_not_published_is_204()
    {
        var c = PublicController();
        AssertNoData(c, await c.GetProgramme(OrgCompId, default));
    }

    [Fact]
    public async Task Event_missing_is_204()
    {
        var c = PublicController();
        AssertNoData(c, await c.GetEvent(OrgCompId, 12, default));
    }

    [Fact]
    public async Task Swimmer_without_entries_is_204()
    {
        var c = PublicController();
        AssertNoData(c, await c.GetSwimmer(OrgCompId, SwimmerId, default));
    }

    [Fact]
    public async Task Swimmer_across_sources_without_entries_is_204()
    {
        var c = PublicController();
        AssertNoData(c, await c.GetSwimmerAcross(SwimmerId, [OrgCompId, 1496], default));
    }

    [Fact]
    public async Task Swimmer_across_without_sources_stays_400()
    {
        var c = PublicController();
        Assert.IsType<BadRequestObjectResult>(await c.GetSwimmerAcross(SwimmerId, [], default));
    }

    private static StartListPlansController PlansController(bool deleted = false)
    {
        var plans = new Mock<IStartListPlanRepository>();
        plans.Setup(p => p.GetAsync(UserId, OrgCompId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Swimm.Application.Dtos.StartListPlanDto?)null);
        plans.Setup(p => p.DeleteAsync(UserId, OrgCompId, It.IsAny<CancellationToken>())).ReturnsAsync(deleted);
        var claims = new[] { new Claim(ClaimTypes.NameIdentifier, UserId.ToString()) };
        return new StartListPlansController(plans.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) },
            },
        };
    }

    [Fact]
    public async Task No_plan_is_204() =>
        Assert.IsType<NoContentResult>(await PlansController().Get(OrgCompId, default));

    [Fact]
    public async Task Deleting_missing_plan_stays_404() =>
        Assert.IsType<NotFoundResult>(await PlansController(deleted: false).Delete(OrgCompId, default));
}
