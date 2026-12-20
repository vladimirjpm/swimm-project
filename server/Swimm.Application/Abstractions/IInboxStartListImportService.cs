namespace Swimm.Application.Abstractions;

/// <summary>
/// Сигнал «в папке появился стартовый лист» (И2, docs/plans/azure-inbox-plan.md §9): отчёт друга
/// <c>found</c> по <c>comp…SL_ALL</c> или запрос статуса, увидевший незанесённую версию файла, будят
/// фоновую службу занесения. Синглтон процесса; несколько сигналов подряд сливаются в один.
/// </summary>
public interface IInboxImportSignal
{
    void Notify();

    /// <summary>Ждать сигнала; возвращается, когда он пришёл.</summary>
    Task WaitAsync(CancellationToken ct);
}

/// <summary>Итог прохода занесения. <c>Lines</c> — построчно для лога.</summary>
public sealed record InboxStartListImportReport(
    bool Configured, int Imported, int Failed, int Deferred, IReadOnlyList<string> Lines);

/// <summary>
/// Занесение стартового листа из папки Azure (И2): <c>start-list.pdf</c> папки соревнования, которое ещё не
/// закончилось, → разбор → <see cref="IStartListPullService.ImportSheetPdfAsync"/> (тот же путь, что кнопка
/// «Из PDF»). К loglig не ходит. Занесённая версия файла (путь + ETag) помнится в журнале
/// <c>Sys_InboxFiles</c> и второй раз не трогается; новая версия заносится заново.
/// </summary>
public interface IInboxStartListImportService
{
    Task<InboxStartListImportReport> RunAsync(DateOnly today, CancellationToken ct);

    /// <summary>Последние разобранные версии (свежие первыми) — карточка службы на /Admin/Jobs.</summary>
    Task<IReadOnlyList<InboxStartListImportRow>> RecentAsync(int take, CancellationToken ct);
}

/// <summary>Строка журнала занесения: что за файл, когда увиден, <c>done</c> / <c>failed</c> и итог словами.</summary>
public sealed record InboxStartListImportRow(string Path, int? OrgCompId, DateTime SeenAt, string Status, string? Note);
