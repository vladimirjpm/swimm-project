using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.OutboundPace;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// <see cref="ILoglig2053ProbeService"/>: проба темпа loglig.com:2053 (задача <c>loglig-2053-probe</c>, 16.12.2026).
/// <list type="number">
/// <item>Прошлый исход — из журнала задачи (<c>Sys_JobRunLog.Details</c>): от него счёт «подряд без 429».</item>
/// <item>«:2053 закрыт до» этого процесса (П1, база и очередь) — запрос не шлём, исход <c>blocked</c>.</item>
/// <item>Иначе ОДИН GET <see cref="Loglig2053ProbeRules.Target"/> под пометкой <see cref="Loglig2053Rows.RateProbe"/>:
/// <c>OutboundPaceHandler</c> пропускает его мимо выключателей и потолка, но держит темп, пишет счётчик и при 429 —
/// «закрыт до» из Retry-After, как у любого запроса к :2053.</item>
/// <item>Счёт процесса из <c>Sys_Loglig2053Counts</c>: за сутки и с суток прошлого 429.</item>
/// </list>
/// Клиент — <see cref="HttpClientName"/>: настроен как «loglig» (те же заголовки), но без перехода по редиректу — иначе
/// корень мог бы стоить второго запроса, мимо счётчика. User-Agent — по настройке <see cref="Loglig2053ProbeUserAgent"/>
/// (neutral — нейтральный робот-UA, none — без заголовка), только на запросе пробы.
/// </summary>
public sealed class Loglig2053ProbeService(
    SwimmDbContext db,
    IHttpClientFactory http,
    OutboundPaceGate gate,
    Loglig2053BlockKeeper blocks,
    Loglig2053Process process,
    IJobRunStore jobRuns,
    ISettingsService settings,
    ILogger<Loglig2053ProbeService> logger,
    TimeProvider? time = null,
    TimeSpan? settle = null) : ILoglig2053ProbeService
{
    /// <summary>Именованный клиент пробы (DependencyInjection): как «loglig», но AllowAutoRedirect = false.</summary>
    public const string HttpClientName = "loglig-probe";

    /// <summary>
    /// Сколько ждать перед чтением счётчика: отметку ушедшего запроса писатель кладёт в базу раз в
    /// <see cref="Loglig2053CountWriter.FlushInterval"/> — без ожидания своя проба не попала бы в сумму.
    /// </summary>
    public static readonly TimeSpan DefaultSettle = Loglig2053CountWriter.FlushInterval * 2;

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly TimeSpan _settle = settle ?? DefaultSettle;

    public async Task<Loglig2053ProbeOutcome> RunAsync(CancellationToken ct = default)
    {
        var previous = Loglig2053ProbeRules.Parse((await jobRuns.GetLatestWithDetailsAsync(JobNames.Loglig2053Probe, ct))?.Details);
        var userAgent = Loglig2053ProbeUserAgent.Current(settings);
        var attempt = await AttemptAsync(userAgent, ct) with { UserAgent = userAgent };

        if (attempt.HttpStatus is not null && _settle > TimeSpan.Zero)
            await Task.Delay(_settle, ct);
        var now = _time.GetUtcNow();
        var (today, since) = await CountsAsync(Loglig2053BudgetRules.Day(now), Loglig2053ProbeRules.SinceDay(previous), ct);

        var outcome = Loglig2053ProbeRules.Next(previous, attempt, now.UtcDateTime, process.Name, today, since);
        logger.LogInformation("Проба :2053 ({Process}): {Summary}", process.Name, Loglig2053ProbeRules.Summary(outcome));
        return outcome;
    }

    private async Task<Loglig2053ProbeAttempt> AttemptAsync(string userAgent, CancellationToken ct)
    {
        await blocks.EnsureRestoredAsync(ct);
        if (gate.BlockedUntil(Loglig2053BlockKeeper.Host) is { } until)
            return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Blocked, BlockedUntilUtc: until);

        try
        {
            using var scope = Loglig2053Purpose.Begin(Loglig2053Rows.RateProbe);
            using var request = new HttpRequestMessage(HttpMethod.Get, Loglig2053ProbeRules.Target);
            // Режим User-Agent (Loglig2053ProbeUserAgent): только на запросе пробы; none — заголовка нет, как у всех клиентов loglig.
            if (Loglig2053ProbeUserAgent.HeaderFor(userAgent) is { } ua) request.Headers.TryAddWithoutValidation("User-Agent", ua);
            using var response = await http.CreateClient(HttpClientName)
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var code = (int)response.StatusCode;
            if (response.StatusCode != HttpStatusCode.TooManyRequests)
                return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Ok, code);

            var header = response.Headers.RetryAfter;
            // Кто отказал — Cloudflare или сервер (заголовки cf-* и страница отказа, 16.12.2026).
            var denial = await OutboundDenialReader.ReadAsync(response, ct);
            return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.TooMany, code,
                Loglig2053ProbeRules.RetryAfterSeconds(header?.Delta, header?.Date, _time.GetUtcNow().UtcDateTime),
                gate.BlockedUntil(Loglig2053BlockKeeper.Host), Denial: denial);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests
                                              && gate.BlockedUntil(Loglig2053BlockKeeper.Host) is not null)
        {
            // Пока ждали очереди, соседний запрос получил 429: обработчик в сеть не пустил.
            return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Blocked,
                BlockedUntilUtc: gate.BlockedUntil(Loglig2053BlockKeeper.Host));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Проба :2053: ответа нет");
            return new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Error, ErrorMessage: ex.Message);
        }
    }

    /// <summary>Запросов процесса за сутки и с суток прошлого 429 (null — с начала счётчика); сбой базы — null, не падаем.</summary>
    private async Task<(int? Today, int? Since)> CountsAsync(DateOnly today, DateOnly? sinceDay, CancellationToken ct)
    {
        try
        {
            var mine = db.Loglig2053Counts.AsNoTracking().Where(c => c.Process == process.Name);
            var todaySum = await mine.Where(c => c.Day == today).SumAsync(c => c.Requests, ct);
            var sinceSum = sinceDay is { } from
                ? await mine.Where(c => c.Day >= from && c.Day <= today).SumAsync(c => c.Requests, ct)
                : await mine.Where(c => c.Day <= today).SumAsync(c => c.Requests, ct);
            return (todaySum, sinceSum);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Проба :2053: счётчик запросов не прочитан");
            return (null, null);
        }
    }
}
