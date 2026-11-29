using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Swimm.API.Controllers;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// <c>GET api/hub-groups/{id}/lane-plans/{key}</c>: «плана нет» — 204, а не 404 (29.11.2026). Клиент
/// спрашивает планы всех ближайших занятий, тренер делает их позже — и 404 на каждый такой запрос были
/// самой частой «ошибкой» в Application Insights. 404 остаётся за группой, которой нет; права — как были.
/// </summary>
public class LanePlanGetEndpointTests
{
    private const int GroupId = 17;
    private const int UserId = 5;
    private const string SessionKey = "2026-12-01-2000";

    private static HubGroupLanePlansController Controller(
        LanePlanDto? plan, bool exists = true, bool canEdit = false, bool member = true, int? userId = UserId)
    {
        var plans = new Mock<ILanePlanService>();
        plans.Setup(p => p.GetAsync(GroupId, It.IsAny<LanePlanKey>(), It.IsAny<bool>(), It.IsAny<int?>()))
            .ReturnsAsync(plan);
        var permissions = new Mock<IHubGroupPermissionService>();
        permissions.Setup(p => p.GetPermissionsAsync(It.IsAny<int>(), It.IsAny<int>(), It.IsAny<bool>()))
            .ReturnsAsync(exists
                ? new HubGroupPermissions(true, false, false, false, canEdit, false, false, false)
                : HubGroupPermissions.NotFound(false));
        var trainings = new Mock<IHubGroupTrainingRepository>();
        trainings.Setup(t => t.IsActiveAccountMemberAsync(It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(member);

        var claims = userId == null ? [] : new[] { new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString()) };
        return new HubGroupLanePlansController(plans.Object, permissions.Object, trainings.Object, Mock.Of<ILanePlanNotifier>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) },
            },
        };
    }

    [Theory]
    [InlineData(true)]   // тренер: плана у занятия ещё нет
    [InlineData(false)]  // участник: плана нет или он черновик — сервис отдаёт null в обоих случаях
    public async Task NoPlan_Returns204_Not404(bool canEdit)
    {
        var result = await Controller(plan: null, canEdit: canEdit).Get(GroupId, SessionKey);
        Assert.IsType<NoContentResult>(result);
    }

    [Fact]
    public async Task NoPlan_BareDateKey_Returns204()
    {
        var result = await Controller(plan: null).Get(GroupId, "2026-12-01");
        Assert.IsType<NoContentResult>(result);
    }

    [Fact]
    public async Task Plan_Returns200WithBoard()
    {
        var plan = new LanePlanDto { Date = "2026-12-01" };
        var ok = Assert.IsType<OkObjectResult>(await Controller(plan).Get(GroupId, SessionKey));
        Assert.Same(plan, ok.Value);
    }

    [Fact]
    public async Task MissingGroup_StaysNotFound()
    {
        var result = await Controller(plan: null, exists: false).Get(GroupId, SessionKey);
        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Outsider403_Guest401_BadKey400()
    {
        Assert.IsType<ForbidResult>(await Controller(plan: null, member: false).Get(GroupId, SessionKey));
        Assert.IsType<UnauthorizedResult>(await Controller(plan: null, userId: null).Get(GroupId, SessionKey));
        Assert.IsType<BadRequestObjectResult>(await Controller(plan: null).Get(GroupId, "tomorrow"));
    }
}
