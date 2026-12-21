using System.Net;
using Swimm.Application.Abstractions;
using Swimm.Application.Sources;

namespace Swimm.Infrastructure.Services.Sources;

/// <summary>
/// Клиент архива swim4you.ru (источник <c>swim4you</c>): один GET страницы архива и скачивание файлов.
/// Файлы лежат не на самом сайте, а в его хранилище (<c>storage.yandexcloud.net/s4y-v3/…</c>), поэтому
/// адреса скачивания — закрытым списком хостов: ссылка со страницы — чужие данные, по ней не ходим куда попало.
/// Темп (пауза между запросами) держит задача, не клиент.
/// </summary>
public sealed class Swim4YouArchiveClient : ISourceArchiveClient
{
    public const string HttpClientName = "swim4you";

    private static readonly string[] DownloadHosts = ["swim4you.ru", "storage.yandexcloud.net"];

    private readonly IHttpClientFactory _httpFactory;

    public Swim4YouArchiveClient(IHttpClientFactory httpFactory) => _httpFactory = httpFactory;

    public string SourceKey => SourceKeys.Swim4You;

    public string Country => Swim4YouArchiveParser.Country;

    public async Task<IReadOnlyList<SourceArchiveEntry>> ListAsync(CancellationToken ct)
    {
        var http = _httpFactory.CreateClient(HttpClientName);
        using var response = await http.GetAsync(Swim4YouArchiveParser.ArchiveUrl, ct);
        response.EnsureSuccessStatusCode();
        return Swim4YouArchiveParser.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public async Task<IReadOnlyList<SourceArchiveEntry>> ListCalendarAsync(CancellationToken ct)
    {
        var http = _httpFactory.CreateClient(HttpClientName);
        using var response = await http.GetAsync(Swim4YouCalendarParser.CalendarUrl, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        return Swim4YouCalendarParser.Parse(await response.Content.ReadAsStringAsync(ct));
    }

    public async Task<IReadOnlyList<SourceArchiveDocument>> ListEventDocumentsAsync(string eventUrl, CancellationToken ct)
    {
        // Страница события — только на самом сайте источника.
        if (!Uri.TryCreate(eventUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.Equals(uri.Host, "swim4you.ru", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("адрес страницы события не с сайта источника");
        var http = _httpFactory.CreateClient(HttpClientName);
        using var response = await http.GetAsync(uri, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        return Swim4YouEventPageParser.Parse(await response.Content.ReadAsStringAsync(ct))
            .Where(d => IsAllowedDownloadUrl(d.Url)).ToList();
    }

    public async Task<bool> ExistsAsync(string url, CancellationToken ct)
    {
        if (!IsAllowedDownloadUrl(url))
            throw new InvalidOperationException("адрес файла не из списка хостов источника");

        var http = _httpFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Head, url);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return false;
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        // Страница-заглушка с кодом 200 — не файл.
        return response.Content.Headers.ContentType?.MediaType is not "text/html";
    }

    public async Task<SourceFile> DownloadAsync(string url, long maxBytes, CancellationToken ct)
    {
        if (!IsAllowedDownloadUrl(url))
            throw new InvalidOperationException("адрес файла не из списка хостов источника");

        var http = _httpFactory.CreateClient(HttpClientName);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        if (response.Content.Headers.ContentLength is { } length && length > maxBytes)
            throw new InvalidOperationException($"файл {length} байт больше потолка {maxBytes}");

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new InvalidOperationException($"файл больше потолка {maxBytes} байт");
            buffer.Write(chunk, 0, read);
        }
        return new SourceFile(buffer.ToArray(), response.Content.Headers.LastModified?.UtcDateTime);
    }

    /// <summary>Только https и только хосты источника (сам сайт и его хранилище).</summary>
    public static bool IsAllowedDownloadUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
        && DownloadHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);
}
