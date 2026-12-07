using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Swimm.API.Telemetry;
using Swimm.Application.Mapping;

namespace Swimm.API.Hosting;

/// <summary>Настройки лимита чтения (раздел <c>ReadApi:RateLimit</c>); умолчания — в <see cref="ReadApiRules"/>.</summary>
public sealed record ReadApiLimits(bool Enabled, int PerMinute, int PerDay, int SignedInMultiplier)
{
    /// <summary>Читает раздел один раз при старте; значение ≤ 0 — берём умолчание.</summary>
    public static ReadApiLimits FromConfiguration(IConfiguration config)
    {
        var section = config.GetSection(ReadApiRules.ConfigSection);
        return new ReadApiLimits(
            section.GetValue("Enabled", true),
            Positive(section.GetValue<int?>("PerMinute"), ReadApiRules.PerMinute),
            Positive(section.GetValue<int?>("PerDay"), ReadApiRules.PerDay),
            Positive(section.GetValue<int?>("SignedInMultiplier"), ReadApiRules.SignedInMultiplier));
    }

    private static int Positive(int? value, int fallback) => value is > 0 ? value.Value : fallback;
}

/// <summary>
/// Глобальный лимит частоты на чтение (этап З1, <c>docs/plans/api-scrape-protection-plan.md</c>):
/// две фиксированные цепочкой — минута и сутки. Что считается — <see cref="ReadApiRules.Classify"/>.
/// Срабатывает на КАЖДЫЙ запрос (и на статику), поэтому путь «мимо лимита» дешёвый.
/// </summary>
public static class ReadApiRateLimiter
{
    private const string SignedInPrefix = "u:";

    /// <summary>
    /// Ключ раздела: <c>u:{userId}</c> / <c>ip:{адрес}</c>; <c>null</c> — запрос мимо лимита
    /// (не чтение или прогрев: заголовок <c>X-Swimm-Warmup</c> И loopback — только вместе).
    /// </summary>
    public static string? PartitionKey(HttpContext http)
    {
        var request = http.Request;
        if (ReadApiRules.Classify(request.Method, request.Path.Value) == ReadApiRules.ReadKind.None)
            return null;

        var ip = http.Connection.RemoteIpAddress;
        if (ip is not null && IPAddress.IsLoopback(ip) && request.Headers.ContainsKey(RequestSource.WarmupHeader))
            return null;

        if (http.User.Identity?.IsAuthenticated == true
            && http.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } userId)
            return SignedInPrefix + userId;

        return "ip:" + (VisitorTelemetry.Normalize(ip) ?? "unknown");
    }

    /// <summary>
    /// Ответ 429 — один на всех: <c>OnRejected</c> лимитера и ступень 3 (<see cref="ReadApiDegrade"/>) пишут его
    /// этой функцией, поэтому отказ ступени снаружи неотличим от отказа лимита (статус, <c>Retry-After</c>,
    /// тело <c>{ error }</c>, заголовки).
    /// </summary>
    public static Task WriteRejectionAsync(HttpContext http, TimeSpan? retryAfter, CancellationToken ct)
    {
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (retryAfter is { } wait)
            http.Response.Headers.RetryAfter =
                ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return http.Response.WriteAsJsonAsync(new { error = HubGroupQuotaRules.RateLimitedError }, ct);
    }

    /// <summary>Собирает лимитер для <c>RateLimiterOptions.GlobalLimiter</c>.</summary>
    public static PartitionedRateLimiter<HttpContext> Create(ReadApiLimits limits)
    {
        if (!limits.Enabled)
            return PartitionedRateLimiter.Create<HttpContext, string>(_ => RateLimitPartition.GetNoLimiter("off"));

        return PartitionedRateLimiter.CreateChained(
            Window(limits, TimeSpan.FromMinutes(1), limits.PerMinute),
            Window(limits, TimeSpan.FromDays(1), limits.PerDay));
    }

    private static PartitionedRateLimiter<HttpContext> Window(ReadApiLimits limits, TimeSpan window, int permits) =>
        PartitionedRateLimiter.Create<HttpContext, string>(http =>
        {
            var key = PartitionKey(http);
            if (key is null) return RateLimitPartition.GetNoLimiter("none");

            var permitLimit = key.StartsWith(SignedInPrefix, StringComparison.Ordinal)
                ? permits * limits.SignedInMultiplier
                : permits;
            return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true
            });
        });
}
