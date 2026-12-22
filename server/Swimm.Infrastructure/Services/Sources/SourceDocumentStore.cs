using Azure.Core;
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
/// <item>иначе <c>SourceDocs:BlobAccountUrl</c> (свой ключ задачи: общий с входящими <c>Inbox:BlobAccountUrl</c>
///   включил бы в ProdAdmin и их обход) — тот же контейнер <c>inbox</c>, что у входящих
///   (docs/plans/azure-inbox-plan.md §1). Вход: на проде (<c>SourceDocs:ManagedIdentity</c> = true) — управляемая
///   идентичность приложения, на машине Влада — его <c>az login</c> (<see cref="AzureCliCredential"/>).
///   <see cref="DefaultAzureCredential"/> здесь не годится —
///   вне Azure он падает на поиске управляемой идентичности и до <c>az login</c> не доходит (первый прогон
///   20.12.2026: все файлы <c>failed</c>). ⚠ Обоим нужна роль <b>Storage Blob Data Contributor</b>: Owner хранилища
///   писать блобы не даёт, с Reader запись ответит 403.</item>
/// </list>
/// Ни того, ни другого — <see cref="IsConfigured"/> = false, задача не качает.
/// </summary>
public sealed class SourceDocumentStore : ISourceDocumentStore
{
    public const string LocalFolderKey = "SourceDocs:LocalFolder";

    /// <summary>Адрес хранилища для задачи — СВОЙ ключ, не <c>Inbox:BlobAccountUrl</c> (решение Влада 20.12.2026).</summary>
    public const string BlobAccountUrlKey = "SourceDocs:BlobAccountUrl";

    /// <summary>Контейнер; пусто — <c>inbox</c>.</summary>
    public const string ContainerKey = "SourceDocs:Container";

    /// <summary>true — входить управляемой идентичностью приложения (прод), иначе — <c>az login</c>.</summary>
    public const string ManagedIdentityKey = "SourceDocs:ManagedIdentity";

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

        var accountUrl = (configuration[BlobAccountUrlKey] ?? "").Trim().TrimEnd('/');
        var containerName = configuration[ContainerKey];
        if (string.IsNullOrWhiteSpace(containerName)) containerName = "inbox";
        if (accountUrl.Length == 0)
        {
            Describe = $"не задан ({LocalFolderKey} и {BlobAccountUrlKey} пусты)";
            return;
        }

        Describe = $"{accountUrl}/{containerName}";
        _container = new Lazy<BlobContainerClient>(() =>
            new BlobContainerClient(new Uri($"{accountUrl}/{containerName}"), Credential(configuration)));
    }

    internal static TokenCredential Credential(IConfiguration configuration) =>
        configuration.GetValue(ManagedIdentityKey, false)
            ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
            : new AzureCliCredential(new AzureCliCredentialOptions { ProcessTimeout = TimeSpan.FromSeconds(30) });

    public bool IsConfigured => _localFolder is not null || _container is not null;

    public string Describe { get; }

    public async Task<bool> ExistsAsync(string path, CancellationToken ct)
    {
        if (_localFolder is not null) return File.Exists(LocalPath(path));
        if (_container is null) throw new InvalidOperationException($"Склад документов {Describe}.");
        return (await _container.Value.GetBlobClient(path).ExistsAsync(ct)).Value;
    }

    public async Task<byte[]> ReadAsync(string path, CancellationToken ct)
    {
        if (_localFolder is not null) return await File.ReadAllBytesAsync(LocalPath(path), ct);
        if (_container is null) throw new InvalidOperationException($"Склад документов {Describe}.");
        var response = await _container.Value.GetBlobClient(path).DownloadContentAsync(ct);
        return response.Value.Content.ToArray();
    }

    /// <summary>Путь строит SourceDocRules.BlobPath из безопасных сегментов; проверка — на случай будущих источников.</summary>
    private string LocalPath(string path)
    {
        var full = Path.GetFullPath(Path.Combine(_localFolder!, path));
        if (!full.StartsWith(_localFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("путь выходит за папку склада");
        return full;
    }

    public async Task SaveAsync(string path, byte[] content, string contentType, CancellationToken ct)
    {
        if (_localFolder is not null)
        {
            var full = LocalPath(path);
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
