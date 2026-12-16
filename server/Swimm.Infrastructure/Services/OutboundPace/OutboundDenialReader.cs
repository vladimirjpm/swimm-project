using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.OutboundPace;

/// <summary>
/// Читает из ответа 429 то, по чему видно, кто отказал (<see cref="OutboundDenialRules"/>): заголовки Cloudflare и
/// начало страницы. Тело буферизуется — вызывающий потом читает его как обычно. Сбой чтения не мешает: без тела разбор
/// идёт только по заголовкам.
/// </summary>
public static class OutboundDenialReader
{
    public static async Task<OutboundDenial> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? head = null;
        try
        {
            await response.Content.LoadIntoBufferAsync(ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            head = body.Length > OutboundDenialRules.BodyHeadChars ? body[..OutboundDenialRules.BodyHeadChars] : body;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // Тело не прочиталось (оборвалось, слишком большое) — разбор по заголовкам.
        }

        return OutboundDenialRules.Describe(name => Header(response, name), head);
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values)
            ? string.Join(", ", values)
            : null;
}
