using System.Net;
using Microsoft.Extensions.Logging;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services.OutboundPace;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// Один запрос пробы темпа к <see cref="Loglig2053ProbeRules.Target"/> → <see cref="Loglig2053ProbeAttempt"/>. Общий для
/// одиночной пробы и серии (<see cref="Loglig2053ProbeService"/>). Запрос идёт под пометкой цели
/// <see cref="Loglig2053Rows.RateProbe"/> (мимо выключателей и потолка, счётчик своим видом). С <c>passBlock</c> — ещё и
/// под <see cref="Loglig2053ProbeBlockPass"/>: обработчик пропускает его мимо «закрыт до» (замер блока); без неё при
/// действующем «закрыт до» запрос не уходит — исход <see cref="Loglig2053ProbeRules.Blocked"/>.
/// </summary>
internal sealed class Loglig2053ProbeSender(
    IHttpClientFactory http, OutboundPaceGate gate, Loglig2053BlockKeeper blocks, TimeProvider time, ILogger logger)
{
    public async Task<Loglig2053ProbeAttempt> SendAsync(string userAgent, bool passBlock, CancellationToken ct)
    {
        await blocks.EnsureRestoredAsync(ct);
        if (!passBlock && gate.BlockedUntil(Loglig2053BlockKeeper.Host) is { } until)
            return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Blocked, BlockedUntilUtc: until, UserAgent: userAgent);

        try
        {
            using var purpose = Loglig2053Purpose.Begin(Loglig2053Rows.RateProbe);
            using var pass = passBlock ? Loglig2053ProbeBlockPass.Begin() : null;
            using var request = new HttpRequestMessage(HttpMethod.Get, Loglig2053ProbeRules.Target);
            // Режим User-Agent (Loglig2053ProbeUserAgent): только на запросе пробы; none — заголовка нет, как у всех клиентов loglig.
            if (Loglig2053ProbeUserAgent.HeaderFor(userAgent) is { } ua) request.Headers.TryAddWithoutValidation("User-Agent", ua);
            using var response = await http.CreateClient(Loglig2053ProbeService.HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var code = (int)response.StatusCode;
            if (response.StatusCode != HttpStatusCode.TooManyRequests)
                return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Ok, code, UserAgent: userAgent);

            var header = response.Headers.RetryAfter;
            // Кто отказал — Cloudflare или сервер (заголовки cf-* и страница отказа, 16.12.2026).
            var denial = await OutboundDenialReader.ReadAsync(response, ct);
            return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.TooMany, code,
                Loglig2053ProbeRules.RetryAfterSeconds(header?.Delta, header?.Date, time.GetUtcNow().UtcDateTime),
                gate.BlockedUntil(Loglig2053BlockKeeper.Host), UserAgent: userAgent, Denial: denial);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests
                                              && gate.BlockedUntil(Loglig2053BlockKeeper.Host) is not null)
        {
            // Пока ждали очереди, соседний запрос получил 429: обработчик в сеть не пустил (без замера блока).
            return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Blocked,
                BlockedUntilUtc: gate.BlockedUntil(Loglig2053BlockKeeper.Host), UserAgent: userAgent);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Проба :2053: ответа нет");
            return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Error, ErrorMessage: ex.Message, UserAgent: userAgent);
        }
    }
}
