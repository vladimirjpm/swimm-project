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
                Runs.Object, settings ?? Kit.Settings, NullLogger<Loglig2053ProbeService>.Instance, Kit.Clock, TimeSpan.Zero);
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
