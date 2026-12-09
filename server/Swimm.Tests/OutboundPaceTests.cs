using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.OutboundPace;
using Xunit;

namespace Swimm.Tests;

/// <summary>Темп запросов к loglig / isr.org.il: одна очередь на процесс и молчание после 429.</summary>
public class OutboundPaceTests
{
    [Theory]
    [InlineData("https://loglig.com:2053/Players/Details/1", true)]
    [InlineData("https://loglig.com/pics/a.png", true)]
    [InlineData("https://www.loglig.com/x", true)]
    [InlineData("https://isr.org.il/comp.asp?compID=1", true)]
    [InlineData("https://www.isr.org.il/data.asp", true)]
    [InlineData("https://notloglig.com/x", false)]
    [InlineData("https://loglig.com.evil.example/x", false)]
    [InlineData("https://api.worldaquatics.com/fina/records", false)]
    public void IsPacedHost_OnlyLogligAndFederation(string url, bool expected) =>
        Assert.Equal(expected, OutboundPaceRules.IsPacedHost(new Uri(url)));

    [Fact]
    public async Task Gate_SecondRequest_WaitsRestOfGap()
    {
        var clock = new Clock();
        var gate = new OutboundPaceGate(clock.Now, clock.Delay);
        var gap = TimeSpan.FromSeconds(6);

        await gate.WaitTurnAsync(gap, default);          // первый — сразу
        clock.Advance(TimeSpan.FromSeconds(2));
        await gate.WaitTurnAsync(gap, default);          // ждёт оставшиеся 4 с
        clock.Advance(TimeSpan.FromSeconds(10));
        await gate.WaitTurnAsync(gap, default);          // пауза уже прошла сама

        Assert.Equal([TimeSpan.FromSeconds(4)], clock.Delays);
    }

    [Fact]
    public async Task Gate_ZeroGap_NeverWaits()
    {
        var clock = new Clock();
        var gate = new OutboundPaceGate(clock.Now, clock.Delay);

        await gate.WaitTurnAsync(TimeSpan.Zero, default);
        await gate.WaitTurnAsync(TimeSpan.Zero, default);

        Assert.Empty(clock.Delays);
    }

    [Fact]
    public void Gate_Block_ExpiresAndIsNotShortened()
    {
        var clock = new Clock();
        var gate = new OutboundPaceGate(clock.Now, clock.Delay);

        var until = gate.Block("loglig.com:2053", TimeSpan.FromMinutes(180));
        Assert.Equal(until, gate.Block("loglig.com:2053", TimeSpan.FromMinutes(5)));   // короткая не укорачивает
        Assert.Equal(until, gate.BlockedUntil("LOGLIG.com:2053"));
        Assert.Null(gate.BlockedUntil("loglig.com"));                                   // свой у каждого адреса
        Assert.Equal(["loglig.com:2053"], gate.BlockedHosts.Keys);

        clock.Advance(TimeSpan.FromMinutes(181));
        Assert.Null(gate.BlockedUntil("loglig.com:2053"));
        Assert.Empty(gate.BlockedHosts);
    }

    [Fact]
    public async Task Handler_OtherHost_PassesWithoutQueue()
    {
        var (client, inner, clock, _) = Build();

        await client.GetAsync("https://api.worldaquatics.com/a");
        await client.GetAsync("https://api.worldaquatics.com/b");

        Assert.Equal(2, inner.Calls);
        Assert.Empty(clock.Delays);
    }

    [Fact]
    public async Task Handler_Loglig_UsesGapFromSettings()
    {
        var (client, inner, clock, settings) = Build();
        settings.Update(OutboundPaceRules.GapKey, "15000");

        await client.GetAsync("https://loglig.com:2053/a");
        await client.GetAsync("https://isr.org.il/b");      // та же очередь, что и loglig

        Assert.Equal(2, inner.Calls);
        Assert.Equal([TimeSpan.FromSeconds(15)], clock.Delays);
    }

    [Fact]
    public async Task Handler_After429_StopsGoingToNetwork_UntilPauseEnds()
    {
        var (client, inner, clock, _) = Build();
        inner.Status = HttpStatusCode.TooManyRequests;

        var first = await client.GetAsync("https://loglig.com:2053/a");
        Assert.Equal(HttpStatusCode.TooManyRequests, first.StatusCode);   // сам ответ отдаём как есть

        inner.Status = HttpStatusCode.OK;
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://loglig.com:2053/b"));
        Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
        Assert.Equal(1, inner.Calls);                                      // в сеть не ходили

        await client.GetAsync("https://api.worldaquatics.com/c");          // чужой адрес не задет
        Assert.Equal(2, inner.Calls);

        clock.Advance(TimeSpan.FromMinutes(OutboundPaceRules.DefaultBlockPauseMinutes + 1));
        var after = await client.GetAsync("https://loglig.com:2053/d");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
    }

