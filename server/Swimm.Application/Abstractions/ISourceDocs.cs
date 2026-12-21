using Swimm.Application.Sources;

namespace Swimm.Application.Abstractions;

/// <summary>Скачанный файл источника: содержимое и <c>Last-Modified</c> (UTC), если источник его прислал.</summary>
public sealed record SourceFile(byte[] Content, DateTime? LastModifiedUtc);

/// <summary>
/// Порт внешнего источника с умением «архив документов» (docs/plans/data-sources-plan.md §1.2):
/// список соревнований со ссылками и скачивание одного файла. Реализация знает сайт, задача — нет.
/// </summary>
public interface ISourceArchiveClient
{
    /// <summary>Ключ источника (<see cref="SourceKeys"/>).</summary>
    string SourceKey { get; }

    /// <summary>ISO alpha-3 страны источника.</summary>
    string Country { get; }

    /// <summary>Все соревнования архива — одним списком.</summary>
    Task<IReadOnlyList<SourceArchiveEntry>> ListAsync(CancellationToken ct);

    /// <summary>
    /// Есть ли файл по адресу, без скачивания: true — отдаётся, false — источник ответил «нет такого».
    /// Любой другой ответ или сбой сети — исключение с причиной (проверка не состоялась).
    /// </summary>
    Task<bool> ExistsAsync(string url, CancellationToken ct);

    /// <summary>Скачать файл; больше <paramref name="maxBytes"/> или не 2xx — исключение с причиной.</summary>
    Task<SourceFile> DownloadAsync(string url, long maxBytes, CancellationToken ct);
}

/// <summary>
/// Порт склада документов источников — та же папка Azure, что у входящих (контейнер <c>inbox</c>),
/// но С ЗАПИСЬЮ: порт входящих <see cref="IInboxBlobStore"/> только читает.
/// </summary>
public interface ISourceDocumentStore
{
    /// <summary>Склад задан (адрес хранилища или локальная папка); false — задача не качает.</summary>
    bool IsConfigured { get; }

    /// <summary>Куда пишет — одной строкой для итога и лога.</summary>
    string Describe { get; }

    /// <summary>Положить файл по пути (перезаписывает). Нет права записи — исключение с причиной.</summary>
    Task SaveAsync(string path, byte[] content, string contentType, CancellationToken ct);
}

/// <summary>
/// Задача <c>source-docs</c>: прочитать список источника в <c>Sys_SourceCompetitions</c> /
/// <c>Sys_SourceDocuments</c> и скачать ждущие документы в папку Azure по правилам <see cref="SourceDocRules"/>.
/// </summary>
public interface ISourceDocsService
{
    /// <param name="dryRun">Только список и «что скачала бы»: в базу и в папку не пишем, файлы не качаем.</param>
    Task<SourceDocsReport> RunAsync(bool dryRun, CancellationToken ct);
}

/// <summary>
/// Карточка «Документы источников» дашборда /Admin: счёт итоговых протоколов по статусам, последний
/// прогон задачи <c>source-docs</c>, последние неудачи и скачанные. Только чтение, в сеть не ходит.
/// </summary>
public interface ISourceDocsCardService
{
    Task<SourceDocsCard> GetAsync(CancellationToken ct = default);
}
