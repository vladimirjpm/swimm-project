using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Swimm.API.Hosting;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Учёт читающих клиентов и записи «подозрительный» / сводка (З2а).</summary>
public class ReadApiWatchTests
{
    private const string Browser = "Mozilla/5.0 (iPhone) Safari/604.1";

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>Запись лога: событие, уровень и пары «имя → значение» из шаблона.</summary>
    private sealed record Entry(EventId Event, LogLevel Level, Dictionary<string, object?> Values)
    {
        public T Get<T>(string name) => (T)Values[name]!;
    }

    private sealed class Collector : ILoggerProvider
    {
        public readonly List<Entry> Entries = [];
        public ILogger CreateLogger(string categoryName) => new Sink(this, categoryName);
        public void Dispose() { }

        private sealed class Sink(Collector owner, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                Assert.Equal(ReadApiWatch.LoggerCategory, category);
                var values = new Dictionary<string, object?>();
                if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                    foreach (var p in pairs) values[p.Key] = p.Value;
                lock (owner.Entries) owner.Entries.Add(new Entry(eventId, logLevel, values));
            }
        }
    }

    private sealed class Rig
    {
        public readonly TestClock Clock = new(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
        public readonly Collector Logs = new();
        public readonly ReadApiWatch Watch;

        public Rig(ReadApiWatchOptions? options = null, int? maxKeys = null)
        {
            options ??= new ReadApiWatchOptions(true, 1500, 200, 100, 5);
            var factory = LoggerFactory.Create(b => b.AddProvider(Logs));
            var limits = new ReadApiLimits(true, 300, 15_000, 2);
            Watch = maxKeys is null
                ? new ReadApiWatch(options, limits, Clock, factory)
                : new ReadApiWatch(options, limits, Clock, factory, maxKeys.Value);
        }

        public List<Entry> Suspects => Logs.Entries.Where(e => e.Event.Id == 4101).ToList();
        public List<Entry> Summaries => Logs.Entries.Where(e => e.Event.Id == 4102).ToList();
    }

    private static DefaultHttpContext Http(string path = "/api/results", string ip = "203.0.113.7",
        string method = "GET", string? query = null, string? userId = null, string? ua = Browser)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.Request.Path = path;
        if (query is not null) http.Request.QueryString = new QueryString(query);
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        if (ua is not null) http.Request.Headers.UserAgent = ua;
        if (userId is not null)
            http.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, userId)], "test"));
        return http;
    }

    private static void Hit(Rig rig, int times, string path = "/api/results", string ip = "203.0.113.7", bool rejected = false)
    {
        for (var i = 0; i < times; i++) rig.Watch.Record(Http(path, ip), rejected);
    }

    [Fact]
    public void Suspect_OnRequestThreshold_ExactlyOnce_AndAgainNextHour()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 30, 200, 100, 60));
        Hit(rig, 29);
        Assert.Empty(rig.Suspects);

        Hit(rig, 1);
        var entry = Assert.Single(rig.Suspects);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("scrape-suspect", entry.Event.Name);
        Assert.Equal("requests", entry.Get<string>("Reason"));
        Assert.Equal(30, entry.Get<int>("Requests"));
        Assert.Equal("visitor", entry.Get<string>("UserAgentClass"));
        Assert.Contains("/api/results=30", entry.Get<string>("TopPaths"));

        Hit(rig, 20);
        Assert.Single(rig.Suspects);

        rig.Clock.Advance(TimeSpan.FromHours(1));
        Hit(rig, 30);
        Assert.Equal(2, rig.Suspects.Count);
    }

    [Fact]
    public void Suspect_BySwimmers_AndByCompetitions()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1500, 5, 4, 60));
        for (var i = 1; i <= 5; i++) rig.Watch.Record(Http($"/api/swimmers/{i}/swims"), false);
        var swimmers = Assert.Single(rig.Suspects);
        Assert.Equal("swimmers", swimmers.Get<string>("Reason"));
        Assert.Equal(5, swimmers.Get<int>("Swimmers"));
        Assert.Contains("/api/swimmers/N/swims=5", swimmers.Get<string>("TopPaths"));

        for (var i = 1; i <= 4; i++) rig.Watch.Record(Http("/api/results", "198.51.100.9", query: $"?competitionId={i}"), false);
        Assert.Equal(2, rig.Suspects.Count);
        Assert.Equal("competitions", rig.Suspects[1].Get<string>("Reason"));
    }

    [Fact]
    public void Suspect_HashesKey_NamesClient_AndMarksSignedIn()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 2, 200, 100, 60));
        Hit(rig, 2, ip: "203.0.113.7");
        rig.Watch.Record(Http(userId: "user-42"), false);
        rig.Watch.Record(Http(userId: "user-42"), false);

        Assert.Equal(2, rig.Suspects.Count);
        var anon = rig.Suspects[0];
        var signed = rig.Suspects[1];
        Assert.False(anon.Get<bool>("SignedIn"));
        Assert.True(signed.Get<bool>("SignedIn"));
        // Кто это — отдельными полями (решение Влада 07.12.2026): адрес у обоих, id — только у вошедшего.
        Assert.Equal("203.0.113.7", anon.Get<string>("Ip"));
        Assert.Equal("", anon.Get<string>("UserId"));
        Assert.Equal("user-42", signed.Get<string>("UserId"));
        Assert.NotEqual("", signed.Get<string>("Ip"));
        foreach (var e in rig.Suspects)
        {
            var key = e.Get<string>("Key");
            Assert.Equal(12, key.Length);
            Assert.DoesNotContain("203.0.113.7", key);
            Assert.DoesNotContain("user-42", key);
        }
    }

    [Fact]
    public void Hash_StableWithinDay_ChangesNextDay()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1, 200, 100, 60));
        Hit(rig, 1);
        rig.Clock.Advance(TimeSpan.FromHours(2)); // тот же израильский день (14:00 UTC), новый час
        Hit(rig, 1);
        rig.Clock.Advance(TimeSpan.FromHours(24)); // следующие сутки
        Hit(rig, 1);

        var keys = rig.Suspects.Select(e => e.Get<string>("Key")).ToList();
        Assert.Equal(3, keys.Count);
        Assert.Equal(keys[0], keys[1]);
        Assert.NotEqual(keys[0], keys[2]);
    }

    [Fact]
    public void Rejected_CountsAsRequestAndRejection()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 3, 200, 100, 60));
        Hit(rig, 1);
        Hit(rig, 2, rejected: true);
        var entry = Assert.Single(rig.Suspects);
        Assert.Equal(3, entry.Get<int>("Requests"));
        Assert.Equal(2, entry.Get<int>("Rejected"));
    }

    [Fact]
    public void Summary_AfterInterval_WithTotalsAndTop()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1500, 200, 100, 5));
        // 12 разных ключей: у k-го по k+1 запросов.
        for (var k = 0; k < 12; k++)
            Hit(rig, k + 1, ip: $"198.51.100.{k + 1}");
        Hit(rig, 2, "/swimmers/7", "198.51.100.1", rejected: true);
        Assert.Empty(rig.Summaries);

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        Hit(rig, 1, ip: "198.51.100.200");

        var summary = Assert.Single(rig.Summaries);
        Assert.Equal(LogLevel.Information, summary.Level);
        Assert.Equal("read-api-summary", summary.Event.Name);
        Assert.Equal(78 + 2, summary.Get<int>("Requests"));
        Assert.Equal(78, summary.Get<int>("ApiRequests"));
        Assert.Equal(2, summary.Get<int>("PageRequests"));
        Assert.Equal(2, summary.Get<int>("Rejected"));
        Assert.Equal(12, summary.Get<int>("Keys"));
        Assert.Equal(0, summary.Get<int>("Suspects"));
        Assert.Equal(300, summary.Get<int>("PerMinute"));
        Assert.Equal(15_000, summary.Get<int>("PerDay"));

        using var doc = JsonDocument.Parse(summary.Get<string>("Top"));
        var top = doc.RootElement.EnumerateArray().ToList();
        Assert.Equal(10, top.Count);
        var counts = top.Select(t => t.GetProperty("n").GetInt32()).ToList();
        Assert.Equal(counts.OrderByDescending(n => n), counts);
        Assert.Equal(12, counts[0]); // самый активный ключ — 12 запросов
        foreach (var t in top)
        {
            Assert.Equal("visitor", t.GetProperty("ua").GetString());
            _ = t.GetProperty("k").GetString();
            _ = t.GetProperty("r").GetInt32();
            _ = t.GetProperty("h").GetInt32();
            _ = t.GetProperty("s").GetBoolean();
            _ = t.GetProperty("sw").GetInt32();
            _ = t.GetProperty("c").GetInt32();
        }

        // Следующая сводка — только свой интервал (1 запрос с .200 + 3 новых).
        Hit(rig, 3, ip: "198.51.100.201");
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        Hit(rig, 1, ip: "198.51.100.201");
        Assert.Equal(2, rig.Summaries.Count);
        var second = rig.Summaries[1];
        Assert.Equal(4, second.Get<int>("Requests"));
        Assert.Equal(2, second.Get<int>("Keys"));
    }

    /// <summary>З3б: урезанные ответы — в сводке (<c>Stripped</c>) и у клиента в десятке (<c>st</c>), за свой интервал.</summary>
    [Fact]
    public void Summary_CountsStrippedResponses()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1500, 200, 100, 5));
        Hit(rig, 4, ip: "203.0.113.7");
        Hit(rig, 2, ip: "198.51.100.1");
        rig.Watch.CountStripped("ip:203.0.113.7");
        rig.Watch.CountStripped("ip:203.0.113.7");
        rig.Watch.CountStripped("ip:192.0.2.99"); // ключа в учёте нет — не считается

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        Hit(rig, 1, ip: "198.51.100.200");

        var summary = Assert.Single(rig.Summaries);
        Assert.Equal(2, summary.Get<int>("Stripped"));
        using var doc = JsonDocument.Parse(summary.Get<string>("Top"));
        var top = doc.RootElement.EnumerateArray().ToDictionary(t => t.GetProperty("n").GetInt32(), t => t.GetProperty("st").GetInt32());
        Assert.Equal(2, top[4]);
        Assert.Equal(0, top[2]);

        // Следующий интервал начинается с нуля.
        Hit(rig, 1, ip: "203.0.113.7");
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        Hit(rig, 1, ip: "198.51.100.200");
        Assert.Equal(0, rig.Summaries[1].Get<int>("Stripped"));
    }

    /// <summary>
    /// В десятке — время первого и последнего запроса клиента в интервале (<c>t0</c>/<c>t1</c>), а не время записи
    /// сводки: та пишется на следующем запросе к сайту, бывает через десятки минут (09.12.2026: Хайфа 19:50–19:53
    /// показывалась как 20:15).
    /// </summary>
    [Fact]
    public void Summary_TopCarriesClientRequestTimes_NotSummaryTime()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1500, 200, 100, 5));
        var start = rig.Clock.GetUtcNow();
        Hit(rig, 1, ip: "203.0.113.7");
        rig.Clock.Advance(TimeSpan.FromMinutes(3).Add(TimeSpan.FromMilliseconds(400)));
        Hit(rig, 1, ip: "203.0.113.7");

        rig.Clock.Advance(TimeSpan.FromMinutes(22)); // сайт молчит, сводку пишет чужой запрос
        Hit(rig, 1, ip: "198.51.100.200");

        var summary = Assert.Single(rig.Summaries);
        using var doc = JsonDocument.Parse(summary.Get<string>("Top"));
        var item = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal(start, item.GetProperty("t0").GetDateTimeOffset());
        Assert.Equal(start.AddMinutes(3), item.GetProperty("t1").GetDateTimeOffset()); // до секунды
        Assert.Equal(TimeSpan.Zero, item.GetProperty("t1").GetDateTimeOffset().Offset);

        // Следующий интервал — своё время первого запроса.
        Hit(rig, 1, ip: "203.0.113.7");
        var next = rig.Clock.GetUtcNow();
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        Hit(rig, 1, ip: "198.51.100.200");
        using var doc2 = JsonDocument.Parse(rig.Summaries[1].Get<string>("Top"));
        var key = item.GetProperty("k").GetString();
        var again = doc2.RootElement.EnumerateArray().Single(t => t.GetProperty("k").GetString() == key);
        Assert.Equal(next.AddMilliseconds(-400), again.GetProperty("t0").GetDateTimeOffset()); // до секунды
    }

    /// <summary>
    /// В десятке у вошедшего — его id (<c>u</c>, решение Влада 11.12.2026: страница называет вошедшего по имени);
    /// у не вошедшего поля нет вовсе — адрес в сводку по-прежнему не попадает.
    /// </summary>
    [Fact]
    public void Summary_TopNamesSignedInUser_AndNotAnonymous()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1500, 200, 100, 5));
        rig.Watch.Record(Http(userId: "42"), false);
        rig.Watch.Record(Http(userId: "42"), false);
        Hit(rig, 1, ip: "203.0.113.7");

        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        Hit(rig, 1, ip: "198.51.100.200");

        var summary = Assert.Single(rig.Summaries);
        using var doc = JsonDocument.Parse(summary.Get<string>("Top"));
        var items = doc.RootElement.EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        var signed = items.Single(t => t.GetProperty("s").GetBoolean());
        var anon = items.Single(t => !t.GetProperty("s").GetBoolean());
        Assert.Equal("42", signed.GetProperty("u").GetString());
        Assert.False(anon.TryGetProperty("u", out _));
        Assert.DoesNotContain("203.0.113.7", summary.Get<string>("Top"));
    }

    [Fact]
    public void Summary_CountsSuspects()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 2, 200, 100, 5));
        Hit(rig, 2);
        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        Hit(rig, 1);
        Assert.Equal(1, Assert.Single(rig.Summaries).Get<int>("Suspects"));
    }

    [Fact]
    public void NoSummary_WhenNothingCounted_AndUncountedRequestsDoNotTriggerOne()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1, 200, 100, 5));
        Hit(rig, 1);
        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        rig.Watch.Record(Http(method: "POST"), false);
        rig.Watch.Record(Http("/assets/app.js"), false);
        rig.Watch.Record(Http("/healthz"), false);
        var warm = Http();
        warm.Request.Headers["X-Swimm-Warmup"] = "1";
        warm.Connection.RemoteIpAddress = IPAddress.Loopback;
        rig.Watch.Record(warm, false);
        Assert.Empty(rig.Summaries);
        Assert.Single(rig.Suspects); // из первого запроса; остальные не прибавили

        // Пустой интервал: единственный запрос после паузы — сводки нет, старая уже не нужна.
        rig.Clock.Advance(TimeSpan.FromMinutes(60));
        Hit(rig, 1);
        Assert.Single(rig.Summaries); // сводка прошлого интервала с первым запросом
    }

    [Fact]
    public void Disabled_WritesNothing()
    {
        var rig = new Rig(new ReadApiWatchOptions(false, 1, 1, 1, 1));
        Hit(rig, 5);
        rig.Clock.Advance(TimeSpan.FromMinutes(10));
        Hit(rig, 5);
        Assert.Empty(rig.Logs.Entries);
        Assert.Equal(0, rig.Watch.KeyCount);
    }

    [Fact]
    public void KeyCeiling_NewKeysBeyondItAreIgnored()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1, 200, 100, 60), maxKeys: 2);
        Hit(rig, 1, ip: "198.51.100.1");
        Hit(rig, 1, ip: "198.51.100.2");
        Hit(rig, 1, ip: "198.51.100.3");
        Assert.Equal(2, rig.Watch.KeyCount);
        Assert.Equal(2, rig.Suspects.Count);
        Hit(rig, 1, ip: "198.51.100.1"); // уже учтённый продолжает считаться
        Assert.Equal(2, rig.Watch.KeyCount);
    }

    [Fact]
    public void Summary_PrunesKeysIdleOverTwoHours()
    {
        var rig = new Rig(new ReadApiWatchOptions(true, 1500, 200, 100, 5));
        Hit(rig, 1, ip: "198.51.100.1");
        Hit(rig, 1, ip: "198.51.100.2");
        Assert.Equal(2, rig.Watch.KeyCount);

        rig.Clock.Advance(TimeSpan.FromHours(3));
        Hit(rig, 1, ip: "198.51.100.3"); // пора сводке: старые ключи выбрасываются
        Assert.Single(rig.Summaries);
        Assert.Equal(1, rig.Watch.KeyCount);
    }

    [Fact]
    public void Options_Defaults_Custom_AndNonPositiveFallBack()
    {
        static ReadApiWatchOptions Load(Dictionary<string, string?> values) =>
            ReadApiWatchOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

        Assert.Equal(new ReadApiWatchOptions(true, 1500, 200, 100, 5), Load([]));
        Assert.Equal(new ReadApiWatchOptions(false, 10, 20, 30, 1), Load(new()
        {
            ["ReadApi:Watch:Enabled"] = "false",
            ["ReadApi:Watch:SuspectPerHour"] = "10",
            ["ReadApi:Watch:SuspectSwimmersPerHour"] = "20",
            ["ReadApi:Watch:SuspectCompetitionsPerHour"] = "30",
            ["ReadApi:Watch:SummaryEveryMinutes"] = "1",
        }));
        Assert.Equal(new ReadApiWatchOptions(true, 1500, 200, 100, 5), Load(new()
        {
            ["ReadApi:Watch:SuspectPerHour"] = "0",
            ["ReadApi:Watch:SuspectSwimmersPerHour"] = "-1",
            ["ReadApi:Watch:SuspectCompetitionsPerHour"] = "0",
            ["ReadApi:Watch:SummaryEveryMinutes"] = "0",
        }));
    }
}
