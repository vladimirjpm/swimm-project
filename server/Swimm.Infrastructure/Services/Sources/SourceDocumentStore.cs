using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Swimm.Application.Abstractions;

namespace Swimm.Infrastructure.Services.Sources;

/// <summary>
/// Склад документов внешних источников. Два режима, выбирает конфиг:
/// <list type="bullet">
/// <item><c>SourceDocs:LocalFolder</c> задан — пишем в папку на диске (разработка и пробные прогоны,
///   Azure не нужен);</item>
/// <item>иначе <c>Inbox:BlobAccountUrl</c> — тот же контейнер <c>inbox</c>, что у входящих
///   (docs/plans/azure-inbox-plan.md §1), доступ <see cref="DefaultAzureCredential"/>. ⚠ Нужна роль
///   <b>Storage Blob Data Contributor</b>: входящим хватало Reader, и с ним запись ответит 403.</item>
/// </list>
/// Ни того, ни другого — <see cref="IsConfigured"/> = false, задача не качает.
/// </summary>
public sealed class SourceDocumentStore : ISourceDocumentStore
{
    public const string LocalFolderKey = "SourceDocs:LocalFolder";

    private readonly string? _localFolder;
    private readonly Lazy<BlobContainerClient>? _container;

    public SourceDocumentStore(IConfiguration configuration)
    {
        var local = (configuration[LocalFolderKey] ?? "").Trim();
        if (local.Length > 0)
        {
            _localFolder = Path.GetFullPath(local);
            Describe = $"папка {_localFolder}";
            return;
        }

        var accountUrl = (configuration["Inbox:BlobAccountUrl"] ?? "").Trim().TrimEnd('/');
        var containerName = configuration["Inbox:Container"];
        if (string.IsNullOrWhiteSpace(containerName)) containerName = "inbox";
        if (accountUrl.Length == 0)
        {
            Describe = $"не задан ({LocalFolderKey} и Inbox:BlobAccountUrl пусты)";
            return;
        }

        Describe = $"{accountUrl}/{containerName}";
        _container = new Lazy<BlobContainerClient>(() =>
            new BlobContainerClient(new Uri($"{accountUrl}/{containerName}"), new DefaultAzureCredential()));
    }

    public bool IsConfigured => _localFolder is not null || _container is not null;

    public string Describe { get; }

    public async Task SaveAsync(string path, byte[] content, string contentType, CancellationToken ct)
    {
        if (_localFolder is not null)
        {
            var full = Path.GetFullPath(Path.Combine(_localFolder, path));
            // Путь строит SourceDocRules.BlobPath из безопасных сегментов; проверка — на случай будущих источников.
            if (!full.StartsWith(_localFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("путь выходит за папку склада");
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            await File.WriteAllBytesAsync(full, content, ct);
            return;
        }

        if (_container is null) throw new InvalidOperationException($"Склад документов {Describe}.");
        await _container.Value.GetBlobClient(path).UploadAsync(
            new BinaryData(content),
            new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = contentType } },
            ct);
    }
}
