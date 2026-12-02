using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.API.Controllers;

/// <summary>
/// Результаты заплывов занятия (потоки занятия, этап 4; docs/plans/trainings-coach-flow-plan.md,
/// §5.5): старты и времена сетки «заплыв × дорожка». Читают управляющие и активные
/// участники-аккаунты — та же аудитория, что у времён тренировок (И16) и плана дорожек; участник —
/// только у опубликованного плана. Вводит только управляющий (решение 28.09.2026: времена вносит
/// тренер). Приватные данные — без кэша. Тестовая группа для не-тестового зрителя — 404.
/// </summary>
[ApiController]
[Route("api/hub-groups/{id:int}/lane-plans/{key}/race-times")]
[Authorize]
[AutoValidateAntiforgeryToken]
[EnableRateLimiting(HubGroupQuotaRules.RateLimitPolicy)]
public class HubGroupRaceTimesController : ControllerBase
{
    private readonly IRaceTimesService _times;
    private readonly IHubGroupPermissionService _permissions;
    private readonly IHubGroupTrainingRepository _trainings;

    public HubGroupRaceTimesController(
        IRaceTimesService times, IHubGroupPermissionService permissions, IHubGroupTrainingRepository trainings)
    {
        _times = times;
        _permissions = permissions;
        _trainings = trainings;
    }

    private int? CurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.TryParse(raw, out var id) ? id : null;
    }

    /// <summary>Кто смотрит: управляющий, участник или никто (готовый отказ).</summary>
    private async Task<(int UserId, bool IsManager, IActionResult? Denied)> ViewerAsync(int hubGroupId)
    {
        var userId = CurrentUserId();
        if (userId == null) return (0, false, Unauthorized());

        var perms = await _permissions.GetPermissionsAsync(hubGroupId, userId.Value, User.IsInRole("Admin"));
        if (!perms.Exists) return (0, false, NotFound());
        if (perms.CanEdit) return (userId.Value, true, null);

        return await _trainings.IsActiveAccountMemberAsync(hubGroupId, userId.Value)
            ? (userId.Value, false, null)
            : (0, false, Forbid());
    }

    private BadRequestObjectResult BadKey() =>
        BadRequest(new { error = $"Plan key must look like yyyy-MM-dd-HHmm (or {LanePlanRules.DateFormat} to read a day plan)." });

    /// <summary>
    /// Старты и времена заплывов занятия. 204 — плана нет (или участнику — он ещё черновик): обычный
    /// ответ, как у доски плана.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> Get(int id, string key)
    {
        if (!LanePlanKey.TryParse(key, out var day)) return BadKey();
        var (_, isManager, denied) = await ViewerAsync(id);
        if (denied != null) return denied;

        var times = await _times.GetAsync(id, day, isManager);
        Response.Headers.CacheControl = "private, no-store";
        return times == null ? NoContent() : Ok(times);
    }

    /// <summary>
    /// Записать времена пловца на стартах его потока; пустое время стирает результат. Отвечает свежими
    /// временами занятия. Только управляющему и только по ключу занятия.
    /// </summary>
    [HttpPut("{swimmerId:int}")]
    public async Task<IActionResult> Save(int id, string key, int swimmerId, [FromBody] RaceTimesInputDto input)
    {
        if (!LanePlanKey.TryParse(key, out var day)) return BadKey();
        if (!day.IsSession) return BadRequest(new { error = LanePlanRules.ReadOnlyDayPlanMessage });
        var (userId, isManager, denied) = await ViewerAsync(id);
        if (denied != null) return denied;
        if (!isManager) return Forbid();

        var result = await _times.SaveAsync(id, day, swimmerId, input, userId);
        Response.Headers.CacheControl = "private, no-store";
        return result.Status switch
        {
            0 => Ok(result.Times),
            404 => NotFound(new { error = result.Error }),
            _ => BadRequest(new { error = result.Error }),
        };
    }
}
