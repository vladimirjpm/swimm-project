using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// Серия пробы темпа :2053 (<see cref="Loglig2053ProbeSeriesRules"/>, решение Влада 16.12.2026): запросы к цели пробы один
/// за другим с паузой <see cref="Loglig2053ProbeSettings.SeriesGapKey"/> до первого 429, сбоя или потолка
/// <see cref="Loglig2053ProbeSettings.SeriesMaxKey"/>. Общую паузу очереди обработчик держит сам — её не обходим, поэтому
/// настоящая пауза — не меньше её. Разовая: если ушёл хоть один запрос, ключ <see cref="Loglig2053ProbeSettings.SeriesEnabledKey"/>
/// выключается (и при отмене), чтобы серия не повторилась случайно. При действующем «закрыт до» серия не начинается
/// (<see cref="Loglig2053ProbeService"/>); серия, кончившаяся 429, просто записывает его — дальше запросов нет до срока
/// (правило Влада 17.12.2026 «при 429 не делаешь больше запросов»).
/// </summary>
internal sealed class Loglig2053ProbeSeriesRunner(
    Loglig2053ProbeSender sender, ISettingsService settings, TimeProvider time,
    Func<TimeSpan, CancellationToken, Task> delay, ILogger logger)
{
    public async Task<Loglig2053ProbeAttempt> RunAsync(string userAgent, CancellationToken ct)
    {
        var max = Loglig2053ProbeSettings.SeriesMax(settings);
        var gap = Loglig2053ProbeSettings.SeriesGapSeconds(settings);
        var globalGapMs = settings.GetValue(OutboundPaceRules.GapKey, OutboundPaceRules.DefaultGapMs);
        if (!OutboundPaceRules.IsValidGap(globalGapMs)) globalGapMs = OutboundPaceRules.DefaultGapMs;
        var effectiveGap = Loglig2053ProbeSettings.EffectiveSeriesGapSeconds(gap, globalGapMs);
        var started = time.GetUtcNow();

        var sent = 0;
        var ok = 0;
        var disabled = false;
        Loglig2053ProbeAttempt? last = null;
        try
        {
            for (var i = 1; i <= max; i++)
            {
                if (i > 1 && gap > 0) await delay(TimeSpan.FromSeconds(gap), ct);
                var attempt = await sender.SendAsync(userAgent, ct);
                last = attempt;
                if (attempt.Status == Loglig2053ProbeRules.Blocked) break;   // «закрыт до»: запрос не ушёл
                sent++;
                if (attempt.Status != Loglig2053ProbeRules.Ok) break;      // 429 или сбой сети — серия кончилась
                ok++;
            }
        }
        finally
        {
            if (sent > 0) disabled = Disable();
        }

        // Ни один запрос не ушёл (закрыто) — это не серия: ключ остаётся, серия пойдёт в следующий раз.
        if (sent == 0) return last!;
        var first429 = last!.Status == Loglig2053ProbeRules.TooMany ? sent : (int?)null;
        var error = last.Status == Loglig2053ProbeRules.Blocked
            ? "«закрыт до» — серия остановлена"
            : last.ErrorMessage;
        var series = new Loglig2053ProbeSeries(sent, ok, first429, (long)(time.GetUtcNow() - started).TotalSeconds,
            effectiveGap, max, disabled);
        logger.LogInformation("Проба :2053: серия — запросов {Sent}, 429 на {First429}, ключ {Key} выключен: {Disabled}",
            sent, first429, Loglig2053ProbeSettings.SeriesEnabledKey, disabled);
        return last with { Status = Loglig2053ProbeRules.Series, ErrorMessage = error, Series = series };
    }

    private bool Disable()
    {
        try
        {
            return settings.Update(Loglig2053ProbeSettings.SeriesEnabledKey, "false");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Проба :2053: ключ серии {Key} не выключен — выключите вручную",
                Loglig2053ProbeSettings.SeriesEnabledKey);
            return false;
        }
    }
}
