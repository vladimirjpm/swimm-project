using System.Net;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.OutboundPace;

/// <summary>
/// Обработчик на ВСЕХ HttpClient'ах фабрики (регистрация — DependencyInjection,
/// <c>ConfigureHttpClientDefaults</c>): запрос к loglig / isr.org.il ждёт своей очереди в
/// <see cref="OutboundPaceGate"/>, остальные адреса проходят как были.
///
/// Стоит на уровне HTTP, а не в службах, намеренно: новый обход, забывший про паузу, всё равно
/// пойдёт через неё. Свои паузы служб (~1 с) остались и не складываются с этой — обе считаются
/// от предыдущего запроса.
///
/// После 429 — молчание на <c>LogligBlockPauseMinutes</c> ДЛЯ ТОГО АДРЕСА, что ответил 429 (хост с портом:
/// «loglig.com:2053»); остальные адреса ходят как ходили. На остановленный адрес запросы не уходят в сеть, вызывающий
/// получает <see cref="HttpRequestException"/> со статусом 429, как при обычном сетевом сбое.
/// Долбить закрытую дверь нельзя: 04.12.2026 повторы шли три часа и все получали отказ.
///
/// Кроме того, loglig.com:2053 можно выключить настройкой целиком (<c>Loglig2053ManualEnabled</c> —
/// работа из админки, <c>Loglig2053JobsEnabled</c> — расписания): запрос не уходит в сеть, ответ тот же.
///
/// ⚠ Ожидание очереди входит в таймаут HttpClient (100 с по умолчанию). Службы ходят
/// последовательно, поэтому ждут не дольше одной паузы; при паузе в десятки секунд и нескольких
/// службах одновременно запрос может отвалиться по таймауту — это штатный «сбой сети».
/// </summary>
public sealed class OutboundPaceHandler(
    OutboundPaceGate gate, ISettingsService settings, ILogger<OutboundPaceHandler> logger) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!OutboundPaceRules.IsPacedHost(request.RequestUri))
            return await base.SendAsync(request, cancellationToken);

        ThrowIfSwitchedOff(request);
        ThrowIfBlocked(request);

        var gapMs = settings.GetValue(OutboundPaceRules.GapKey, OutboundPaceRules.DefaultGapMs);
        if (!OutboundPaceRules.IsValidGap(gapMs)) gapMs = OutboundPaceRules.DefaultGapMs;
        await gate.WaitTurnAsync(TimeSpan.FromMilliseconds(gapMs), cancellationToken);

        // Пока ждали очереди, соседний запрос мог получить 429.
        ThrowIfBlocked(request);

        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var host = OutboundPaceRules.BlockKey(request.RequestUri!);
            // Что сам сервер просит переждать (09.12.2026: ни разу не смотрели — в телеметрии только код).
            // Только в лог: паузу по-прежнему решает LogligBlockPauseMinutes.
            var retryAfter = OutboundPaceRules.DescribeRetryAfter(
                response.Headers.RetryAfter?.Delta, response.Headers.RetryAfter?.Date,
                response.Headers.TryGetValues("Retry-After", out var raw) ? string.Join(", ", raw) : null,
                DateTime.UtcNow);
            gate.NoteRetryAfter(host, retryAfter);

            var minutes = settings.GetValue(OutboundPaceRules.BlockPauseKey, OutboundPaceRules.DefaultBlockPauseMinutes);
            if (!OutboundPaceRules.IsValidBlockPause(minutes)) minutes = OutboundPaceRules.DefaultBlockPauseMinutes;
            if (minutes > 0)
            {
                var until = gate.Block(host, TimeSpan.FromMinutes(minutes));
                logger.LogWarning(
                    "{Host} ответил 429 на {Path} (Retry-After: {RetryAfter}) — запросы к {Host} остановлены до {Until:u}, " +
                    "другие адреса не задеты (настройки {GapKey}, {PauseKey})",
                    host, request.RequestUri!.AbsolutePath, retryAfter, host, until,
                    OutboundPaceRules.GapKey, OutboundPaceRules.BlockPauseKey);
            }
            else
            {
                logger.LogWarning(
                    "{Host} ответил 429 на {Path} (Retry-After: {RetryAfter}); остановка выключена ({PauseKey} = 0)",
                    host, request.RequestUri!.AbsolutePath, retryAfter, OutboundPaceRules.BlockPauseKey);
            }
        }

        return response;
    }

    /// <summary>
    /// Выключатель loglig.com:2053 (решение Влада 09.12.2026): выключен — запрос в сеть не уходит,
    /// вызывающий видит тот же отказ, что при остановке после 429, и идёт по своей штатной ветке
    /// «сеть не ответила». Фоновая задача и ручная работа смотрят каждая свой ключ.
    /// </summary>
    private void ThrowIfSwitchedOff(HttpRequestMessage request)
    {
        if (!OutboundPaceRules.IsLoglig2053(request.RequestUri)) return;
        var job = BackgroundJobScope.Current;
        var key = OutboundPaceRules.Loglig2053KeyFor(job);
        if (settings.GetValue(key, OutboundPaceRules.DefaultLoglig2053Enabled)) return;

        logger.LogInformation("Запрос к {Host}{Path} не отправлен: выключено настройкой {Key} ({Who})",
            OutboundPaceRules.BlockKey(request.RequestUri!), request.RequestUri!.AbsolutePath, key,
            job is null ? "ручная работа" : $"задача {job}");
        throw new HttpRequestException(
            $"{OutboundPaceRules.BlockKey(request.RequestUri!)}: обращения выключены настройкой {key}",
            inner: null, statusCode: HttpStatusCode.TooManyRequests);
    }

    private void ThrowIfBlocked(HttpRequestMessage request)
    {
        var host = OutboundPaceRules.BlockKey(request.RequestUri!);
        if (gate.BlockedUntil(host) is not DateTime until) return;
        throw new HttpRequestException(
            $"{host}: запросы остановлены до {until:u} после ответа 429",
            inner: null, statusCode: HttpStatusCode.TooManyRequests);
    }
}
