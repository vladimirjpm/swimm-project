using Microsoft.EntityFrameworkCore;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>
/// Элементы очереди для шагов ночи. Сервисы, которые шаг зовёт (игроки по строкам, пол), чистят трекер общего контекста —
/// поэтому элементы читаются без отслеживания, а итог ночи пишется перечитанной строкой (<see cref="RecordAsync"/>).
/// </summary>
internal static class LogligNightItems
{
    /// <summary>Живые элементы вида, старые первыми.</summary>
    public static Task<List<LogligNightItem>> LiveAsync(SwimmDbContext db, string kind, CancellationToken ct) =>
        db.LogligNightQueue.AsNoTracking()
            .Where(i => i.Kind == kind && (i.State == LogligNightQueueRules.Pending || i.State == LogligNightQueueRules.Partial))
            .OrderBy(i => i.QueuedAt).ThenBy(i => i.Id)
            .ToListAsync(ct);

    /// <summary>Записать итог ночи элемента (<see cref="LogligNightQueueRules.After"/>).</summary>
    public static async Task RecordAsync(SwimmDbContext db, int id, LogligNightOutcome outcome, CancellationToken ct)
    {
        var item = await db.LogligNightQueue.SingleOrDefaultAsync(i => i.Id == id, ct);
        if (item is null) return;   // удалили, пока шли (кнопка / параллельный прогон)
        LogligNightQueueRules.After(item, outcome, DateTime.UtcNow);
        await db.SaveChangesAsync(ct);
    }

    public static LogligRowsNightTarget Target(LogligNightItem item) => new(item.OrgCompId, item.DayId, item.LogligId);
}
