using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Pages.Admin;

/// <summary>Строка блока «Лимиты по адресам»: правило из /Admin/Settings и его счёт за сегодня.</summary>
/// <param name="Limit"><c>null</c> — правила в настройке уже нет, счёт остался с начала суток.</param>
public sealed record ApiProtectionIpQuotaRow(string Rule, int? Limit, int Used, int Rejected);

/// <summary>
/// /Admin/ApiProtection — защита читающего API от выкачки (docs/admin-pages/apiprotection.md). Страница
/// открывается сразу с каркасом: в Azure сервер из <c>OnGet</c> НЕ ходит в App Insights, цифры доезжают скриптом
/// (wwwroot/js/admin/apiprotection.js) запросом GET /api/admin/apiprotection/overview. Блок «Параметры защиты»
/// рисует сервер: значения /Admin/Settings — из памяти процесса, у App Service — умолчания кода. Блок «Лимиты по
/// адресам» (З3г) — тоже сервер: крошечная таблица своей базы, сайт пишет её раз в 15 секунд.
/// </summary>
[Authorize(Roles = "Admin")]
public class ApiProtectionModel(ISettingsService settings, IReadApiIpQuotaStore ipQuota) : PageModel
{
    public IReadOnlyList<ApiProtectionParam> Params { get; private set; } = [];

    public IReadOnlyList<ApiProtectionIpQuotaRow> IpQuota { get; private set; } = [];

    /// <summary>Счёт не прочитался (база недоступна) — текст ошибки вместо цифр.</summary>
    public string? IpQuotaError { get; private set; }

    /// <summary>Израильские сутки счёта.</summary>
    public DateOnly IpQuotaDay { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Params = ApiProtectionParams.Build(settings);
        IpQuotaDay = ReadApiIpQuotaRules.Day(DateTimeOffset.UtcNow);
        var rules = ReadApiIpQuotaRules.Parse(settings.GetValue(ReadApiIpQuotaRules.SettingKey, ""));
        IReadOnlyList<ReadApiIpQuotaCount> counts;
        try
        {
            counts = await ipQuota.LoadDayAsync(IpQuotaDay, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            IpQuotaError = ex.Message;
            counts = [];
        }
        IpQuota = BuildIpQuota(rules, counts);
    }

    /// <summary>Сперва правила в порядке настройки, затем счёт правил, которых в настройке уже нет.</summary>
    internal static IReadOnlyList<ApiProtectionIpQuotaRow> BuildIpQuota(
        ReadApiIpQuotaRules.RuleSet rules, IReadOnlyList<ReadApiIpQuotaCount> counts)
    {
        var byRule = counts.ToDictionary(c => c.Rule, StringComparer.Ordinal);
        var rows = rules.Rules
            .Select(r => byRule.Remove(r.Key, out var c)
                ? new ApiProtectionIpQuotaRow(r.Key, r.Limit, c.Used, c.Rejected)
                : new ApiProtectionIpQuotaRow(r.Key, r.Limit, 0, 0))
            .ToList();
        rows.AddRange(byRule.Values.OrderBy(c => c.Rule, StringComparer.Ordinal)
            .Select(c => new ApiProtectionIpQuotaRow(c.Rule, null, c.Used, c.Rejected)));
        return rows;
    }
}
