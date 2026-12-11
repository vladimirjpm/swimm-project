using Azure.Identity;
using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Swimm.Application.Abstractions;

namespace Swimm.Infrastructure.Services.Inbox;

/// <summary>
/// Папка Azure (docs/plans/azure-inbox-plan.md §1): контейнер <c>inbox</c> в хранилище <c>swimhubinbox</c>.
/// Доступ — управляемой идентичностью веб-приложения (<see cref="DefaultAzureCredential"/>), роль
/// Storage Blob Data Reader; ключей и SAS в конфиге нет, только адрес. Только чтение.
/// Адрес пуст (<c>Inbox:BlobAccountUrl</c>) — <see cref="IsConfigured"/> = false, в сеть не ходим.
/// </summary>
public sealed class AzureInboxBlobStore : IInboxBlobStore
{
    private readonly Lazy<BlobContainerClient>? _container;

    public AzureInboxBlobStore(IConfiguration configuration)
    {
        var accountUrl = (configuration["Inbox:BlobAccountUrl"] ?? "").Trim().TrimEnd('/');
        var containerName = configuration["Inbox:Container"];
        if (string.IsNullOrWhiteSpace(containerName)) containerName = "inbox";
        if (accountUrl.Length == 0) return;

        _container = new Lazy<BlobContainerClient>(() =>
            new BlobContainerClient(new Uri($"{accountUrl}/{containerName}"), new DefaultAzureCredential()));
    }

    public bool IsConfigured => _container is not null;

    public async Task<IReadOnlyList<InboxBlob>> ListAsync(string prefix, CancellationToken ct)
    {
        if (_container is null) return [];
        var result = new List<InboxBlob>();
        await foreach (var item in _container.Value.GetBlobsAsync(prefix: prefix, cancellationToken: ct))
        {
            result.Add(new InboxBlob(
                item.Name,
                item.Properties.ETag?.ToString() ?? "",
                item.Properties.ContentLength ?? 0,
                (item.Properties.LastModified ?? DateTimeOffset.UnixEpoch).UtcDateTime));
        }
        return result;
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken ct)
    {
        if (_container is null) throw new InvalidOperationException("Папка Azure не настроена (Inbox:BlobAccountUrl пуст).");
        return await _container.Value.GetBlobClient(path).OpenReadAsync(cancellationToken: ct);
    }
}