    /// <summary>
    /// 09.12.2026: loglig закрыл нашему клиенту :2053, а PDF протокола (loglig.com:443) и isr.org.il
    /// отвечали 200. 429 с :2053 не должен глушить «Входящие» и затягивание протоколов.
    /// </summary>
    [Fact]
    public async Task Handler_429OnPort2053_OtherLogligAddressesKeepGoing()
    {
        var (client, inner, _, _) = Build();
        inner.Status = HttpStatusCode.TooManyRequests;
        await client.GetAsync("https://loglig.com:2053/LeagueTable/StartList/1");

        inner.Status = HttpStatusCode.OK;
        var pdf = await client.GetAsync("https://loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId=1");
        var isr = await client.GetAsync("https://isr.org.il/comp.asp?compID=1");

        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal(HttpStatusCode.OK, isr.StatusCode);
        Assert.Equal(3, inner.Calls);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("https://loglig.com:2053/x"));
        Assert.Equal(3, inner.Calls);
    }

    [Theory]
    [InlineData("https://loglig.com:2053/a", "loglig.com:2053")]
    [InlineData("https://LOGLIG.com/a", "loglig.com")]
    [InlineData("https://loglig.com:443/a", "loglig.com")]
    [InlineData("https://www.isr.org.il/comp.asp", "www.isr.org.il")]
    public void BlockKey_IsHostWithNonDefaultPort(string url, string key) =>
        Assert.Equal(key, OutboundPaceRules.BlockKey(new Uri(url)));

    [Fact]
    public async Task Handler_BlockPauseZero_DoesNotStop()
    {
        var (client, inner, _, settings) = Build();
        settings.Update(OutboundPaceRules.BlockPauseKey, "0");
        inner.Status = HttpStatusCode.TooManyRequests;

        await client.GetAsync("https://loglig.com:2053/a");
        await client.GetAsync("https://loglig.com:2053/b");

        Assert.Equal(2, inner.Calls);
    }

    /// <summary>
    /// Регистрация как в DependencyInjection: обработчик по умолчанию встаёт и на именованный
    /// клиент со своим первичным обработчиком («loglig» с куками), и на безымянный (Swimm.Parsing).
    /// </summary>
    [Theory]
    [InlineData("loglig")]
    [InlineData("")]
    public async Task Registration_DefaultsApplyToNamedAndDefaultClients(string clientName)
    {
        var clock = new Clock();
        var inner = new Inner();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Swimm.Application.Abstractions.ISettingsService>(
            new AdminSettingsService(new MemoryCache(Options.Create(new MemoryCacheOptions()))));
        services.AddSingleton(new OutboundPaceGate(clock.Now, clock.Delay));
        services.AddTransient<OutboundPaceHandler>();
        services.ConfigureHttpClientDefaults(b => b.AddHttpMessageHandler<OutboundPaceHandler>());
        services.AddHttpClient("loglig").ConfigurePrimaryHttpMessageHandler(() => inner);
        services.AddHttpClient("").ConfigurePrimaryHttpMessageHandler(() => inner);
        await using var sp = services.BuildServiceProvider();

        var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient(clientName);
        await client.GetAsync("https://loglig.com:2053/a");
        await client.GetAsync("https://loglig.com:2053/b");

        Assert.Equal(2, inner.Calls);
        Assert.Single(clock.Delays);
    }

    private static (HttpClient Client, Inner Inner, Clock Clock, AdminSettingsService Settings) Build()
    {
        var clock = new Clock();
        var settings = new AdminSettingsService(new MemoryCache(Options.Create(new MemoryCacheOptions())));
        var inner = new Inner();
        var handler = new OutboundPaceHandler(
            new OutboundPaceGate(clock.Now, clock.Delay), settings, NullLogger<OutboundPaceHandler>.Instance)
        {
            InnerHandler = inner,
        };
        return (new HttpClient(handler), inner, clock, settings);
    }

    /// <summary>Часы теста: ожидание не спит, а двигает время и записывается.</summary>
    private sealed class Clock
    {
        private DateTime _now = new(2026, 12, 6, 0, 0, 0, DateTimeKind.Utc);
        public List<TimeSpan> Delays { get; } = [];
        public DateTime Now() => _now;
        public void Advance(TimeSpan by) => _now += by;
        public Task Delay(TimeSpan wait, CancellationToken ct)
        {
            Delays.Add(wait);
            _now += wait;
            return Task.CompletedTask;
        }
    }

    private sealed class Inner : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(Status));
        }
    }
}
