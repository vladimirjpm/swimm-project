using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.LogligBudget;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// <see cref="Loglig2053ProbeService"/>: один запрос через обработчик очереди (фейковая сеть <see cref="KitNetwork"/>), исход
/// по прошлой пробе из журнала, счёт процесса из <c>Sys_Loglig2053Counts</c> (InMemory). На loglig никто не ходит.
/// </summary>
public class Loglig2053ProbeServiceTests
{
    private sealed class Rig
    {
        public Loglig2053TestKit Kit { get; } = new();
        public SwimmDbContext Db { get; } = new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        public Mock<IJobRunStore> Runs { get; } = new();

        public Rig()
        {
            // :2053 выключен для всех — проба всё равно идёт.
            Kit.Settings.Update(OutboundPaceRules.Loglig2053ManualKey, "false");
            Kit.Settings.Update(OutboundPaceRules.Loglig2053JobsKey, "false");
        }

        public void Previous(Loglig2053ProbeOutcome o) =>
            Runs.Setup(r => r.GetLatestWithDetailsAsync(JobNames.Loglig2053Probe, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new JobRunLogRow(1, JobNames.Loglig2053Probe, "schedule", o.AtUtc, o.AtUtc, true, null, null,
                    Loglig2053ProbeRules.Serialize(o)));

        public void Count(DateOnly day, int requests, string kind = "sl", string process = "prod")
        {
            Db.Loglig2053Counts.Add(new Loglig2053Count
                { Day = day, Process = process, Job = "", Kind = kind, Level = 1, Requests = requests });
            Db.SaveChanges();
        }

        public Task<Loglig2053ProbeOutcome> RunAsync(ISettingsService? settings = null)
        {
            var factory = new Mock<IHttpClientFactory>();
            factory.Setup(f => f.CreateClient(Loglig2053ProbeService.HttpClientName)).Returns(Kit.Client);
            var service = new Loglig2053ProbeService(Db, factory.Object, Kit.Gate, Kit.Keeper, new Loglig2053Process("prod", true),
                Runs.Object, settings ?? Kit.Settings, NullLogger<Loglig2053ProbeService>.Instance, Kit.Clock, TimeSpan.Zero,
                Kit.Clock.Delay);
            return service.RunAsync();
        }
    }

    private static readonly DateOnly Today = new(2026, 12, 10);   // часы кита: 10.12.2026 10:00 UTC

    [Fact]
    public async Task Ответ_200_один_запрос_к_корню_счёт_подряд_и_за_сутки()
    {
        var rig = new Rig();
        rig.Count(Today, 3);
        rig.Count(Today, 9, process: "prodadmin");   // чужой процесс не считается
        rig.Count(Today.AddDays(-1), 4);
        rig.Previous(new Loglig2053ProbeOutcome("ok", rig.Kit.Clock.Now().AddHours(-3), "prod", 200, ProbesSinceLast429: 4));

        var o = await rig.RunAsync();

        Assert.Equal([Loglig2053ProbeRules.Target], rig.Kit.Network.Requests);
        Assert.Equal((Loglig2053ProbeRules.Ok, 200, 5), (o.Status, o.HttpStatus, o.ProbesSinceLast429));
        Assert.Equal((3, 7), (o.RequestsTodayProcess, o.RequestsSinceLast429Process));   // 429 не было — с начала счётчика
        Assert.Equal(Loglig2053Rows.RateProbe, Assert.Single(await rig.Kit.FlushAsync()).Kind);
    }

    [Fact]
    public async Task Ответ_429_Retry_After_срок_и_запросы_с_суток_прошлого_429()
    {
        var rig = new Rig();
        rig.Kit.Network.Status = HttpStatusCode.TooManyRequests;
        rig.Kit.Network.RetryAfter = TimeSpan.FromSeconds(45182);
        rig.Count(Today.AddDays(-3), 100);   // до суток прошлого 429 — не считается
        rig.Count(Today.AddDays(-2), 6);
        rig.Count(Today, 2);
        rig.Previous(new Loglig2053ProbeOutcome("ok", rig.Kit.Clock.Now().AddHours(-3), "prod", 200, ProbesSinceLast429: 7,
            Previous429AtUtc: rig.Kit.Clock.Now().AddDays(-2)));

        var o = await rig.RunAsync();

        Assert.Equal((Loglig2053ProbeRules.TooMany, 429, 45182L, 7), (o.Status, o.HttpStatus, o.RetryAfterSeconds!.Value, o.ProbesSinceLast429));
        Assert.Equal(rig.Kit.Clock.Now().AddSeconds(45182), o.BlockedUntilUtc);
        Assert.Equal((8, Today.AddDays(-2)), (o.RequestsSinceLast429Process!.Value, o.RequestsSinceDay!.Value));
        Assert.StartsWith("429 · Retry-After 45182 с (до ", Loglig2053ProbeRules.Summary(o));
    }

