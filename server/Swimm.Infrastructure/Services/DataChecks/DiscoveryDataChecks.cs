using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.DataChecks;

/// <summary>
/// «Закончилось и не затянуто» (П6, docs/plans/prod-auto-pull-plan.md §4.5): старт из «Входящих» со
/// ссылкой loglig прошёл полтора суток назад, «протокола нет» не помечено, а соревнования в базе нет.
/// Правило — <see cref="FinishedNotPulledRule"/>; «в базе» — тот же матч, что у дашборда и results-auto
/// (OrgCompId или имя+дата, <see cref="DiscoveryCompetitionMatcher"/>) плюс дубль loglig затянутой строки.
/// Причину, почему results-auto не взяла, находка несёт в подробностях.
/// </summary>
public sealed class FinishedNotPulledCheck(SwimmDbContext db, TimeProvider? time = null) : IDataCheck
{
    public string Id => FinishedNotPulledRule.CheckId;
    public string Title => "Старт закончился, а результатов в базе нет";
    public string Description =>
        "Строка «Входящих» (плавание, есть ссылка loglig, «протокола нет» не помечено) закончилась больше " +
        "полутора суток назад, а соревнования в базе нет. results-auto либо не взяла её (причина — в " +
        "подробностях и чипом в /Admin/Competitions), либо окно задачи прошло. Затянуть («Затянуть» / " +
        "/pull-to-prod), пометить «протокола нет» или «игнорировать».";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var from = now.AddDays(-(FinishedNotPulledRule.LookbackDays + 1));

        // Все строки окна, а не только «новые»: дубль loglig узнаётся по соседу, который уже в базе.
        var rows = await db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => d.DateEnd >= from && d.DateEnd <= now)
            .ToListAsync(ct);
        if (rows.Count == 0) return DataCheckOutcome.Empty;

        var matches = await new DiscoveryCompetitionMatcher(db).MatchAsync(rows, ct);
        var twinOf = DiscoveryLogligTwinRule.TwinOf(rows.Select(r => new DiscoveryLogligTwinRule.Row(
            r.Id, r.OrgCompId, r.LogligId, r.DateStart, r.DateEnd, InDb: matches.GetValueOrDefault(r.Id) is not null)));

        var found = rows
            .Where(r => FinishedNotPulledRule.Applies(new FinishedNotPulledRule.Row(
                r.Status, r.Discipline, r.LogligId, r.DateEnd,
                InDb: matches.GetValueOrDefault(r.Id) is not null || twinOf.ContainsKey(r.Id),
                EmptySource: r.EmptySourceAt is not null,
                r.MissingSince), now))
            .OrderBy(r => r.DateEnd)
            .ThenBy(r => r.Id)
            .ToList();

        return new DataCheckOutcome(found.Count, found.Take(50)
            .Select(r => new DataCheckItem(
                "DiscoveredCompetition", r.Id,
                $"«{r.Name}» (compID {r.OrgCompId}) закончилось {r.DateEnd.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} — " +
                $"{FinishedNotPulledRule.DaysSince(r.DateEnd, now)} дн. назад, в базе нет",
                Details(r),
                $"/Admin/Competitions?q={Uri.EscapeDataString(r.Name)}",
                SubjectName: r.Name))
            .ToList());
    }

    private static string Details(DiscoveredCompetition r) =>
        r.AutoPullVerdict is { } v
            ? $"results-auto: {ResultsAutoVerdicts.Label(v)}" + (r.AutoPullBlockedReason is { } why ? $" — {why}" : "")
            : "results-auto эту строку не смотрела (режим off, задача не идёт или окно уже прошло)";
}
