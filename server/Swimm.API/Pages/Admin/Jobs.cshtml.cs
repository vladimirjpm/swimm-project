using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Pages.Admin;

/// <summary>
/// /Admin/Jobs — мониторинг фоновых служб (docs/admin-pages/jobs.md). Страница — только каркас:
/// виды «Таймлайн» и «Стена», панели и панель деталей рисуют скрипты <c>wwwroot/js/admin/jobs/</c>
/// из <c>GET /api/admin/jobs/monitor</c> (<c>JobsAdminController</c> → <c>IBackgroundJobsStatus</c>).
///
/// Единственное, что рисует сервер, — полоса «Темп запросов к loglig» (06.12.2026): две настройки
/// и не остановлены ли запросы этого процесса после 429. Состояние — на момент загрузки страницы.
/// </summary>
[Authorize(Roles = "Admin")]
public class JobsModel(ISettingsService settings, IOutboundPaceStatus pace) : PageModel
{
    /// <summary>Пауза между запросами к loglig / isr.org.il, мс (<c>LogligRequestGapMs</c>).</summary>
    public int GapMs { get; private set; }

    /// <summary>Остановка после 429, минут (<c>LogligBlockPauseMinutes</c>); 0 — выключена.</summary>
    public int BlockPauseMinutes { get; private set; }

    /// <summary>Куда ЭТОТ процесс сейчас не ходит после 429: адрес → до какого времени (UTC). Пусто — ходит везде.</summary>
    public IReadOnlyDictionary<string, DateTime> BlockedHosts { get; private set; } = new Dictionary<string, DateTime>();

    /// <summary><c>Retry-After</c> последнего 429 адреса — рядом с «остановлен до» (09.12.2026).</summary>
    public IReadOnlyDictionary<string, string> LastRetryAfter { get; private set; } = new Dictionary<string, string>();

    /// <summary>«10 в минуту» / «без паузы» — та же цифра, что пауза, но в понятных единицах.</summary>
    public string RateLabel => GapMs <= 0
        ? "без паузы"
        : $"не чаще {60000.0 / GapMs:0.#} в минуту";

    public void OnGet()
    {
        GapMs = settings.GetValue(OutboundPaceRules.GapKey, OutboundPaceRules.DefaultGapMs);
        BlockPauseMinutes = settings.GetValue(OutboundPaceRules.BlockPauseKey, OutboundPaceRules.DefaultBlockPauseMinutes);
        BlockedHosts = pace.BlockedHosts;
        LastRetryAfter = pace.LastRetryAfter;
    }
}
