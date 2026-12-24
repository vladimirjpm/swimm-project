using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.API.Controllers;

/// <summary>
/// Телеметрия прод-сайта из Application Insights для админки (docs/plans/application-insights-plan.md,
/// Б1): страница /Admin/AppInsights и блок 10 дашборда. Только чтение, под входом az Влада.
/// Состояния «не настроено / нет входа / не прочитано» приходят в ответе 200 карточкой
/// (<see cref="AppInsightsConnection"/>), а не ошибкой. На проде админки нет — путь /api/admin даёт 404.
/// </summary>
[ApiController]
[Route("api/admin/appinsights")]
[Authorize(Roles = "Admin")]
[AutoValidateAntiforgeryToken]
public class AppInsightsAdminController(
    IAppInsightsReader reader, ILogligPaceStatsReader logligPace, IVisitorStatsReader visitors) : ControllerBase
{
    /// <summary>Плитки и таблицы страницы. <c>range</c> — 1h | 24h | 7d (умолчание 24h), <c>role</c> — web | prodadmin (умолчание web).</summary>
    /// <param name="refresh">true — мимо двухминутного кэша (кнопка «Обновить»).</param>
    [HttpGet("overview")]
    public async Task<IActionResult> Overview(
        [FromQuery] string? range, [FromQuery] string? role, [FromQuery] bool refresh, CancellationToken ct)
    {
        if (AppInsightsRanges.Parse(range) is not { } span)
            return BadRequest(new { error = "range — 1h, 24h или 7d" });
        if (AppInsightsRoles.Normalize(role) is not { } roleKey)
            return BadRequest(new { error = "role — web или prodadmin" });
        return Ok(await reader.GetOverviewAsync(span, roleKey, refresh, ct));
    }

    /// <summary>Сводка сайта за 24 ч для блока дашборда.</summary>
    [HttpGet("summary")]
    public async Task<IActionResult> Summary(CancellationToken ct) => Ok(await reader.GetSummaryAsync(ct));

    /// <summary>
    /// Неделя обращений к loglig.com / isr.org.il по обоим процессам: отказы 429 и сколько запросов
    /// было до них, пики по дням — блок «Темп запросов к loglig» на /Admin/Jobs.
    /// </summary>
    [HttpGet("loglig-pace")]
    public async Task<IActionResult> LogligPace([FromQuery] bool refresh, CancellationToken ct) =>
        Ok(await logligPace.GetAsync(refresh, ct));

    /// <summary>
    /// Прогноз обращений расписаний к loglig и к :2053 на 24 ч вперёд: заходы по настройкам и «Входящим»,
    /// запросов за заход — замер телеметрии (решение Влада 09.12.2026, блок на /Admin/Jobs).
    /// </summary>
    [HttpGet("loglig-forecast")]
    public async Task<IActionResult> LogligForecast(
        [FromServices] ILogligForecastService forecast, [FromQuery] bool refresh, CancellationToken ct) =>
        Ok(await forecast.GetAsync(refresh, ct));

    /// <summary>
    /// Неделя посетителей прод-сайта: живые (страница выполнила скрипт), вошедшие, открытия страниц людьми и
    /// роботами, страны и города, люди по соревнованиям — блок «Посетители» на /Admin/AppInsights. Названия
    /// соревнований — из базы этой админки, поверх кэшированного ответа.
    /// </summary>
    [HttpGet("visitors")]
    public async Task<IActionResult> Visitors(
        [FromServices] ICompetitionVisitCatalog catalog, [FromQuery] bool refresh, CancellationToken ct)
    {
        var stats = await visitors.GetAsync(refresh, ct);
        if (stats.Competitions.Count == 0) return Ok(stats);

        var rows = VisitorCompetitionRows.Merge(stats.Competitions, await catalog.LoadKeysAsync(ct));
        var names = await catalog.LoadNamesAsync(rows.Select(r => r.Key).Distinct().ToList(), ct);
        return Ok(stats with { Competitions = rows.Select(r => r with { Name = names.GetValueOrDefault(r.Key) }).ToList() });
    }
}
