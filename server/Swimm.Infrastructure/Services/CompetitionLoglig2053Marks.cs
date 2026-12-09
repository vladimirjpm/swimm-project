using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Пометка «затянуто без loglig.com:2053» (09.12.2026). Импорт пишет её сам (<see cref="StampAfterImportAsync"/>):
/// :2053 закрыт — ставит, открыт — снимает (перезатягивание добрало всё). Ночной обход loglig-строк,
/// пропущенный выключателем, ставит её днями из своего окна: через 3 дня они из окна выпадут.
/// </summary>
public sealed class CompetitionLoglig2053Marks(SwimmDbContext db) : ICompetitionLoglig2053Marks
{
    public Task<int> MarkAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct = default) =>
        MarkAsync(db, competitionIds, ct);

    public async Task<IReadOnlyList<Loglig2053SkippedCompetition>> ListAsync(CancellationToken ct = default) =>
        await db.Competitions.AsNoTracking()
            .Where(c => c.Loglig2053SkippedAt != null)
            .OrderByDescending(c => c.Loglig2053SkippedAt).ThenByDescending(c => c.Id)
            .Select(c => new Loglig2053SkippedCompetition(c.Id, c.Name, c.Date, c.OrgCompId, c.Loglig2053SkippedAt!.Value))
            .ToListAsync(ct);

    internal static async Task<int> MarkAsync(SwimmDbContext db, IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return 0;
        // Обычным SaveChanges, не ExecuteUpdate: импорт держит эти карточки отслеживаемыми, а тесты — InMemory.
        var now = DateTime.UtcNow;
        var rows = await db.Competitions.Where(c => ids.Contains(c.Id) && c.Loglig2053SkippedAt == null).ToListAsync(ct);
        foreach (var c in rows) c.Loglig2053SkippedAt = now;
        if (rows.Count > 0) await db.SaveChangesAsync(ct);
        return rows.Count;
    }

    /// <summary>После импорта: :2053 закрыт — пометить затронутые соревнования, открыт — снять пометку.</summary>
    internal static async Task StampAfterImportAsync(
        SwimmDbContext db, IReadOnlyCollection<int> ids, bool loglig2053Open, CancellationToken ct = default)
    {
        if (ids.Count == 0) return;
        if (!loglig2053Open)
        {
            await MarkAsync(db, ids, ct);
            return;
        }
        var marked = await db.Competitions.Where(c => ids.Contains(c.Id) && c.Loglig2053SkippedAt != null).ToListAsync(ct);
        foreach (var c in marked) c.Loglig2053SkippedAt = null;
        if (marked.Count > 0) await db.SaveChangesAsync(ct);
    }
}
