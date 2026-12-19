using System.Collections.Concurrent;
using Swimm.Application.Abstractions;

namespace Swimm.Infrastructure.Services.Inbox;

/// <summary>
/// Чтение служебных <c>links.json</c> из хранилища. Статус читает их при каждом запросе (в них счётчики
/// попыток друга), поэтому содержимое держим по паре «путь + ETag»: файл не менялся — в хранилище не идём.
/// </summary>
internal static class InboxLinksReader
{
    private static readonly ConcurrentDictionary<string, (string ETag, string Json)> Cache = new();

    public static async Task<string> ReadAsync(IInboxBlobStore store, InboxBlob blob, CancellationToken ct)
    {
        if (Cache.TryGetValue(blob.Path, out var hit) && hit.ETag == blob.ETag) return hit.Json;
        string json;
        await using (var stream = await store.OpenReadAsync(blob.Path, ct))
        using (var reader = new StreamReader(stream))
            json = await reader.ReadToEndAsync(ct);
        Cache[blob.Path] = (blob.ETag, json);
        return json;
    }
}
