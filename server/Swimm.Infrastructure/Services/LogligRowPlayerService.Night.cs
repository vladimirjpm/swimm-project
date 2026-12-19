using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Ночной шаг страниц (этап 2б, П2, docs/plans/loglig-2b-night-queue-spec.md §6): план — только дисциплины, где плыл
/// пловец без loglig-id; чтение — не больше остатка дня, с места остановки. Все запросы — под целью
/// <see cref="Loglig2053Rows.HeatPages"/>, сетка тоже: иначе она посчиталась бы «программой» (забор) мимо остатка.
/// Старые <see cref="StampAsync"/> / <see cref="StampDayAsync"/> не меняются — ими пользуются CLI и ручные кнопки.
/// </summary>
public sealed partial class LogligRowPlayerService
{
    private sealed record NightScope(int? LogligId, List<int> DayIds, string SingleDayDate, string? Problem);

    public async Task<LogligRowPlayerPagePlan> PlanPagesAsync(LogligRowsNightTarget target, CancellationToken ct = default)
    {
        var scope = await NightScopeAsync(target, ct);
        if (scope.Problem is not null) return new(false, scope.Problem, 0, [], 0);

        var rows = await WantedAsync(scope.DayIds, ct);
        if (rows.Count == 0)
            return new(true, "искать некого: у всех личных строк игрок есть или у пловца подтверждённый loglig-id", 0, [], 0);
        var wanted = rows.Distinct().ToList();

        try
        {
            using var purpose = Loglig2053Purpose.Begin(Loglig2053Rows.HeatPages);
            var grid = await provider.FetchDisciplineGridAsync(scope.LogligId!.Value, ct);
            var pages = LogligRowPlayerPagePlanRules.Plan(grid, wanted);
            return new(true, $"строк без игрока {rows.Count}, страниц в плане {pages.Count} из {grid.Count(g => !g.IsRelay)}",
                rows.Count, pages, 1);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return new(false, "сетка: " + ex.Message, rows.Count, [], 0, Stopped: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Ночь: сетка дисциплин {Target} не прочиталась", target.Label);
            return new(false, "сетка не прочиталась: " + ex.Message, rows.Count, [], 1);
        }
    }

    public async Task<LogligRowPlayerPagesReport> StampPagesAsync(LogligRowsNightTarget target, IReadOnlyList<int> pages,
        int maxRequests, string trigger, CancellationToken ct = default)
    {
        if (pages.Count == 0) return new(true, "страниц в плане нет", 0, 0, []);
        if (maxRequests <= 0) return new(true, "остаток 0 — не читали", 0, 0, pages);

        var scope = await NightScopeAsync(target, ct);
        if (scope.Problem is not null) return new(false, scope.Problem, 0, 0, pages);

        LogligRowPlayerPagesRead? read = null;
        var report = await GuardedAsync(target.OrgCompId, scope.DayIds.Min(), async () =>
        {
            using (Loglig2053Purpose.Begin(Loglig2053Rows.HeatPages))
                read = await Pages.ReadAsync(pages, requestsBefore: 0, scope.SingleDayDate, readBudget: null, maxRequests, ct);
            var left = pages.Count - read.ReadIds.Count;
            var applied = await ApplyAsync(read, scope.DayIds, allowUntimed: false,
                $"ночь: страниц осталось {left}", ct, notReachedWhy: read.Stop is null ? "кончился остаток дня" : "отказ :2053");
            return (applied, (int?)scope.DayIds.Min());
        }, trigger, ct);

        var readIds = read?.ReadIds ?? [];
        var pagesLeft = pages.Where(p => !readIds.Contains(p)).ToList();
        return new LogligRowPlayerPagesReport(report.Ok, report.Message, readIds.Count, read?.Requests ?? 0, pagesLeft,
            report.Written, report.LinkedCards, report.MergedTwins, Stopped: read?.Stop is not null);
    }

    public async Task<LogligRowPlayerPagesReport> StampSuppliedPagesAsync(LogligRowsNightTarget target,
        IReadOnlyList<LogligSuppliedPage> pages, string trigger, CancellationToken ct = default)
    {
        if (pages.Count == 0) return new(true, "страниц нет", 0, 0, []);
        var scope = await NightScopeAsync(target, ct);
        if (scope.Problem is not null) return new(false, scope.Problem, 0, 0, []);

        var read = LogligRowPlayerPages.FromSupplied(pages, scope.SingleDayDate);
        var report = await GuardedAsync(target.OrgCompId, scope.DayIds.Min(), async () =>
        {
            // Страницы не все по построению (только нужные дисциплины) — строки без времени не сводим.
            var applied = await ApplyAsync(read, scope.DayIds, allowUntimed: false,
                "страницы из папки «Входящих»", ct);
            return (applied, (int?)scope.DayIds.Min());
        }, trigger, ct);
        return new LogligRowPlayerPagesReport(report.Ok, report.Message, read.ReadIds.Count, 0, [],
            report.Written, report.LinkedCards, report.MergedTwins);
    }

    /// <summary>loglig-id и дни цели: день-сосед (Р124) — он сам и номер соседа; иначе дни compID, как у <see cref="StampAsync"/>.</summary>
    private async Task<NightScope> NightScopeAsync(LogligRowsNightTarget target, CancellationToken ct)
    {
        if (target is { DayId: int day, LogligId: int sibling })
        {
            var date = await db.Competitions.AsNoTracking().Where(c => c.Id == day).Select(c => c.Date).FirstOrDefaultAsync(ct);
            return date is null
                ? new(null, [], "", $"соревнования #{day} нет")
                : new(sibling, [day], date, null);
        }

        var logligId = target.LogligId ?? await db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => d.OrgCompId == target.OrgCompId).Select(d => d.LogligId).FirstOrDefaultAsync(ct);
        if (logligId is not int id)
            return new(null, [], "", "у соревнования нет loglig-id — страниц дисциплин взять неоткуда");
        var days = (await CompetitionIdentity.ResolveDaysAsync(db, target.OrgCompId, ct))
            .Where(d => d.OrgCompId is null || d.OrgCompId == target.OrgCompId)
            .ToList();
        return days.Count == 0
            ? new(id, [], "", $"дней с compID {target.OrgCompId} в базе нет — сверять не с чем")
            : new(id, days.Select(d => d.Id).ToList(), days.Count == 1 ? days[0].Date : "", null);
    }

    /// <summary>Кого ищем: личные строки без игрока loglig у пловцов без подтверждённого loglig-id.</summary>
    private async Task<List<LogligPageWanted>> WantedAsync(List<int> dayIds, CancellationToken ct)
    {
        var verified = SwimmerClubRefreshService.VerifiedLogligIds(db.Swimmers).Select(s => s.Id);
        return await db.Results.AsNoTracking()
            .Where(r => dayIds.Contains(r.CompetitionId) && r.RelayId == null && r.LogligPlayerId == null
                        && !verified.Contains(r.SwimmerId))
            .Select(r => new LogligPageWanted(r.Style!.Name, r.Distance, r.Gender))
            .ToListAsync(ct);
    }
}
