using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Controllers;

/// <summary>
/// Раскрывашка «Ночная очередь :2053» на /Admin/Jobs (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §8): элементы очереди,
/// счёт и остаток дня по видам ночи. Единственная правка — «вернуть в очередь» сдавшийся элемент (POST, antiforgery).
/// </summary>
[ApiController]
[Route("api/admin/jobs")]
[Authorize(Roles = "Admin")]
[AutoValidateAntiforgeryToken]
public class LogligNightQueueAdminController(ILogligNightQueue queue, ILoglig2053Budget budget, ISettingsService settings)
    : ControllerBase
{
    [HttpGet("loglig-night-queue")]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var items = await queue.ListAsync(ct);
        var counts = await queue.CountsAsync(ct);
        var table = Loglig2053Table.From(settings);
        var rooms = new List<object>();
        foreach (var row in table.Ordered().Where(r => LogligNightRules.Rows.Contains(r.Key)))
            rooms.Add(new
            {
                row = row.Key,
                label = LogligNightRules.Label(row.Key),
                room = await budget.RoomAsync(row.Key, ct),
                min = LogligNightRules.MinRoom(row.Key),
                offBy = LogligNightRules.OffBy(row.Key, settings),
            });
        return Ok(new
        {
            level = LogligLevels.Current(settings),
            runs = !LogligLevels.Skips(JobNames.LogligRowsNight, settings),
            counts,
            rooms,
            items,
        });
    }

    /// <summary>«Вернуть в очередь»: сдавшийся элемент → pending, план сброшен. Другое состояние — 409.</summary>
    [HttpPost("loglig-night-queue/{id:int}/return")]
    public async Task<IActionResult> Return(int id, CancellationToken ct) =>
        await queue.ReturnAsync(id, ct) ? NoContent() : Conflict(new { error = "Вернуть можно только сдавшийся элемент (gave-up)." });
}