    [Fact]
    public async Task Ответ_429_кто_отказал_в_исходе_и_итоге()
    {
        var rig = new Rig();
        rig.Kit.Network.Status = HttpStatusCode.TooManyRequests;
        rig.Kit.Network.RetryAfter = TimeSpan.FromSeconds(60);
        rig.Kit.Network.Headers["server"] = "cloudflare";
        rig.Kit.Network.Headers["cf-ray"] = "abc123-TLV";
        rig.Kit.Network.Body = "<html><head><title>יותר מדי בקשות</title></head></html>";

        var o = await rig.RunAsync();

        Assert.Equal((OutboundDenialRules.Origin, "abc123-TLV", "יותר מדי בקשות"), (o.Denial!.Source, o.Denial.CfRay, o.Denial.Title));
        Assert.Contains("отказал сервер (server=cloudflare, cf-ray=abc123-TLV, «יותר מדי בקשות»)", Loglig2053ProbeRules.Summary(o));
        var back = Loglig2053ProbeRules.Parse(Loglig2053ProbeRules.Serialize(o));
        Assert.Equal(o.Denial, back!.Denial);
    }

    [Fact]
    public async Task Закрыто_до_запрос_не_уходит()
    {
        var rig = new Rig();
        var until = rig.Kit.Gate.Block("loglig.com:2053", TimeSpan.FromHours(10));
        rig.Previous(new Loglig2053ProbeOutcome("429", rig.Kit.Clock.Now().AddHours(-2), "prod", 429, ProbesSinceLast429: 3));

        var o = await rig.RunAsync();

        Assert.Equal(0, rig.Kit.Network.Calls);
        Assert.Equal((Loglig2053ProbeRules.Blocked, until, 0), (o.Status, o.BlockedUntilUtc!.Value, o.ProbesSinceLast429));
        Assert.Null(o.HttpStatus);
    }

    [Fact]
    public async Task UA_по_умолчанию_neutral_робот_в_заголовке()
    {
        var rig = new Rig();

        var o = await rig.RunAsync();

        Assert.Equal(["Mozilla/5.0 (compatible; SwimStats/1.0)"], rig.Kit.Network.UserAgents);
        Assert.Equal(Loglig2053ProbeUserAgent.Neutral, o.UserAgent);
        Assert.EndsWith(" · UA: neutral", Loglig2053ProbeRules.Summary(o));
        Assert.Contains("\"userAgent\":\"neutral\"", Loglig2053ProbeRules.Serialize(o));
    }

    [Fact]
    public async Task UA_none_заголовка_нет()
    {
        var rig = new Rig();
        Assert.True(rig.Kit.Settings.Update(Loglig2053ProbeUserAgent.SettingKey, Loglig2053ProbeUserAgent.None));

        var o = await rig.RunAsync();

        Assert.Equal([null], rig.Kit.Network.UserAgents);
        Assert.Equal(Loglig2053ProbeUserAgent.None, o.UserAgent);
        Assert.EndsWith(" · UA: none", Loglig2053ProbeRules.Summary(o));
        Assert.Contains("\"userAgent\":\"none\"", Loglig2053ProbeRules.Serialize(o));
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64)")]
    [InlineData("")]
    public async Task UA_незнакомое_или_пустое_значение_в_базе_как_neutral(string stored)
    {
        var rig = new Rig();
        var settings = new Mock<ISettingsService>();
        settings.Setup(s => s.Get(Loglig2053ProbeUserAgent.SettingKey))
            .Returns(new AdminSetting(Loglig2053ProbeUserAgent.SettingKey, stored, "string", "admin", ""));

        var o = await rig.RunAsync(settings.Object);

        Assert.Equal([Loglig2053ProbeUserAgent.NeutralValue], rig.Kit.Network.UserAgents);
        Assert.Equal(Loglig2053ProbeUserAgent.Neutral, o.UserAgent);
    }

    [Fact]
    public async Task UA_429_режим_в_исходе_и_итоге()
    {
        var rig = new Rig();
        rig.Kit.Settings.Update(Loglig2053ProbeUserAgent.SettingKey, Loglig2053ProbeUserAgent.None);
        rig.Kit.Network.Status = HttpStatusCode.TooManyRequests;
        rig.Kit.Network.RetryAfter = TimeSpan.FromSeconds(60);

        var o = await rig.RunAsync();

        Assert.Equal((Loglig2053ProbeRules.TooMany, Loglig2053ProbeUserAgent.None), (o.Status, o.UserAgent));
        Assert.EndsWith(" · UA: none", Loglig2053ProbeRules.Summary(o));
    }

