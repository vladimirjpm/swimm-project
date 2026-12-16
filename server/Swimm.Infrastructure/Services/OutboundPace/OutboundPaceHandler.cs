using System.Net;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services.LogligBudget;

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
/// Проба темпа (<c>Loglig2053Purpose.Begin(Loglig2053Rows.RateProbe)</c>) идёт мимо выключателя и потолка, но не мимо
/// стопа после 429 (кроме замера блока — <see cref="Loglig2053ProbeBlockPass"/>: её запрос идёт мимо «закрыт до», сам
/// срок не меняется); темп, счётчик и запись «закрыт до» у неё как у всех.
///
/// Дневной потолок :2053 (docs/plans/loglig-week-budget-plan.md §3, <see cref="ILoglig2053Budget"/>): порядок проверок —
/// выключатель → стоп после 429 → потолок. Отказ потолка — тот же 429-отказ без сети; ушедший запрос отмечается в
/// счётчике. П1 (§5): срок остановки :2053 — из <c>Retry-After</c>, и он переживает рестарт (<see cref="Loglig2053BlockKeeper"/>).
///
/// ⚠ Ожидание очереди входит в таймаут HttpClient (100 с по умолчанию). Службы ходят
/// последовательно, поэтому ждут не дольше одной паузы; при паузе в десятки секунд и нескольких
/// службах одновременно запрос может отвалиться по таймауту — это штатный «сбой сети».
/// </summary>
public sealed class OutboundPaceHandler(
    OutboundPaceGate gate, ISettingsService settings, ILogger<OutboundPaceHandler> logger,
    ILoglig2053Budget? budget = null, Loglig2053BlockKeeper? blocks = null) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Этап 2б: первый отказ :2053 (выключатель, «закрыт до», потолок, ответ 429) — стоп ночи (Loglig2053Stop).
        try
        {
            var response = await SendPacedAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && OutboundPaceRules.IsLoglig2053(request.RequestUri))
                Loglig2053Stop.Note($"loglig.com:2053 ответил 429 на {request.RequestUri!.AbsolutePath}");
            return response;
        }
        catch (HttpRequestException ex) when (NoteStop(ex, request))
        {
            throw; // недостижимо: фильтр только отмечает и возвращает false
        }
    }

    private static bool NoteStop(HttpRequestException ex, HttpRequestMessage request)
    {
        if (ex.StatusCode == HttpStatusCode.TooManyRequests && OutboundPaceRules.IsLoglig2053(request.RequestUri))
            Loglig2053Stop.Note(ex.Message);
        return false;
    }

    private async Task<HttpResponseMessage> SendPacedAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!OutboundPaceRules.IsPacedHost(request.RequestUri))
            return await base.SendAsync(request, cancellationToken);

        var is2053 = OutboundPaceRules.IsLoglig2053(request.RequestUri);
        ThrowIfSwitchedOff(request);
        if (is2053 && blocks is not null) await blocks.EnsureRestoredAsync(cancellationToken);
        ThrowIfBlocked(request);
        var admission = is2053 ? await AdmitAsync(request.RequestUri!, cancellationToken) : null;

        try
        {
            var gapMs = settings.GetValue(OutboundPaceRules.GapKey, OutboundPaceRules.DefaultGapMs);
            if (!OutboundPaceRules.IsValidGap(gapMs)) gapMs = OutboundPaceRules.DefaultGapMs;
            await gate.WaitTurnAsync(TimeSpan.FromMilliseconds(gapMs), cancellationToken);

            // Пока ждали очереди, соседний запрос мог получить 429.
            ThrowIfBlocked(request);
        }
        catch
        {
            if (admission is not null) budget!.Release(admission);   // в сеть не ушёл — место в счёте дня вернуть
            throw;
        }

        HttpResponseMessage? response = null;
        if (is2053) Loglig2053Stop.CountSent();
        try { response = await base.SendAsync(request, cancellationToken); }
        finally { if (admission is not null) budget!.Sent(admission, response?.StatusCode == HttpStatusCode.TooManyRequests); }

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var host = OutboundPaceRules.BlockKey(request.RequestUri!);
            // Что сам сервер просит переждать (09.12.2026: ни разу не смотрели — в телеметрии только код).
            // Для :2053 срок решает он (П1, LogligRetryAfterRules), для остальных — LogligBlockPauseMinutes.
            var header = response.Headers.RetryAfter;
            var raw = response.Headers.TryGetValues("Retry-After", out var values) ? string.Join(", ", values) : null;
            var now = gate.UtcNow();
            var retryAfter = OutboundPaceRules.DescribeRetryAfter(header?.Delta, header?.Date, raw, now);
            gate.NoteRetryAfter(host, retryAfter);
            // Кто отказал — Cloudflare или сервер за ним (16.12.2026: заголовки cf-* и страницу отказа не смотрели).
            var denial = OutboundDenialRules.Text(await OutboundDenialReader.ReadAsync(response, cancellationToken));

            var minutes = settings.GetValue(OutboundPaceRules.BlockPauseKey, OutboundPaceRules.DefaultBlockPauseMinutes);
            if (!OutboundPaceRules.IsValidBlockPause(minutes)) minutes = OutboundPaceRules.DefaultBlockPauseMinutes;
            var pause = is2053
                ? LogligRetryAfterRules.PauseFor(header?.Delta, header?.Date, minutes, now)
                : minutes > 0 ? TimeSpan.FromMinutes(minutes) : null;
            if (pause is { } p)
            {
                var until = gate.Block(host, p);
                if (is2053 && blocks is not null) await blocks.RememberAsync(until, raw, CancellationToken.None);
                logger.LogWarning(
                    "{Host} ответил 429 на {Path} (Retry-After: {RetryAfter}; {Denial}) — запросы к {Host} остановлены до {Until:u}, " +
                    "другие адреса не задеты (настройки {GapKey}, {PauseKey})",
                    host, request.RequestUri!.AbsolutePath, retryAfter, denial, host, until,
                    OutboundPaceRules.GapKey, OutboundPaceRules.BlockPauseKey);
            }
            else
            {
                logger.LogWarning(
                    "{Host} ответил 429 на {Path} (Retry-After: {RetryAfter}; {Denial}); остановка выключена ({PauseKey} = 0)",
                    host, request.RequestUri!.AbsolutePath, retryAfter, denial, OutboundPaceRules.BlockPauseKey);
            }
        }

        return response;
    }

    /// <summary>
    /// Выключатель loglig.com:2053 (решение Влада 09.12.2026): выключен — запрос в сеть не уходит,
    /// вызывающий видит тот же отказ, что при остановке после 429, и идёт по своей штатной ветке
    /// «сеть не ответила». Фоновая задача и ручная работа смотрят каждая свой ключ.
    /// Исключение одно — проба темпа (<see cref="Loglig2053Rows.RateProbe"/>, задача loglig-2053-probe, 16.12.2026): она
    /// мерит, когда loglig закрывает адрес, и должна идти именно пока :2053 выключен. Стоп после 429 она не обходит.
    /// «Только пробе» (<see cref="OutboundPaceRules.Loglig2053ProbeOnlyKey"/>, 16.12.2026) закрывает :2053 всем, кроме неё,
    /// даже при включённых выключателях. Решает <see cref="OutboundPaceRules.Loglig2053ClosedBy"/> — то же, что спрашивают
    /// шаги заранее (<see cref="OutboundPaceRules.Loglig2053Allowed"/>).
    /// </summary>
    private void ThrowIfSwitchedOff(HttpRequestMessage request)
    {
        if (!OutboundPaceRules.IsLoglig2053(request.RequestUri)) return;
        var job = BackgroundJobScope.Current;
        if (OutboundPaceRules.Loglig2053ClosedBy(settings, job, Loglig2053Purpose.Current) is not { } key) return;

        var host = OutboundPaceRules.BlockKey(request.RequestUri!);
        logger.LogInformation("Запрос к {Host}{Path} не отправлен: {Reason} ({Who})",
            host, request.RequestUri!.AbsolutePath, OutboundPaceRules.Loglig2053ClosedText(key),
            job is null ? "ручная работа" : $"задача {job}");
        throw new HttpRequestException(
            key == OutboundPaceRules.Loglig2053ProbeOnlyKey
                ? $"{host}: обращения разрешены только пробе темпа (настройка {key})"
                : $"{host}: обращения выключены настройкой {key}",
            inner: null, statusCode: HttpStatusCode.TooManyRequests);
    }

    /// <summary>Дневной потолок :2053: отказ — тот же 429-отказ без сети, текст причины — в сообщении.</summary>
    private async Task<Loglig2053Admission?> AdmitAsync(Uri uri, CancellationToken ct)
    {
        if (budget is null) return null;
        var admission = await budget.AdmitAsync(uri, ct);
        if (!admission.Allowed)
            throw new HttpRequestException(admission.Refusal, inner: null, statusCode: HttpStatusCode.TooManyRequests);
        return admission;
    }

    /// <summary>
    /// Стоп после 429: запрос к закрытому адресу в сеть не уходит. Исключение одно — замер блока пробой темпа
    /// (<see cref="Loglig2053ProbeBlockPass.MayPass"/>: пометка замера И цель rate-probe, только :2053, 16.12.2026). Сам срок
    /// при этом не трогается: остальные вызывающие закрыты по-прежнему.
    /// </summary>
    private void ThrowIfBlocked(HttpRequestMessage request)
    {
        var host = OutboundPaceRules.BlockKey(request.RequestUri!);
        if (gate.BlockedUntil(host) is not DateTime until) return;
        if (OutboundPaceRules.IsLoglig2053(request.RequestUri) && Loglig2053ProbeBlockPass.MayPass(Loglig2053Purpose.Current))
            return;
        throw new HttpRequestException(
            $"{host}: запросы остановлены до {until:u} после ответа 429",
            inner: null, statusCode: HttpStatusCode.TooManyRequests);
    }
}
