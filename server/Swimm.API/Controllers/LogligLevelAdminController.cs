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
    /// Блок уровня: переключатель на три уровня, таблица параметров «уровень 1 / 2 / 3» и одна на все уровни таблица
    /// «обязательных запросов к :2053 на одно соревнование» (docs/plans/loglig-week-budget-plan.md §8) — однодневное и на
    /// <paramref name="days"/> дней.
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
            skippedJobs = LogligLevels.CardJobs.Where(j => LogligLevels.Skips(j, settings)).Order(),
            parameters = LogligLevelParams.Describe(settings),
            cost = LogligLevelCost.PerCompetition(options, daysAhead, days, raSlots),
            table = TableView(),
        });
    }

    /// <summary>Таблица «вид запроса × уровень» (docs/plans/loglig-week-budget-plan.md §15) — строки в порядке приоритета.</summary>
    private object TableView()
    {
        var stored = settings.Get(Loglig2053Table.SettingKey)?.Value;
        var table = Loglig2053Table.From(settings);
        return new
        {
            key = Loglig2053Table.SettingKey,
            isDefault = stored is null || stored == Loglig2053Table.DefaultText,
            maxQuota = Loglig2053Table.MaxQuota,
            maxPriority = Loglig2053Table.MaxPriority,
            caps = LogligLevels.All.Select(l => Loglig2053BudgetRules.CapFor(l, settings)),
            rows = table.Ordered().Select(r =>
            {
                var c = table.Cells(r.Key);
                return new
                {
                    key = r.Key, label = r.Label, pull = r.Pull, stage = r.Stage,
                    priority = c.Priority, quotas = new[] { c.L1, c.L2, c.L3 },
                    defaultPriority = r.Priority, defaults = new[] { r.L1, r.L2, r.L3 },
                };
            }),
        };
    }

    /// <summary>Старты окна start-list: следующая проверка, полоса, запросов за проверку (§6.4).</summary>
    [HttpGet("start-list/plan")]
    public async Task<IActionResult> StartListPlan(CancellationToken ct) =>
        Ok(await schedule.GetPlanAsync(settings.GetValue(JobNames.StartListDaysAheadKey, 14), StartListSweepOptions.From(settings), ct));
}
