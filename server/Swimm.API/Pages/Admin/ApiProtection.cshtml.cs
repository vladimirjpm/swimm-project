using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Swimm.Application.Abstractions;

namespace Swimm.API.Pages.Admin;

/// <summary>
/// /Admin/ApiProtection — защита читающего API от выкачки (docs/admin-pages/apiprotection.md). Страница
/// открывается сразу с каркасом: в Azure сервер из <c>OnGet</c> НЕ ходит, цифры доезжают скриптом
/// (wwwroot/js/admin/apiprotection.js) запросом GET /api/admin/apiprotection/overview. Блок «Параметры защиты»
/// рисует сервер: значения /Admin/Settings — из памяти процесса, у App Service — умолчания кода.
/// </summary>
[Authorize(Roles = "Admin")]
public class ApiProtectionModel(ISettingsService settings) : PageModel
{
    public IReadOnlyList<ApiProtectionParam> Params { get; private set; } = [];

    public void OnGet() => Params = ApiProtectionParams.Build(settings);
}
