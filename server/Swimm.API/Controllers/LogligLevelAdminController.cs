using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Controllers;

/// <summary>
/// Уровень обращений к loglig.com:2053 на /Admin/Jobs (docs/plans/loglig-request-levels-plan.md §6). Только чтение:
/// уровень и параметры сохраняет тот же <c>PUT /api/admin/settings/{key}</c>, что везде в админке.
/// </summary>
[ApiController]
[Route("api/admin/jobs")]
[Authorize(Roles = "Admin")]
[AutoValidateAntiforgeryToken]
public class LogligLevelAdminController(ISettingsService settings, IStartListScheduleService schedule) : ControllerBase
{
    /// <summary>
    /// Блок уровня: переключатель, таблица параметров «уровень 1 / уровень 2» и «запросов к :2053 на одно
    /// соревнование» у каждого уровня (§6.2-бис) — однодневное и на <paramref name="days"/> дней.
    /// </summary>
    [HttpGet("loglig-level")]
    public IActionResult Level([FromQuery] int days = LogligLevelCost.DefaultMultiDays)
    {
        var options = StartListSweepOptions.From(settings);
        var daysAhead = settings.GetValue(JobNames.StartListDaysAheadKey, 14);
        var raSlots = ResultsAutoLevelRules.Slots(settings);
        return Ok(new
        {
            level = options.Level,
            label = LogligLevels.Label(options.Level),
            @switch = LogligLevels.Switch(settings.Get(LogligLevels.SettingKey)?.Value),
            skippedOnLevel1 = LogligLevels.Level1SkippedJobs.Order(),
            parameters = LogligLevelParams.Describe(settings),
            cost = new[]
            {
                LogligLevelCost.PerCompetition(LogligLevels.Gentle, options, daysAhead, days, raSlots),
                LogligLevelCost.PerCompetition(LogligLevels.Standard, options, daysAhead, days, raSlots),
            },
        });
    }

    /// <summary>Старты окна start-list: следующая проверка, полоса, запросов за проверку (§6.4).</summary>
    [HttpGet("start-list/plan")]
    public async Task<IActionResult> StartListPlan(CancellationToken ct) =>
        Ok(await schedule.GetPlanAsync(settings.GetValue(JobNames.StartListDaysAheadKey, 14), StartListSweepOptions.From(settings), ct));
}
