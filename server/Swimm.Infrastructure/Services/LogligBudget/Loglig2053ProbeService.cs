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
/// <item>Прошлый исход — из журнала задачи (<c>Sys_JobRunLog.Details</c>): от него счёт «подряд без 429» и открытый замер блока.</item>
/// <item>Замер блока включён (<see cref="Loglig2053ProbeSettings.BlockCheckMinutesKey"/> &gt; 0) — запрос пробы идёт мимо
/// «закрыт до» этого процесса (<see cref="Loglig2053ProbeBlockPass"/>; срок не трогаем, остальные закрыты). Выключен (0) —
/// при «закрыт до» запрос не шлём, исход <c>blocked</c>, как раньше.</item>
/// <item>Серия включена и замер не идёт — серия (<see cref="Loglig2053ProbeSeriesRunner"/>), иначе ОДИН GET
/// <see cref="Loglig2053ProbeRules.Target"/> (<see cref="Loglig2053ProbeSender"/>) под пометкой <see cref="Loglig2053Rows.RateProbe"/>:
/// мимо выключателей и потолка, но темп, счётчик и запись «закрыт до» при 429 — как у любого запроса к :2053.</item>
/// <item>Счёт процесса из <c>Sys_Loglig2053Counts</c>: за сутки и с суток прошлого 429.</item>
/// </list>
/// Клиент — <see cref="HttpClientName"/>: настроен как «loglig» (те же заголовки), но без перехода по редиректу — иначе
/// корень мог бы стоить второго запроса, мимо счётчика. User-Agent — по настройке <see cref="Loglig2053ProbeUserAgent"/>
/// (neutral — нейтральный робот-UA, none — без заголовка), только на запросах пробы.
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
    TimeSpan? settle = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null) : ILoglig2053ProbeService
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
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? ((wait, ct) => Task.Delay(wait, ct));

    public async Task<Loglig2053ProbeOutcome> RunAsync(CancellationToken ct = default)
    {
        var previous = Loglig2053ProbeRules.Parse((await jobRuns.GetLatestWithDetailsAsync(JobNames.Loglig2053Probe, ct))?.Details);
        var userAgent = Loglig2053ProbeUserAgent.Current(settings);
        var blockCheck = Loglig2053ProbeSettings.BlockCheckMinutes(settings);
        var measure = blockCheck > 0;
        var sender = new Loglig2053ProbeSender(http, gate, blocks, _time, logger);

        var attempt = !Loglig2053ProbeBlockRules.Measuring(previous, blockCheck) && Loglig2053ProbeSettings.SeriesEnabled(settings)
            ? await new Loglig2053ProbeSeriesRunner(sender, settings, _time, _delay, logger).RunAsync(userAgent, measure, ct)
            : await sender.SendAsync(userAgent, passBlock: measure, ct);

        if (attempt.HttpStatus is not null && _settle > TimeSpan.Zero)
            await _delay(_settle, ct);
        var now = _time.GetUtcNow();
        var (today, since) = await CountsAsync(Loglig2053BudgetRules.Day(now), Loglig2053ProbeRules.SinceDay(previous), ct);

        var outcome = Loglig2053ProbeRules.Next(previous, attempt, now.UtcDateTime, process.Name, today, since, measure);
        logger.LogInformation("Проба :2053 ({Process}): {Summary}", process.Name, Loglig2053ProbeRules.Summary(outcome));
        return outcome;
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
