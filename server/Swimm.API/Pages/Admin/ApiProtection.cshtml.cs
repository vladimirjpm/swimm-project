using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Swimm.API.Pages.Admin;

/// <summary>
/// /Admin/ApiProtection — защита читающего API от выкачки (docs/admin-pages/apiprotection.md). Страница
/// открывается сразу с каркасом: в Azure сервер из <c>OnGet</c> НЕ ходит, цифры доезжают скриптом
/// (wwwroot/js/admin/apiprotection.js) запросом GET /api/admin/apiprotection/overview.
/// </summary>
[Authorize(Roles = "Admin")]
public class ApiProtectionModel : PageModel
{
    public void OnGet() { }
}