    // --- «При 429 не делаешь больше запросов» (правило Влада 17.12.2026; замер блока мимо «закрыт до» убран) ---

    [Fact]
    public async Task После_429_следующая_проба_пока_закрыто_ноль_запросов()
    {
        var rig = new Rig();
        rig.Kit.Network.Status = HttpStatusCode.TooManyRequests;
        rig.Kit.Network.RetryAfter = TimeSpan.FromDays(21);

        var first = await rig.RunAsync();
        Assert.Equal((Loglig2053ProbeRules.TooMany, 1), (first.Status, rig.Kit.Network.Calls));
        Assert.Contains("· дальше — ждём срока, запросов нет", Loglig2053ProbeRules.Summary(first));
        var until = rig.Kit.Gate.BlockedUntil("loglig.com:2053");
        Assert.NotNull(until);

        // Следующие прогоны (через 15 мин, через сутки) — до срока ни одного запроса.
        rig.Previous(first);
        rig.Kit.Clock.Advance(TimeSpan.FromMinutes(15));
        var second = await rig.RunAsync();
        rig.Previous(second);
        rig.Kit.Clock.Advance(TimeSpan.FromDays(1));
        var third = await rig.RunAsync();

        Assert.Equal(1, rig.Kit.Network.Calls);
        Assert.Equal((Loglig2053ProbeRules.Blocked, Loglig2053ProbeRules.Blocked), (second.Status, third.Status));
        Assert.Equal((until, 0), (third.BlockedUntilUtc, third.ProbesSinceLast429));
        Assert.Equal(until, rig.Kit.Gate.BlockedUntil("loglig.com:2053"));   // срок не тронут
    }

