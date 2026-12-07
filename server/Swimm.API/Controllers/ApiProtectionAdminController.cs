using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.API.Controllers;

/// <summary>
/// Защита читающего API от выкачки для админки (этап З2б, docs/plans/api-scrape-protection-plan.md):
/// страница /Admin/ApiProtection. Только чтение записей сайта из Log Analytics под входом az. Состояния
/// «не настроено / нет входа / не прочитано» приходят в ответе 200 карточкой (<see cref="AppInsightsConnection"/>),
/// а не ошибкой. На проде админки нет — путь /api/admin даёт 404.
/// </summary>
[ApiController]
[Route("api/admin/apiprotection")]
[Authorize(Roles = "Admin")]
[AutoValidateAntiforgeryToken]
public class ApiProtectionAdminController(IApiProtectionReader reader) : ControllerBase
{
    /// <summary>Плитки, график и таблицы страницы. <c>range</c> — 1h | 24h | 7d (умолчание 24h).</summary>
    /// <param name="refresh">true — мимо двухминутного кэша (кнопка «Обновить»).</param>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview([FromQuery] string? range, [FromQuery] bool refresh, CancellationToken ct)
    {
        if (AppInsightsRanges.Parse(range) is not { } span)
            return BadRequest(new { error = "range — 1h, 24h или 7d" });
        return Ok(await reader.GetOverviewAsync(span, refresh, ct));
    }
}
