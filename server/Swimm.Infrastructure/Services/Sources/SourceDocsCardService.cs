using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Application.Sources;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.Sources;

/// <summary>
/// <see cref="ISourceDocsCardService"/>: читает <c>Sys_SourceCompetitions</c> / <c>Sys_SourceDocuments</c> и
/// последнюю строку журнала задачи <c>source-docs</c>; счёт и цвет — <see cref="SourceDocsCardRules"/>.
/// Строк мало (десятки соревнований, по протоколу на каждое), поэтому счёт идёт в памяти.
/// </summary>
public sealed class SourceDocsCardService(
    SwimmDbContext db, ISourceDocumentStore store, ISettingsService settings) : ISourceDocsCardService
{
    public async Task<SourceDocsCard> GetAsync(CancellationToken ct = default)
    {
        var enabled = settings.GetValue(JobNames.SourceDocsEnabledKey, false);
        var filter = settings.GetValue(SourceDocRules.FilterKey, SourceDocRules.DefaultFilter);

        // Будущий старт из календаря результатов ещё не имеет — в счёт протоколов и Lenex не входит.
        var withResults = db.SourceCompetitions.AsNoTracking().Where(c => c.Documents.Any(d =>
            d.Kind == SourceDocKinds.FinalProtocol || d.Kind == SourceDocKinds.OnlineResults || d.Kind == SourceDocKinds.Lenex));
        var competitions = await withResults
            .Select(c => c.SourceKey).ToListAsync(ct);
        var lenex = SourceDocsCardRules.CountLenex(
            await withResults.Select(c => c.LenexStatus).ToListAsync(ct));
        var docs = await db.SourceDocuments.AsNoTracking()
            .Where(d => d.Kind == SourceDocKinds.FinalProtocol)
            .Select(d => new { d.SourceCompetition.SourceKey, d.Status, d.Size })
            .ToListAsync(ct);

        var sources = competitions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(key => new SourceDocsCardSource(key, SourceDocsCardRules.Count(
                competitions.Count(c => c == key),
                docs.Where(d => d.SourceKey == key).Select(d => (d.Status, d.Size)))))
            .ToList();
        var totals = SourceDocsCardRules.Count(competitions.Count, docs.Select(d => (d.Status, d.Size)));

        var failed = await db.SourceDocuments.AsNoTracking()
            .Where(d => d.Kind == SourceDocKinds.FinalProtocol && d.Status == SourceDocStatuses.Failed)
            .OrderByDescending(d => d.LastAttemptAt)
            .Take(SourceDocsCardRules.FailedShown)
            .Select(d => new SourceDocsCardFailed(
                d.SourceCompetition.SourceKey, d.SourceCompetition.Title, d.Url, d.Error, d.Attempts, d.LastAttemptAt))
            .ToListAsync(ct);
        var downloaded = await db.SourceDocuments.AsNoTracking()
            .Where(d => d.Kind == SourceDocKinds.FinalProtocol && d.Status == SourceDocStatuses.Downloaded)
            .OrderByDescending(d => d.DownloadedAt)
            .Take(SourceDocsCardRules.DownloadedShown)
            .Select(d => new SourceDocsCardDownloaded(
                d.SourceCompetition.SourceKey, d.SourceCompetition.Title, d.BlobPath, d.Size, d.DownloadedAt))
            .ToListAsync(ct);

        var lastRun = await db.JobRunLog.AsNoTracking()
            .Where(r => r.Name == JobNames.SourceDocs)
            .OrderByDescending(r => r.StartedAt)
            .Select(r => new SourceDocsCardRun(r.StartedAt, r.FinishedAt, r.Success, r.Trigger, r.Summary, r.Error, r.RunBy))
            .FirstOrDefaultAsync(ct);

        var reasons = SourceDocsCardRules.Reasons(enabled, store.IsConfigured, store.Describe, totals, lastRun);
        return new SourceDocsCard(
            enabled, store.IsConfigured, store.Describe, filter,
            SourceDocsCardRules.Tone(enabled, totals, reasons), reasons,
            totals, sources, lastRun, failed, downloaded, lenex);
    }
}
