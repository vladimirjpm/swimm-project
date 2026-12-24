using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.AppInsights;

/// <summary>
/// <see cref="IVisitorStatsReader"/>: неделя запросов прод-сайта из <c>AppRequests</c>. Тот же шов, что у
/// /Admin/AppInsights: <see cref="IAppInsightsQueryRunner"/> под входом az, таймаут, сбой — карточкой
/// состояния, удачный ответ в кэше на 2 минуты.
///
/// Метки <c>swimm.human</c> / <c>swimm.signed_in</c> и настоящий адрес пишутся с выката 07.12.2026: дни до
/// него показывают нули в «людях», а места — сервер в Рамат-Гане (адрес фронтенда App Service).
/// </summary>
internal sealed class VisitorStatsReader(
    IOptions<AppInsightsOptions> options,
    IAppInsightsQueryRunner runner,
    IMemoryCache cache,
    ILogger<VisitorStatsReader> logger,
    TimeProvider? time = null) : IVisitorStatsReader
{
    public const int Days = 7;
    public const string DaysName = "days";
    public const string PlacesName = "places";
    public const string CompetitionsName = "competitions";
    public const int MaxPlaces = 20;
    public const int MaxCompetitions = 200;

    private const string CacheKey = "visitor-stats";
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>Запросы прод-сайта за неделю с разобранными метками.</summary>
    private static readonly string Source =
        "AppRequests | where TimeGenerated > ago(7d) "
        + $"| where AppRoleName == '{AppInsightsRoles.WebRoleName}' "
        + "| extend Src=tostring(Properties['swimm.source']), Human=tostring(Properties['swimm.human']), "
        // Свои, посчитанные до входа администратора (24.12.2026); метки обычно нет — 0.
        + "Undo=coalesce(tolong(Properties['swimm.human_undo']), 0), "
        + "SignedIn=tostring(Properties['swimm.signed_in']), UrlPath=tostring(parse_url(Url).Path), "
        + "IsIsrael=ClientCountryOrRegion=='Israel'";

    private const string DayKql = "Day=startofday(datetime_utc_to_local(TimeGenerated, 'Asia/Jerusalem'))";

    /// <summary>
    /// Открытие страницы — сам HTML: имя запроса «GET /путь» (у контроллеров — «GET api/…», у Razor — «GET Admin/…»),
    /// кроме перерисовки ошибки и API с ведущим «/».
    /// </summary>
    private const string PageLoad = "(Name startswith 'GET /' and Name != 'GET /error' and UrlPath !startswith '/api')";

    /// <summary>По дням Израиля: живые, вошедшие, открытия страниц людьми и роботами, роботы, сканеры.</summary>
    internal static readonly string DaysKql =
        $"{Source} | summarize Humans=countif(Human=='new')-sum(Undo), "
        + "HumansIsrael=countif(Human=='new' and IsIsrael)-sumif(Undo, IsIsrael), SignedIn=countif(SignedIn=='new'), "
        + $"PageLoads=countif({PageLoad} and Src=='visitor'), BotPageLoads=countif({PageLoad} and Src=='bot'), "
        + "BotRequests=countif(Src=='bot'), ScannerRequests=countif(Src=='scanner') "
        + $"by {DayKql} | order by Day desc";

    /// <summary>
    /// Люди по соревнованиям: <c>swimm.visit</c> — плюс один, <c>swimm.visit_undo</c> («e87:2,c5:1», свои) —
    /// минус столько. Обе метки на одном запросе не бывают.
    /// </summary>
    internal static readonly string CompetitionsKql =
        $"{Source} | extend Visit=tostring(Properties['swimm.visit']), VisitUndo=tostring(Properties['swimm.visit_undo']) "
        + "| where isnotempty(Visit) or isnotempty(VisitUndo) "
        + "| extend Parts=iff(isnotempty(Visit), pack_array(Visit), split(VisitUndo, ',')) "
        + "| mv-expand Part=Parts to typeof(string) "
        + "| extend Key=tostring(split(Part, ':')[0]), N=iff(isnotempty(Visit), 1, -toint(split(Part, ':')[1])) "
        + $"| summarize Humans=sum(N), Israel=sumif(N, IsIsrael) by {DayKql}, Key "
        + $"| where Humans > 0 | order by Day desc, Humans desc | take {MaxCompetitions}";

    /// <summary>Страна и город живых посетителей (одна строка на посетителя в день).</summary>
    internal static readonly string PlacesKql =
        $"{Source} | where Human == 'new' or Undo > 0 "
        + "| summarize Humans=countif(Human=='new')-sum(Undo) by Country=ClientCountryOrRegion, City=ClientCity "
        + "| where Humans > 0 "
        + $"| top {MaxPlaces} by Humans desc";

    public async Task<VisitorStats> GetAsync(bool refresh = false, CancellationToken ct = default)
    {
        if (!refresh && cache.TryGetValue(CacheKey, out VisitorStats? cached) && cached is not null)
            return cached;

        var o = options.Value;
        var missing = o.MissingKeys();
        if (missing.Count > 0) return Empty(AppInsightsConnections.NotConfigured(missing));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(AppInsightsReader.Timeout);
        try
        {
            var rows = await runner.RunAsync(o.WorkspaceId!.Trim(),
                [new(DaysName, DaysKql), new(PlacesName, PlacesKql), new(CompetitionsName, CompetitionsKql)], cts.Token);
            if (!rows.TryGetValue(DaysName, out var days) || !rows.TryGetValue(PlacesName, out var places)
                || !rows.TryGetValue(CompetitionsName, out var competitions))
                return Empty(AppInsightsConnections.NoData());

            var stats = new VisitorStats(AppInsightsConnections.Ok(), Days,
                days.Rows.Select(Day).ToList(), places.Rows.Select(Place).ToList(),
                competitions.Rows.Select(Competition).ToList(), Now());
            cache.Set(CacheKey, stats, AppInsightsReader.CacheFor);
            return stats;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Текст ответа Azure в журнал не пишем (в нём бывает имя учётной записи) — только вид сбоя.
            logger.LogWarning("Посетители: чтение Log Analytics не удалось ({Type})", ex.GetType().Name);
            return Empty(AppInsightsErrorClassifier.Classify(ex, AppInsightsReader.Timeout));
        }
    }

    private VisitorStats Empty(AppInsightsConnection connection) => new(connection, Days, [], [], [], Now());

    private static VisitorDay Day(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Date(r, "Day") ?? default,
        AppInsightsRowMapper.Long(r, "Humans"), AppInsightsRowMapper.Long(r, "HumansIsrael"), AppInsightsRowMapper.Long(r, "SignedIn"),
        AppInsightsRowMapper.Long(r, "PageLoads"), AppInsightsRowMapper.Long(r, "BotPageLoads"),
        AppInsightsRowMapper.Long(r, "BotRequests"), AppInsightsRowMapper.Long(r, "ScannerRequests"));

    private static VisitorPlace Place(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Text(r, "Country"), AppInsightsRowMapper.Text(r, "City"),
        AppInsightsRowMapper.Long(r, "Humans"));

    private static VisitorCompetition Competition(IReadOnlyDictionary<string, object?> r) => new(
        AppInsightsRowMapper.Date(r, "Day") ?? default, AppInsightsRowMapper.Text(r, "Key"), null,
        AppInsightsRowMapper.Long(r, "Humans"), AppInsightsRowMapper.Long(r, "Israel"));

    private DateTime Now() => _time.GetUtcNow().UtcDateTime;
}
