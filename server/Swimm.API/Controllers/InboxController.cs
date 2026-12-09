using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Swimm.API.Inbox;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;

namespace Swimm.API.Controllers;

/// <summary>
/// «Что качать» для человека, который вручную скачивает файлы с loglig
/// (docs/plans/azure-inbox-plan.md §7-бис, этап И3-бис): <c>GET /api/inbox/status?user=&lt;ключ&gt;</c>.
/// Без входа на сайт — по ключу из <c>Sys_InboxKeys</c> (выдаёт CLI <c>--inbox-key-create</c>).
///
/// Правила доступа:
/// <list type="bullet">
///   <item>нет ключа, неверный, истёкший или отозванный — 404 без тела, как у несуществующего адреса:
///     не подсказываем, что адрес есть;</item>
///   <item>лимит частоты по IP — политика <see cref="RateLimitPolicy"/> (перебор ключа);</item>
///   <item>ключ в адресе вычищается из телеметрии целиком (<c>QueryStringRedactor</c>, путь <c>/api/inbox</c>);</item>
///   <item>ответ не кэшируется нигде (<c>no-store</c>) и не индексируется.</item>
/// </list>
/// Ключ можно передать и заголовком <see cref="KeyHeader"/> — для будущих клиентов-программ.
///
/// ⚠ Без <c>[ApiController]</c> намеренно: с ним 404 получил бы тело ProblemDetails и стал бы
/// отличим от «адреса нет».
/// </summary>
public class InboxController : ControllerBase
{
    public const string RateLimitPolicy = "inbox";

    /// <summary>Запросов в минуту с одного адреса. Человеку с браузером хватает с запасом.</summary>
    public const int RateLimitPerMinute = 20;

    public const string KeyHeader = "X-Inbox-Key";

    private readonly IInboxService _inbox;
    private readonly TimeProvider _time;

    public InboxController(IInboxService inbox, TimeProvider time)
    {
        _inbox = inbox;
        _time = time;
    }

    [HttpGet("/api/inbox/status")]
    [EnableRateLimiting(RateLimitPolicy)]
    public async Task<IActionResult> Status([FromQuery] string? user, [FromQuery] string? format, CancellationToken ct)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var rawKey = !string.IsNullOrEmpty(user) ? user : Request.Headers[KeyHeader].ToString();
        if (await _inbox.AuthenticateAsync(rawKey, now, ct) is null)
            return NotFound();

        // Заголовки — только после ключа: у отказа их быть не должно, иначе 404 отличим от
        // «адреса нет» (на проде пойман 09.12.2026 сравнением ответов).
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        Response.Headers["Referrer-Policy"] = "no-referrer";

        var today = DateOnly.FromDateTime(IsraelTime.ToLocal(now));
        var status = await _inbox.GetStatusAsync(today, now, ct);

        if (WantsJson(format))
            return new JsonResult(status);
        return Content(InboxStatusHtml.Render(status), "text/html; charset=utf-8");
    }

    /// <summary>JSON — по <c>?format=json</c> или когда клиент просит только JSON (не браузер).</summary>
    private bool WantsJson(string? format)
    {
        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(format, "html", StringComparison.OrdinalIgnoreCase)) return false;
        var accept = Request.Headers.Accept.ToString();
        return accept.Contains("application/json", StringComparison.OrdinalIgnoreCase)
               && !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }
}
