using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;

namespace Swimm.API.Controllers;

/// <summary>
/// Сводка «Статус данных» для дашборда /Admin (docs/plans/admin-dashboard-status-cards-plan.md):
/// дубли пловцов/клубов, привязка Loglig ID, разбор Discovery — одним запросом.
/// </summary>
[ApiController]
[Route("api/admin/dashboard")]
[Authorize(Roles = "Admin")]
[AutoValidateAntiforgeryToken]
public class DashboardAdminController : ControllerBase
{
    private readonly IDashboardStatusService _status;
    private readonly ILogligDayCardService _loglig;

    public DashboardAdminController(IDashboardStatusService status, ILogligDayCardService loglig)
    {
        _status = status;
        _loglig = loglig;
    }

    /// <summary>Сводка карточек «Статус данных»: дубли, Loglig, Discovery.</summary>
    [HttpGet("status")]
    public async Task<IActionResult> GetStatus(CancellationToken ct)
        => Ok(await _status.GetStatusAsync(ct));

    /// <summary>
    /// Карточка «loglig»: запросы к loglig.com:2053 по дням — счётчик за 7 прошедших суток и сегодня, прогноз
    /// обязательных на 7 будущих (docs/plans/loglig-week-budget-plan.md §7). Отдельно от <c>status</c>: сбой счётчика
    /// или прогноза не роняет остальные блоки.
    /// </summary>
    [HttpGet("loglig")]
    public async Task<IActionResult> GetLoglig(CancellationToken ct)
        => Ok(await _loglig.GetAsync(ct));
}
