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

    private readonly ISourceDocsCardService _sourceDocs;

    public DashboardAdminController(
        IDashboardStatusService status, ILogligDayCardService loglig, ISourceDocsCardService sourceDocs)
    {
        _status = status;
        _loglig = loglig;
        _sourceDocs = sourceDocs;
    }

    /// <summary>
    /// Карточка «Документы источников»: итоговые протоколы внешних источников по статусам, последний прогон
    /// задачи <c>source-docs</c>, последние неудачи и скачанные (docs/admin-pages/index.md п. 13). Только чтение
    /// базы — в сеть и в папку Azure не ходит.
    /// </summary>
    [HttpGet("source-docs")]
    public async Task<IActionResult> GetSourceDocs(CancellationToken ct)
        => Ok(await _sourceDocs.GetAsync(ct));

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
