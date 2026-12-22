using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Pages.Admin;

/// <summary>Строка блока «Лимиты по адресам»: правило из /Admin/Settings и его счёт за сегодня.</summary>
/// <param name="Limit"><c>null</c> — правила в настройке уже нет, счёт остался с начала суток.</param>
public sealed record ApiProtectionIpQuotaRow(string Rule, int? Limit, int Used, int Rejected);

/// <summary>
/// Действующие числа З3д (потолок ботов, темп страниц) из /Admin/Settings — для текста «Как это работает сейчас».
/// Читаются так же, как в <c>ReadApiDegrade</c>: число ≤ 0 — умолчание кода.
/// </summary>
public sealed record ApiProtectionLive(
    bool Bots, int BotStage1, int BotStage2, int BotStage3, int BotDiversity, bool Pace, int PacePerMinute,
    int BotConcurrent = 0, int BotConcurrentTotal = 0, int BotWaitSeconds = 0)
{
    public static ApiProtectionLive Read(ISettingsService settings)
    {
        int N(string key, int fallback) => settings.GetValue(key, 0) is > 0 and var v ? v : fallback;
        return new(
            settings.GetValue(ReadApiRules.BotLimitsKey, true),
            N(ReadApiRules.BotStage1Key, ReadApiRules.BotStage1PerHour),
            N(ReadApiRules.BotStage2Key, ReadApiRules.BotStage2PerHour),
            N(ReadApiRules.BotStage3Key, ReadApiRules.BotStage3PerHour),
            N(ReadApiRules.BotDiversityKey, ReadApiRules.BotDiversityPerHour),
            settings.GetValue(ReadApiRules.PagePaceStage2Key, true),
            N(ReadApiRules.PagePacePerMinuteKey, ReadApiRules.PagePacePerMinute),
            N(ReadApiRules.BotConcurrentPerClientKey, ReadApiRules.BotConcurrentPerClient),
            N(ReadApiRules.BotConcurrentTotalKey, ReadApiRules.BotConcurrentTotal),
            N(ReadApiRules.BotConcurrentWaitKey, ReadApiRules.BotConcurrentWaitSeconds));
    }
}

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

    /// <summary>Числа ботов и темпа сейчас — уходят скрипту data-атрибутами <c>#ap-body</c>.</summary>
    public ApiProtectionLive Live { get; private set; } = new(true, 0, 0, 0, 0, true, 0);

    public IReadOnlyList<ApiProtectionIpQuotaRow> IpQuota { get; private set; } = [];

    /// <summary>Счёт не прочитался (база недоступна) — текст ошибки вместо цифр.</summary>
    public string? IpQuotaError { get; private set; }

    /// <summary>Израильские сутки счёта.</summary>
    public DateOnly IpQuotaDay { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Params = ApiProtectionParams.Build(settings);
        Live = ApiProtectionLive.Read(settings);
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
