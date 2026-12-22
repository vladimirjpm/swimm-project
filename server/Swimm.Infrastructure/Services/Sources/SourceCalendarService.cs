using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Sources;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.Sources;

/// <summary>
/// Задача <c>source-calendar</c> (решение Влада 22.12.2026, выделена из <c>source-docs</c>): один запрос календаря
/// источника → будущие старты по <c>SourceDocsCalendarFilter</c> и переносы дат в <c>Sys_SourceCompetitions</c>.
/// Документы этих стартов качает <see cref="SourceDocsService"/>; склад здесь не нужен.
/// Календарь не прочитался или пуст (вёрстка) — исключение: прогон неудачный, повтор через час, а документы
/// идут дальше по прошлому списку.
/// </summary>
public sealed class SourceCalendarService(
    SwimmDbContext db, ISourceArchiveClient client, ISettingsService settings, TimeProvider time, SourceRequestGate gate)
    : ISourceCalendarService
{
    public async Task<SourceCalendarReport> RunAsync(bool dryRun, CancellationToken ct)
    {
        var source = client.SourceKey;
        var filter = settings.GetValue(SourceDocRules.CalendarFilterKey, SourceDocRules.DefaultCalendarFilter);

        var listed = await gate.RunAsync(SourceDocsService.EventDocsGap(settings), () => client.ListCalendarAsync(ct), ct);
        if (listed.Count == 0)
            throw new InvalidOperationException($"Источник {source}: в календаре 0 стартов — похоже, вёрстка страницы поменялась.");

        // Время и журнал — после ожидания очереди: оно бывает в минуты, пока соседняя задача качает файл.
        var now = time.GetUtcNow().UtcDateTime;
        var known = await db.SourceCompetitions.Include(c => c.Documents)
            .Where(c => c.SourceKey == source).ToDictionaryAsync(c => c.ExternalKey, StringComparer.Ordinal, ct);

        var lines = new List<string>();
        int matched = 0, added = 0, moved = 0;
        foreach (var entry in listed.Where(e => SourceDocRules.IsCalendarEntryWanted(e, filter, now)))
        {
            if (!known.TryGetValue(entry.ExternalKey, out var competition))
            {
                competition = new SourceCompetition { SourceKey = source, ExternalKey = entry.ExternalKey, FirstSeenAt = now };
                if (!dryRun) db.SourceCompetitions.Add(competition);
                known.Add(entry.ExternalKey, competition);
                added++;
                lines.Add($"новый старт в календаре: {entry.Title}, {entry.DateLabel}");
            }
            // Старт уже в архиве — его карточку ведёт source-docs.
            else if (SourceDocRules.IsFromArchive(competition.Documents.Select(d => d.Kind)))
            {
                continue;
            }
            else if (competition.DateStart != entry.DateStart)
            {
                moved++;
                lines.Add($"старт перенесён: {entry.Title} — было {competition.DateLabel}, стало {entry.DateLabel}");
            }
            matched++;
            SourceDocsService.ApplyCard(competition, entry, client.Country, now);
        }
        if (!dryRun) await db.SaveChangesAsync(ct);
        return new SourceCalendarReport(source, listed.Count, matched, added, moved, lines);
    }
}
