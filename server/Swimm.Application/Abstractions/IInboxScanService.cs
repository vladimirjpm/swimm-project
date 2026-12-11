namespace Swimm.Application.Abstractions;

/// <summary>Итог обхода папки. <c>Lines</c> — построчный отчёт для CLI и лога.</summary>
public sealed record InboxScanReport(
    bool Configured, int Listed, int New, int Duplicates, int Failed, int Deferred, IReadOnlyList<string> Lines);

/// <summary>
/// Обход папки Azure (docs/plans/azure-inbox-plan.md §9, И1): прочитать список, записать журнал
/// <c>Sys_InboxFiles</c> — что лежит, что новое, что дубль. Файлы никуда не импортируются.
/// </summary>
public interface IInboxScanService
{
    /// <param name="dryRun">Читает и считает, но в журнал не пишет.</param>
    Task<InboxScanReport> ScanAsync(bool dryRun, CancellationToken ct);
}
