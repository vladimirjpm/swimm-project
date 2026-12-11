namespace Swimm.Application.Abstractions;

/// <summary>Один файл в папке Azure (контейнер inbox).</summary>
public sealed record InboxBlob(string Path, string ETag, long Size, DateTime LastModifiedUtc);

/// <summary>
/// Порт хранилища папки Azure (docs/plans/azure-inbox-plan.md §1). ТОЛЬКО чтение: записей, меток
/// и удалений в порту нет — истина в журнале <c>Sys_InboxFiles</c>, Blob — склад.
/// </summary>
public interface IInboxBlobStore
{
    /// <summary>Адрес хранилища задан; false — в сеть не ходим.</summary>
    bool IsConfigured { get; }

    /// <summary>Файлы с путями, начинающимися на <paramref name="prefix"/> (например <c>ISR/</c>).</summary>
    Task<IReadOnlyList<InboxBlob>> ListAsync(string prefix, CancellationToken ct);

    /// <summary>Поток содержимого файла.</summary>
    Task<Stream> OpenReadAsync(string path, CancellationToken ct);
}
