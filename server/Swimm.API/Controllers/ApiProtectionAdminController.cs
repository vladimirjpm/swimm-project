using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;
using Swimm.API.Hosting;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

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
public class ApiProtectionAdminController(IApiProtectionReader reader, IAppUserNames userNames, IHostEnvironment env)
    : ControllerBase
{
    /// <summary>Плитки, график и таблицы страницы. <c>range</c> — 1h | 24h | 7d (умолчание 24h).</summary>
    /// <param name="refresh">true — мимо двухминутного кэша (кнопка «Обновить»).</param>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview([FromQuery] string? range, [FromQuery] bool refresh, CancellationToken ct)
    {
        if (AppInsightsRanges.Parse(range) is not { } span)
            return BadRequest(new { error = "range — 1h, 24h или 7d" });
        var overview = await reader.GetOverviewAsync(span, refresh, ct);

        // Имена вошедших — только в ProdAdmin: id в записях сайта — из прод-базы, а в локальной (учётки в ней
        // свои, с прода не синхронизируются) под тем же номером может быть другой человек. Локально — голый номер.
        if (!env.IsProdAdmin()) return Ok(overview);
        var ids = ApiProtectionUserIds.Collect(overview);
        if (ids.Count == 0) return Ok(overview);
        return Ok(overview with { UserNames = ApiProtectionUserIds.ToKeys(await userNames.GetAsync(ids, ct)) });
    }
}
