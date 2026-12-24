using Swimm.Application.Constants;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <inheritdoc cref="ICompetitionRecalculationService"/>
public class CompetitionRecalculationService : ICompetitionRecalculationService
{
    private readonly SwimmDbContext _db;
    private readonly IClubStandingService _clubStandings;

    public CompetitionRecalculationService(SwimmDbContext db, IClubStandingService clubStandings)
    {
        _db = db;
        _clubStandings = clubStandings;
    }

    public async Task<int> RecalculateCompetitionAsync(int competitionId, CancellationToken ct = default)
    {
        // Клубный зачёт материализован и обязан пересчитываться вместе с объединёнными местами:
        // он от них зависит (Combine All Results меняет место, по которому идут очки).
        // Порядок важен — сначала места, потом зачёт; вызов ниже, после ApplyCombined/Clear.
        var comp = await _db.Competitions.AsNoTracking()
            .Where(c => c.Id == competitionId)
            .Select(c => new { c.Id, c.EventId, c.ShowCombineAllResults })
            .FirstOrDefaultAsync(ct);
        if (comp is null) return 0;

        // Область — всё событие: объединённый зачёт считается по всем дням.
        var competitionIds = comp.EventId is int eventId
            ? await _db.Competitions.AsNoTracking()
                .Where(c => c.EventId == eventId).Select(c => c.Id).ToListAsync(ct)
            : [comp.Id];

        // Флаг может стоять не у всех дней события — считаем, если он есть хоть у одного,
        // иначе после его включения у одного дня тоггл показал бы наполовину пустую таблицу.
        var anyCombined = await _db.Competitions.AsNoTracking()
            .AnyAsync(c => competitionIds.Contains(c.Id) && c.ShowCombineAllResults, ct);

        var updated = anyCombined
            ? await ApplyCombinedAsync(competitionIds, ct)
            : await ClearCombinedAsync(competitionIds, ct);

        // Пара-очки (Р67) — до зачёта не нужны (он по местам), но пересчёт один на все
        // производные величины: импорт, правка результата, переимпорт.
        updated += await ApplyParaPointsAsync(competitionIds, ct);

        // Старт без очков в протоколе — правило «по медалям»; зачёт ниже считается уже по нему.
        await MedalRuleAssignment.ApplyAsync(_db, competitionIds, ct);

        await _clubStandings.RebuildForCompetitionAsync(comp.Id, ct);
        return updated;
    }

    public async Task<int> RecalculateAllCombinedAsync(CancellationToken ct = default)
    {
        // Группируем по событию (однодневные — сами себе событие), чтобы не считать дважды.
        var scopes = await _db.Competitions.AsNoTracking()
            .Where(c => c.ShowCombineAllResults)
            .Select(c => new { c.Id, c.EventId })
            .ToListAsync(ct);

        var total = 0;
        foreach (var group in scopes.GroupBy(c => c.EventId ?? -c.Id))
        {
            var ids = group.Key < 0
                ? group.Select(c => c.Id).ToList()
                : await _db.Competitions.AsNoTracking()
                    .Where(c => c.EventId == group.Key).Select(c => c.Id).ToListAsync(ct);

            total += await ApplyCombinedAsync(ids, ct);
        }

        return total;
    }

    public async Task<int> RecalculateAllParaPointsAsync(CancellationToken ct = default)
    {
        // По дню за раз: эталон детектора — дисциплина одного дня, а вся таблица в память не лезет.
        var ids = await _db.Competitions.AsNoTracking().Select(c => c.Id).OrderBy(id => id).ToListAsync(ct);
        var total = 0;
        foreach (var id in ids)
            total += await ApplyParaPointsAsync([id], ct);
        return total;
    }

