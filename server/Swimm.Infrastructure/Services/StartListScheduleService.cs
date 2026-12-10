using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Плановый обход стартовых протоколов (docs/plans/start-list-plan.md, шаг С10; частота — П3,
/// docs/plans/prod-auto-pull-plan.md §4.3).
///
/// Порядок: раз в сутки (первый тик дня по Израилю, <see cref="StartListSweepRules.DetailsDue"/>)
/// дочитать <c>logligId</c> стартам окна, у которых его нет (С2); затем по каждому старту окна
/// решить правилом <see cref="StartListSweepRules.Decide"/>, пора ли его смотреть в этот тик, и
/// затянуть протокол у тех, кому пора. Решение берёт данные из журнала заборов
/// <c>Sys_StartListPulls</c> и (в день старта) время первого заплыва из <c>CompetitionEntries</c>.
///
/// Скоуп на соревнование, а не на весь обход: забор одного чемпионата — под две сотни
/// запросов с вежливой паузой, то есть минуты, и держать один <c>DbContext</c> (с его
/// change tracker-ом) на всё окно нельзя. Поэтому сюда приходит <see cref="IServiceScopeFactory"/>,
/// а не готовый <c>IStartListPullService</c>.
/// </summary>
public sealed class StartListScheduleService : IStartListScheduleService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<StartListScheduleService> _logger;

    public StartListScheduleService(
        IServiceScopeFactory scopeFactory, ILogger<StartListScheduleService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task<StartListSweepReport> RunAsync(
        int daysAhead, DateTime? previousRunAt = null, CancellationToken ct = default,
        StartListSweepOptions? options = null)
    {
        var o = options ?? StartListSweepOptions.Standard;
        var window = Math.Max(1, daysAhead);
        var now = DateTime.UtcNow;
        var today = StartListSweepRules.IsraelToday(now);
        var horizon = today.AddDays(window);

        int detailsChecked = 0, detailsResolved = 0;
        var detailsRan = StartListSweepRules.DetailsDue(previousRunAt, now);
        List<StartListSweepCandidate> candidates;

        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            if (detailsRan)
            {
                var discovery = scope.ServiceProvider.GetRequiredService<ICompetitionDiscoveryService>();
                (detailsChecked, detailsResolved) = await discovery.RefreshUpcomingDetailsAsync(window, ct);
            }

            var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
            candidates = (await LoadCandidatesAsync(db, today, horizon, window, ct)).Select(r => r.Candidate).ToList();
        }

        var decisions = candidates
            .Select(c => (Candidate: c, Verdict: StartListSweepRules.Decide(c, now, window, o)))
            .Where(d => d.Verdict is not (StartListSweepVerdict.OutOfWindow or StartListSweepVerdict.WaitingLogligId
                or StartListSweepVerdict.OutOfLevelWindow))
            .ToList();
        var due = decisions.Where(d => d.Verdict == StartListSweepVerdict.Due)
            .Select(d => d.Candidate).ToList();

        // Заборы целиком на loglig.com:2053 (09.12.2026): закрыт — не тянем вовсе и строк error не пишем.
        string? skipped = null;
        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            var s = scope.ServiceProvider.GetService<ISettingsService>();
            if (due.Count > 0 && s is not null && !OutboundPaceRules.Loglig2053Allowed(s))
            {
                skipped = OutboundPaceRules.Loglig2053SkippedText();
                due = [];
            }
        }

        int pulled = 0, failed = 0, sheetEmpty = 0, sheetUnchanged = 0, sheetFailed = 0;
        foreach (var candidate in due)
        {
            var orgCompId = candidate.OrgCompId;
            ct.ThrowIfCancellationRequested();

            await using var scope = _scopeFactory.CreateAsyncScope();
            var startList = scope.ServiceProvider.GetRequiredService<IStartListPullService>();
            // Режим забора (09.12.2026): One SL — заявки из общего листа, Full SL — обход заплывов.
            // Уровень 1 (loglig-request-levels-plan §2.7): всегда только SL за даты федерации, без программы.
            var sheetOnly = o.IsGentle || StartListModes.Parse(scope.ServiceProvider.GetService<ISettingsService>()?
                .Get(StartListModes.SettingKey)?.Value) == StartListModes.Sheet;
            try
            {
                // Сначала SL (лист дня одним запросом): пуст или не изменился — заплывы не спрашиваем.
                // Дальнему старту, если SL не прочитался, — проба первых заплывов.
                var pull = await startList.PullAsync(orgCompId,
                    new StartListPullOptions(
                        StopEarlyIfNoSeed: StartListSweepRules.StopEarlyIfNoSeed(candidate, now, o),
                        SheetFirst: true, SheetOnly: sheetOnly, SheetDaysFromFederation: o.IsGentle), ct);
                // Забор с ошибкой (429 loglig, страница не прочиталась) исключения не бросает — он пишет
                // строку error в журнал. Считать его «забранным» нельзя: 09.12.2026 итог гласил
                // «забрано 10 из 10» при 10 ошибках.
                if (pull.Status == StartListPullStatus.Error) failed++;
                else pulled++;
                switch (pull.Sheet)
                {
                    case StartListSheetOutcome.Empty: sheetEmpty++; break;
                    case StartListSheetOutcome.Unchanged: sheetUnchanged++; break;
                    case StartListSheetOutcome.Failed: sheetFailed++; break;
                }
                _logger.LogInformation(
                    "Стартовый протокол (фон) compID={OrgCompId}: {Status}, новых {Added}, снялись {Removed}",
                    orgCompId, pull.Status, pull.Added, pull.Removed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Отмену НЕ глотаем: при остановке приложения обход обязан прекратиться сразу,
                // а не логировать по предупреждению на каждое оставшееся соревнование.
                failed++;
                _logger.LogWarning(ex, "Стартовый протокол (фон): забор compID={OrgCompId} не удался", orgCompId);
            }
        }

        var report = new StartListSweepReport(
            detailsChecked, detailsResolved,
            Total: decisions.Count,
            Pulled: pulled,
            Due: due.Count,
            TooEarly: decisions.Count(d => d.Verdict == StartListSweepVerdict.TooEarly),
            Started: decisions.Count(d => d.Verdict == StartListSweepVerdict.Started),
            DetailsRan: detailsRan,
            SheetEmpty: sheetEmpty,
            SheetUnchanged: sheetUnchanged,
            SheetFailed: sheetFailed,
            Failed: failed,
            Skipped: skipped);

        _logger.LogInformation(
            "Стартовый протокол (фон): детали {DetailsRan} — проверено {Checked}, добыто {Resolved}; " +
            "в окне {Total}, пора {Due}, рано {TooEarly}, начались {Started}; заборов {Pulled}",
            detailsRan ? "шли" : "не в этот тик", detailsChecked, detailsResolved,
            report.Total, report.Due, report.TooEarly, report.Started, pulled);

        return report;
    }

    /// <summary>
    /// Старты окна с тем, что нужно правилу: журнал заборов (только за окно — раньше посев не
    /// выкладывают) и время первого заплыва у сегодняшних. Три запроса на тик, без сети.
    /// </summary>
    public async Task<StartListSweepPlan> GetPlanAsync(int daysAhead, StartListSweepOptions options, CancellationToken ct = default)
    {
        var window = Math.Max(1, daysAhead);
        var now = DateTime.UtcNow;
        var today = StartListSweepRules.IsraelToday(now);
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        var loaded = await LoadCandidatesAsync(db, today, today.AddDays(window), window, ct);

        var rows = loaded.Select(r =>
            {
                var c = r.Candidate;
                var verdict = StartListSweepRules.Decide(c, now, window, options);
                var last = c.Pulls.MaxBy(p => p.PulledAt);
                var days = StartListSweepRules.DaysToStart(c.DateStart, now);
                var federationDays = StartListSheetRules.FederationDays(c.DateStart, r.DateEnd).Count;
                var slotPassed = days == 0
                    && LocalHourSlots.LastTodayAt(now, StartListSweepRules.SlotsFor(0, options)) is { } slot
                    && last is not null && last.PulledAt >= slot;
                return new StartListSweepPlanRow(
                    c.OrgCompId, r.Name, c.DateStart, r.DateEnd, days, c.HasLogligId,
                    StartListSweepRules.IsSeeded(c.Pulls), Verdicts.Name(verdict),
                    last?.PulledAt, last?.Status, last?.Entries,
                    StartListSweepRules.NextDueAt(c, now, window, options),
                    options.IsGentle ? federationDays : 1 + federationDays,
                    options.IsGentle && slotPassed && last!.Status == StartListPullStatus.Empty);
            })
            .Where(r => r.Verdict != Verdicts.Name(StartListSweepVerdict.OutOfWindow))
            .OrderBy(r => r.NextDueAt ?? DateTime.MaxValue).ThenBy(r => r.DateStart)
            .ToList();

        return new StartListSweepPlan(now, options.Level, window, options.Window(window),
            rows.Any(r => r.Verdict == Verdicts.Name(StartListSweepVerdict.Due)), rows);
    }

    /// <summary>Имена вердиктов для API (camelCase, как у остальных строковых статусов).</summary>
    private static class Verdicts
    {
        public static string Name(StartListSweepVerdict v) => v switch
        {
            StartListSweepVerdict.Due => "due",
            StartListSweepVerdict.TooEarly => "tooEarly",
            StartListSweepVerdict.Started => "started",
            StartListSweepVerdict.OutOfWindow => "outOfWindow",
            StartListSweepVerdict.WaitingLogligId => "waitingLogligId",
            StartListSweepVerdict.OutOfLevelWindow => "outOfLevelWindow",
            _ => v.ToString(),
        };
    }

    private sealed record LoadedCandidate(StartListSweepCandidate Candidate, string Name, DateTime DateEnd);

    private static async Task<List<LoadedCandidate>> LoadCandidatesAsync(
        SwimmDbContext db, DateTime today, DateTime horizon, int window, CancellationToken ct)
    {
        var rows = await db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => d.Status != DiscoveredCompetitionStatus.Ignored
                        && d.DateStart >= today
                        && d.DateStart <= horizon)
            .Select(d => new { d.OrgCompId, d.DateStart, d.DateEnd, d.Name, HasLogligId = d.LogligId != null })
            .ToListAsync(ct);
        if (rows.Count == 0) return [];

        var ids = rows.Select(r => r.OrgCompId).ToList();
        var pullsSince = DateTime.SpecifyKind(today.AddDays(-window - 1), DateTimeKind.Utc);
        var pulls = (await db.StartListPulls.AsNoTracking()
                .Where(p => ids.Contains(p.OrgCompId) && p.PulledAt >= pullsSince)
                .Select(p => new { p.OrgCompId, p.PulledAt, p.Status, p.Events, p.Entries, p.Added, p.Removed, p.Moved })
                .ToListAsync(ct))
            .ToLookup(p => p.OrgCompId,
                p => new StartListPullFact(p.PulledAt, p.Status, p.Events, p.Entries, p.Added, p.Removed, p.Moved));

        // Первый заплыв нужен только стартам сегодня: «до первого заплыва, потом не трогать».
        // Окно — сутки по Израилю в UTC; заплыв на чужую дату (Р86) сюда не попадёт.
        var todayIds = rows.Where(r => r.DateStart.Date == today).Select(r => r.OrgCompId).ToList();
        var firstHeats = new Dictionary<int, DateTime>();
        if (todayIds.Count > 0
            && IsraelTime.ToUtc(today) is { } dayStart
            && IsraelTime.ToUtc(today.AddDays(1)) is { } dayEnd)
        {
            var dayStartUtc = DateTime.SpecifyKind(dayStart, DateTimeKind.Utc);
            var dayEndUtc = DateTime.SpecifyKind(dayEnd, DateTimeKind.Utc);
            firstHeats = await db.CompetitionEntries.AsNoTracking()
                .Where(e => todayIds.Contains(e.OrgCompId)
                            && e.HeatStartAt >= dayStartUtc && e.HeatStartAt < dayEndUtc)
                .GroupBy(e => e.OrgCompId)
                .Select(g => new { OrgCompId = g.Key, First = g.Min(e => e.HeatStartAt) })
                .ToDictionaryAsync(x => x.OrgCompId, x => x.First!.Value, ct);
        }

        return rows.Select(r => new LoadedCandidate(new StartListSweepCandidate(
                r.OrgCompId, r.DateStart, r.HasLogligId, [.. pulls[r.OrgCompId]],
                firstHeats.TryGetValue(r.OrgCompId, out var first) ? first : null), r.Name ?? string.Empty, r.DateEnd))
            .ToList();
    }
}