    [Fact]
    public async Task Старая_строка_still_сверху_и_закрыто_ноль_запросов()
    {
        var rig = new Rig();
        rig.Kit.Gate.Block("loglig.com:2053", TimeSpan.FromDays(14));
        rig.Runs.Setup(r => r.GetLatestWithDetailsAsync(JobNames.Loglig2053Probe, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new JobRunLogRow(1, JobNames.Loglig2053Probe, "schedule", rig.Kit.Clock.Now(), rig.Kit.Clock.Now(), true,
                null, null,
                "{\"atUtc\":\"2026-12-17T12:35:18Z\",\"status\":\"still\",\"process\":\"prod\",\"httpStatus\":429,\"userAgent\":\"neutral\"," +
                "\"block\":{\"checks\":9,\"startedAtUtc\":\"2026-12-17T10:18:36Z\",\"measuredSeconds\":null,\"promisedSeconds\":1822447}}"));

        var o = await rig.RunAsync();

        Assert.Equal(0, rig.Kit.Network.Calls);
        Assert.Equal((Loglig2053ProbeRules.Blocked, 0), (o.Status, o.ProbesSinceLast429));
    }

    [Fact]
    public async Task Чужой_закрыто_до_проба_тоже_ждёт()
    {
        var rig = new Rig();
        rig.Kit.Gate.Block("loglig.com:2053", TimeSpan.FromHours(10));   // 429 получила служба, не проба

        var o = await rig.RunAsync();

        Assert.Equal((0, Loglig2053ProbeRules.Blocked), (rig.Kit.Network.Calls, o.Status));
    }

    // --- Серия (Loglig2053ProbeSeriesEnabled, разовая) ---

    [Fact]
    public async Task Серия_до_первого_429_пауза_и_выключается_сама()
    {
        var rig = new Rig();
        rig.Kit.Settings.Update(Loglig2053ProbeSettings.SeriesEnabledKey, "true");
        rig.Kit.Settings.Update(Loglig2053ProbeSettings.SeriesGapKey, "6");
        foreach (var code in new[] { HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests })
            rig.Kit.Network.Script.Enqueue(code);
        rig.Kit.Network.RetryAfter = TimeSpan.FromSeconds(3600);
        rig.Previous(new Loglig2053ProbeOutcome("ok", rig.Kit.Clock.Now().AddHours(-3), "prod", 200, ProbesSinceLast429: 2));
        var start = rig.Kit.Clock.Now();

        var o = await rig.RunAsync();

        Assert.Equal(4, rig.Kit.Network.Calls);
        Assert.Equal(Loglig2053ProbeRules.Series, o.Status);
        Assert.Equal(new Loglig2053ProbeSeries(4, 3, 4, 18, 6, 60, true), o.Series);
        Assert.Equal(start.AddSeconds(18), rig.Kit.Clock.Now());   // три паузы по 6 с — часами теста, без сна
        Assert.Equal(5, o.ProbesSinceLast429);                      // 2 до серии + 3 ответа перед 429
        Assert.Equal((429, 3600L), (o.HttpStatus!.Value, o.RetryAfterSeconds!.Value));
        Assert.Equal("false", rig.Kit.Settings.Get(Loglig2053ProbeSettings.SeriesEnabledKey)!.Value);
        Assert.StartsWith("серия: 429 на 4-м запросе за 18 с (шаг 6 с) · Retry-After 3600 с", Loglig2053ProbeRules.Summary(o));
        Assert.Contains("· серия выключена · UA: neutral", Loglig2053ProbeRules.Summary(o));
    }

    [Fact]
    public async Task Серия_без_429_останавливается_на_потолке()
    {
        var rig = new Rig();
        rig.Kit.Settings.Update(Loglig2053ProbeSettings.SeriesEnabledKey, "true");
        rig.Kit.Settings.Update(Loglig2053ProbeSettings.SeriesMaxKey, "5");
        rig.Kit.Settings.Update(Loglig2053ProbeSettings.SeriesGapKey, "0");
        rig.Kit.Settings.Update(OutboundPaceRules.GapKey, "2000");   // общая пауза больше — настоящий шаг 2 с

        var o = await rig.RunAsync();

        Assert.Equal(5, rig.Kit.Network.Calls);
        Assert.Equal(new Loglig2053ProbeSeries(5, 5, null, o.Series!.Seconds, 2, 5, true), o.Series);
        Assert.Equal(5, o.ProbesSinceLast429);
        Assert.StartsWith("серия: 5 запросов без 429 за ", Loglig2053ProbeRules.Summary(o));
        Assert.False(rig.Kit.Settings.GetValue(Loglig2053ProbeSettings.SeriesEnabledKey, true));
    }

    [Fact]
    public async Task Серия_не_начинается_пока_закрыто()
    {
        var rig = new Rig();
        rig.Kit.Settings.Update(Loglig2053ProbeSettings.SeriesEnabledKey, "true");
        var until = rig.Kit.Gate.Block("loglig.com:2053", TimeSpan.FromHours(10));
        rig.Previous(new Loglig2053ProbeOutcome("429", rig.Kit.Clock.Now().AddMinutes(-15), "prod", 429));

        var o = await rig.RunAsync();

        Assert.Equal((0, Loglig2053ProbeRules.Blocked, until), (rig.Kit.Network.Calls, o.Status, o.BlockedUntilUtc!.Value));
        Assert.Null(o.Series);
        Assert.True(rig.Kit.Settings.GetValue(Loglig2053ProbeSettings.SeriesEnabledKey, false));   // ждёт следующего срока
    }

    [Fact]
    public async Task Серия_кончилась_429_следующий_прогон_ноль_запросов()
    {
        var rig = new Rig();
        rig.Kit.Settings.Update(Loglig2053ProbeSettings.SeriesEnabledKey, "true");
        rig.Kit.Settings.Update(Loglig2053ProbeSettings.SeriesGapKey, "0");
        foreach (var code in new[] { HttpStatusCode.OK, HttpStatusCode.TooManyRequests })
            rig.Kit.Network.Script.Enqueue(code);
        rig.Kit.Network.RetryAfter = TimeSpan.FromHours(5);

        var series = await rig.RunAsync();
        Assert.Equal((2, 2), (rig.Kit.Network.Calls, series.Series!.First429At!.Value));

        rig.Previous(series);
        rig.Kit.Clock.Advance(TimeSpan.FromHours(3));
        var next = await rig.RunAsync();

        Assert.Equal(2, rig.Kit.Network.Calls);
        Assert.Equal(Loglig2053ProbeRules.Blocked, next.Status);
    }

    [Fact]
    public async Task Сбой_сети_исход_error_без_исключения()
    {
        var rig = new Rig();
        var o = await new Loglig2053ProbeService(rig.Db, Failing(), rig.Kit.Gate, rig.Kit.Keeper, Loglig2053Process.Default,
            rig.Runs.Object, rig.Kit.Settings, NullLogger<Loglig2053ProbeService>.Instance, rig.Kit.Clock, TimeSpan.Zero).RunAsync();

        Assert.Equal(Loglig2053ProbeRules.Error, o.Status);
        Assert.Equal("сеть упала", o.ErrorMessage);
    }

    private static IHttpClientFactory Failing()
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(new ThrowingHandler()));
        return factory.Object;
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("сеть упала");
    }
}
