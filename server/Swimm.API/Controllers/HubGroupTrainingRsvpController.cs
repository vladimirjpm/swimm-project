using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Microsoft.AspNetCore.RateLimiting;
using Swimm.Application.Mapping;

namespace Swimm.API.Controllers;

/// <summary>
/// Ответы «иду / не уверен / не приду» на занятие группы (docs/plans/entity-hero-roles-plan.md,
/// Ш2). Смотрят управляющие и активные участники-аккаунты (та же аудитория, что у тренировок и
/// плана дорожек; pending не пускает); отвечает участник за себя, управляющий — и за участника.
/// Данные личные — без кэша и с <c>no-store</c>. Тестовая группа для не-тестового зрителя — 404
/// (права это знают).
///
/// Занятие — ключ <c>yyyy-MM-dd-HHmm</c> (`next_training.id` в ответе страницы группы).
/// </summary>
[ApiController]
[Route("api/hub-groups/{id:int}/rsvp")]
[Authorize]
[AutoValidateAntiforgeryToken]
[EnableRateLimiting(HubGroupQuotaRules.RateLimitPolicy)]
public class HubGroupTrainingRsvpController : ControllerBase
{
    private readonly ITrainingRsvpService _rsvp;
    private readonly IHubGroupPermissionService _permissions;
    private readonly IHubGroupTrainingRepository _trainings;

    public HubGroupTrainingRsvpController(
        ITrainingRsvpService rsvp, IHubGroupPermissionService permissions, IHubGroupTrainingRepository trainings)
    {
        _rsvp = rsvp;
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

    /// <summary>
    /// Ближайшие занятия для вида Next (Р9): до трёх не отменённых по расписанию и разовым и
    /// отменённые между ними. Тот же гейт, что у ответов (участник или управляющий). Разовые и
    /// отмены приватные, в кэшируемую страницу группы они не входят — потому отдельная ручка.
    /// </summary>
    [HttpGet("/api/hub-groups/{id:int}/next-trainings")]
    public async Task<IActionResult> NextTrainings(int id)
    {
        var (_, _, denied) = await ViewerAsync(id);
        if (denied != null) return denied;

        var list = await _rsvp.GetNextAsync(id);
        Response.Headers.CacheControl = "private, no-store";
        return list == null ? NotFound(new { error = "Group not found." }) : Ok(list);
    }

    /// <summary>
    /// Список «Past» (CF9): управляющему — прошедшие занятия с ответами или планом дорожек и счётчики
    /// ответов; участнику (решение Влада 26.11.2026) — только с опубликованным планом, без счётчиков.
    /// Гость и не-участник — как у ответов (401 / 403). Открыть занятие — те же ответы
    /// <c>GET rsvp/{session}</c>: обоим видны на <c>TrainingRsvpRules.PastDaysBack</c> дней назад
    /// (участнику глубже недели — только с опубликованным планом).
    /// </summary>
    [HttpGet("/api/hub-groups/{id:int}/past-trainings")]
    public async Task<IActionResult> PastTrainings(int id)
    {
        var (_, isManager, denied) = await ViewerAsync(id);
        if (denied != null) return denied;

        var list = isManager ? await _rsvp.GetPastAsync(id) : await _rsvp.GetMemberPastAsync(id);
        Response.Headers.CacheControl = "private, no-store";
        return list == null ? NotFound(new { error = "Group not found." }) : Ok(list);
    }

    /// <summary>Ответы на занятие. 404 — такого занятия нет (не в расписании, не разовое или вне окна).</summary>
    [HttpGet("{session}")]
    public async Task<IActionResult> Get(int id, string session)
    {
        var (userId, isManager, denied) = await ViewerAsync(id);
        if (denied != null) return denied;

        var dto = await _rsvp.GetAsync(id, session, userId, isManager);
        Response.Headers.CacheControl = "private, no-store";
        return dto == null ? NotFound(new { error = "Unknown training." }) : Ok(dto);
    }

    /// <summary>Поставить / снять ответ. Возвращает ответы занятия целиком — клиент сверяет оптимистичное.</summary>
    [HttpPut("{session}")]
    public async Task<IActionResult> Set(int id, string session, [FromBody] TrainingRsvpInputDto input)
    {
        var (userId, isManager, denied) = await ViewerAsync(id);
        if (denied != null) return denied;

        var result = await _rsvp.SetAsync(id, session, userId, isManager, input);
        Response.Headers.CacheControl = "private, no-store";
        if (result.Rsvp != null) return Ok(result.Rsvp);
        return StatusCode(result.Status, new { error = result.Error });
    }

    /// <summary>
    /// «Not racing» / «Race after all» на занятии с заплывами (потоки занятия, этап 3): участник — за
    /// себя, управляющий — и за участника или пловца без аккаунта (<c>user_id</c> / <c>swimmer_id</c>).
    /// «Not racing» сам переводит человека на дорожку обычного потока (сдвиг — <c>lane_change</c>);
    /// ответ остаётся «Going». Возвращает ответы занятия целиком, как PUT ответа.
    /// </summary>
    [HttpPut("{session}/racing")]
    public async Task<IActionResult> SetRacing(int id, string session, [FromBody] TrainingRacingInputDto input)
    {
        var (userId, isManager, denied) = await ViewerAsync(id);
        if (denied != null) return denied;

        var result = await _rsvp.SetRacingAsync(id, session, userId, isManager, input);
        Response.Headers.CacheControl = "private, no-store";
        if (result.Rsvp != null) return Ok(result.Rsvp);
        return StatusCode(result.Status, new { error = result.Error });
    }

    /// <summary>
    /// Отменить занятие (Р9) — только управляющий. Занятие остаётся в Next с пометкой «Cancelled»,
    /// ответить на него нельзя; ответы не удаляются. Повторная отмена обновляет причину.
    /// Возвращает ответы занятия, как GET.
    /// </summary>
    [HttpPut("{session}/cancel")]
    public async Task<IActionResult> Cancel(int id, string session, [FromBody] TrainingCancelInputDto? input)
    {
        var (userId, isManager, denied) = await ViewerAsync(id);
        if (denied != null) return denied;
        if (!isManager) return Forbid();

        var result = await _rsvp.CancelAsync(id, session, userId, input?.Reason);
        Response.Headers.CacheControl = "private, no-store";
        if (result.Rsvp != null) return Ok(result.Rsvp);
        return StatusCode(result.Status, new { error = result.Error });
    }

    /// <summary>Вернуть отменённое занятие (Р9) — только управляющий; ответы на месте.</summary>
    [HttpDelete("{session}/cancel")]
    public async Task<IActionResult> Restore(int id, string session)
    {
        var (userId, isManager, denied) = await ViewerAsync(id);
        if (denied != null) return denied;
        if (!isManager) return Forbid();

        var result = await _rsvp.RestoreAsync(id, session, userId);
        Response.Headers.CacheControl = "private, no-store";
        if (result.Rsvp != null) return Ok(result.Rsvp);
        return StatusCode(result.Status, new { error = result.Error });
    }
}