    /// <summary>
    /// Флаг <see cref="ResultRecord.IsParaPoints"/> — производный: выставляется ровно по
    /// <see cref="ParaPointsDetector"/> (и снимается, если данные поменялись). Пишутся только
    /// изменившиеся строки — через трекер, чтобы кэш сбросил перехватчик сохранения (К4).
    /// </summary>
    private async Task<int> ApplyParaPointsAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct)
    {
        var rows = await _db.Results.AsNoTracking()
            .Where(r => competitionIds.Contains(r.CompetitionId))
            .Select(r => new
            {
                Row = new ParaPointsDetector.Row(
                    r.Id, r.CompetitionId, r.SwimmerId, r.StyleId, r.Distance, r.Gender, r.EventCategory,
                    r.InternationalPoints, r.TimeMillisecond, r.TimeFail, r.RelayId != null),
                r.IsParaPoints,
            })
            .ToListAsync(ct);
        if (rows.Count == 0) return 0;

        var para = ParaPointsDetector.Detect(rows.Select(x => x.Row).ToList());
        var changedIds = rows.Where(x => x.IsParaPoints != para.Contains(x.Row.ResultId))
            .Select(x => x.Row.ResultId).ToList();
        if (changedIds.Count == 0) return 0;

        var changed = await _db.Results.Where(r => changedIds.Contains(r.Id)).ToListAsync(ct);

        foreach (var entity in changed) entity.IsParaPoints = !entity.IsParaPoints;
        await _db.SaveChangesAsync(ct);
        return changed.Count;
    }

    private async Task<int> ApplyCombinedAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct)
    {
        var rows = await _db.Results.AsNoTracking()
            .Where(r => competitionIds.Contains(r.CompetitionId))
            .Select(r => new
            {
                r.Id,
                r.SwimmerId,
                r.StyleId,
                r.Distance,
                r.Gender,
                r.EventStyleAge,
                r.EventCategory,
                PoolType = (r.Competition.WaterKind == WaterKinds.OpenWater ? WaterKinds.OpenWater : r.Competition.PoolType),
                r.TimeMillisecond,
                r.TimeFail
            })
            .ToListAsync(ct);

        if (rows.Count == 0) return 0;

        var assignments = CombinedPlaceCalculator.Calculate(rows
            .Select(r => new CombinedPlaceCalculator.Row(
                r.Id,
                r.SwimmerId,
                CombinedPlaceCalculator.EventKeyOf(r.StyleId, r.Distance, r.PoolType, r.Gender, r.EventCategory, r.EventStyleAge),
                r.TimeMillisecond,
                r.TimeFail))
            .ToList());

        // Пишем батчами по id: строк на событие — тысячи, не миллионы.
        var byId = assignments.ToDictionary(a => a.ResultId);
        var tracked = await _db.Results
            .Where(r => competitionIds.Contains(r.CompetitionId))
            .ToListAsync(ct);

        foreach (var entity in tracked)
        {
            if (!byId.TryGetValue(entity.Id, out var a)) continue;
            entity.CombinedPlace = a.CombinedPlace;
            entity.IsBestResult = a.IsBestResult;
            entity.BestTimeMs = a.BestTimeMs;
        }

        await _db.SaveChangesAsync(ct);
        return tracked.Count;
    }

    /// <summary>Флаг сняли — стираем материализованные значения, чтобы не показывать устаревшее.</summary>
    private async Task<int> ClearCombinedAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct)
    {
        var cleared = await _db.Results
            .Where(r => competitionIds.Contains(r.CompetitionId) && r.CombinedPlace != null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.CombinedPlace, (int?)null)
                .SetProperty(r => r.IsBestResult, (bool?)null)
                .SetProperty(r => r.BestTimeMs, (int?)null), ct);

        // Массовая запись мимо трекера — перехватчик сохранения её не видит, сбрасываем явно (К4).
        // Стирать было нечего — нечего и сбрасывать: пересчёт зовут на каждую правку правила очков,
        // и пустой сброс Results ронял бы все витрины из результатов. Колонки служебные (К4б.6):
        // падают только записи, которые показывают места, а не все витрины из результатов.
        if (cleared > 0)
            await _db.InvalidateColumnsCacheAsync<ResultRecord>(
                nameof(ResultRecord.CombinedPlace), nameof(ResultRecord.IsBestResult), nameof(ResultRecord.BestTimeMs));
        return cleared;
    }
}
