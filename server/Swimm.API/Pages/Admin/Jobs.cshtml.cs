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
/// С 11.12.2026 полоса лежит в попапе «Подробно», а те же значения уходят JSON-ом в строку «loglig».
/// </summary>
[Authorize(Roles = "Admin")]
public class JobsModel(ISettingsService settings, IOutboundPaceStatus pace, ICompetitionLoglig2053Marks marks) : PageModel
{
    /// <summary>
    /// Соревнования, затянутые при закрытом :2053 (<c>Competitions.Loglig2053SkippedAt</c>, 09.12.2026):
    /// не добраны зачёт, промежуточные, игроки и пол — перезатянуть, когда :2053 откроется.
    /// </summary>
    public IReadOnlyList<Loglig2053SkippedCompetition> Skipped2053 { get; private set; } = [];

    /// <summary>Пауза между запросами к loglig / isr.org.il, мс (<c>LogligRequestGapMs</c>).</summary>
    public int GapMs { get; private set; }

    /// <summary>Остановка после 429, минут (<c>LogligBlockPauseMinutes</c>); 0 — выключена.</summary>
    public int BlockPauseMinutes { get; private set; }

    /// <summary>Куда ЭТОТ процесс сейчас не ходит после 429: адрес → до какого времени (UTC). Пусто — ходит везде.</summary>
    public IReadOnlyDictionary<string, DateTime> BlockedHosts { get; private set; } = new Dictionary<string, DateTime>();

    /// <summary><c>Retry-After</c> последнего 429 адреса — рядом с «остановлен до» (09.12.2026).</summary>
    public IReadOnlyDictionary<string, string> LastRetryAfter { get; private set; } = new Dictionary<string, string>();

    /// <summary>
    /// Выключатели :2053 (решение Влада 09.12.2026): <c>Loglig2053ManualEnabled</c> (админка, CLI) и
    /// <c>Loglig2053JobsEnabled</c> (расписания). Настройки общие для прода и ProdAdmin — в отличие от
    /// «остановлен до», это не про один процесс. Хоть один false — жёлтая строка в полосе.
    /// </summary>
    public bool Loglig2053Manual { get; private set; } = true;

    /// <inheritdoc cref="Loglig2053Manual"/>
    public bool Loglig2053Jobs { get; private set; } = true;

    /// <summary>«10 в минуту» / «без паузы» — та же цифра, что пауза, но в понятных единицах.</summary>
    public string RateLabel => GapMs <= 0
        ? "без паузы"
        : $"не чаще {60000.0 / GapMs:0.#} в минуту";

    public async Task OnGetAsync(CancellationToken ct)
    {
        Skipped2053 = await marks.ListAsync(ct);
        GapMs = settings.GetValue(OutboundPaceRules.GapKey, OutboundPaceRules.DefaultGapMs);
        BlockPauseMinutes = settings.GetValue(OutboundPaceRules.BlockPauseKey, OutboundPaceRules.DefaultBlockPauseMinutes);
        BlockedHosts = pace.BlockedHosts;
        LastRetryAfter = pace.LastRetryAfter;
        Loglig2053Manual = settings.GetValue(OutboundPaceRules.Loglig2053ManualKey, OutboundPaceRules.DefaultLoglig2053Enabled);
        Loglig2053Jobs = settings.GetValue(OutboundPaceRules.Loglig2053JobsKey, OutboundPaceRules.DefaultLoglig2053Enabled);
    }
}
