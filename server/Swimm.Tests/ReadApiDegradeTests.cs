using System.Net;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Swimm.API.Hosting;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;
using Stage = Swimm.Application.Mapping.ReadApiRules.Stage;

namespace Swimm.Tests;

/// <summary>Лестница ступеней З3а: задержка, 429, ручные списки, роботы, запись в лог, выключатель.</summary>
public class ReadApiDegradeTests
{
    private const string Browser = "Mozilla/5.0 (iPhone) Safari/604.1";
    private const string Thief = "203.0.113.7";

    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed record Entry(EventId Event, LogLevel Level, Dictionary<string, object?> Values)
    {
        public T Get<T>(string name) => (T)Values[name]!;
    }

    private sealed class Collector : ILoggerProvider
    {
        public readonly List<Entry> Entries = [];
        public ILogger CreateLogger(string categoryName) => new Sink(this);
        public void Dispose() { }

        private sealed class Sink(Collector owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var values = new Dictionary<string, object?>();
                if (state is IEnumerable<KeyValuePair<string, object?>> pairs)
                    foreach (var p in pairs) values[p.Key] = p.Value;
                lock (owner.Entries) owner.Entries.Add(new Entry(eventId, logLevel, values));
            }
        }
    }

    /// <summary>Пороги 10 / 20 / 30 в час, задержка подменена: тесты не спят.</summary>
    private sealed class Rig
    {
        public readonly TestClock Clock = new(new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero));
        public readonly Collector Logs = new();
        public readonly ReadApiWatch Watch;
        public readonly ReadApiDegrade Degrade;
        public readonly SearchBotVerifierTests.FakeDns Dns = new();
        public readonly List<TimeSpan> Delays = [];
        public TaskCompletionSource? Hold;

        public Rig(ReadApiDegradeOptions? options = null, bool watchEnabled = true, AdminSettingsService? settings = null)
        {
            options ??= ReadApiDegradeOptions.Default with { Stage1PerHour = 10, Stage2PerHour = 20, Stage3PerHour = 30 };
            var factory = LoggerFactory.Create(b => b.AddProvider(Logs));
            Watch = new ReadApiWatch(new ReadApiWatchOptions(watchEnabled, 100_000, 100_000, 100_000, 5),
                new ReadApiLimits(true, 300, 15_000, 2), Clock, factory);
            var bots = new SearchBotVerifier(Dns, Clock, 100, TimeSpan.FromSeconds(2));
            Degrade = new ReadApiDegrade(options, Watch, bots, Clock, factory, (d, ct) =>
            {
                lock (Delays) Delays.Add(d);
                return Hold?.Task.WaitAsync(ct) ?? Task.CompletedTask;
            }, settings);
        }

        public List<Entry> Records => Logs.Entries.Where(e => e.Event.Id == 4103).ToList();
        public List<Entry> Summaries => Logs.Entries.Where(e => e.Event.Id == 4102).ToList();

        /// <summary>Как middleware в Program.cs: учёт, затем ступень.</summary>
        public async Task<(bool Passed, DefaultHttpContext Http)> Hit(string ip = Thief, string? userId = null,
            string ua = Browser, string path = "/api/results", bool warmup = false)
        {
            var http = Http(ip, userId, ua, path, warmup);
            var tally = Watch.Record(http, rejected: false);
            var passed = await Degrade.ApplyAsync(http, tally);
            return (passed, http);
        }

        public async Task HitMany(int times, string ip = Thief, string? userId = null, string ua = Browser)
        {
            for (var i = 0; i < times; i++) await Hit(ip, userId, ua);
        }
    }

    private static DefaultHttpContext Http(string ip, string? userId, string ua, string path, bool warmup)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = "GET";
        http.Request.Path = path;
        http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        http.Request.Headers.UserAgent = ua;
        if (warmup) http.Request.Headers["X-Swimm-Warmup"] = "1";
        http.Response.Body = new MemoryStream();
        if (userId is not null)
            http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId)], "test"));
        return http;
    }

    private static string Body(HttpContext http)
    {
        http.Response.Body.Position = 0;
        return new StreamReader(http.Response.Body, Encoding.UTF8).ReadToEnd();
    }

    [Fact]
    public async Task Below_stage1_nothing_happens()
    {
        var rig = new Rig();
        await rig.HitMany(9);
        var (passed, http) = await rig.Hit();

        Assert.True(passed);
        Assert.Empty(rig.Delays);
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(http));
        Assert.Empty(rig.Records);
    }

    [Fact]
    public async Task Stage1_delays_one_to_three_seconds_silently()
    {
        var rig = new Rig();
        await rig.HitMany(10);
        var (passed, http) = await rig.Hit();

        Assert.True(passed);
        var delay = Assert.Single(rig.Delays);
        Assert.InRange(delay, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));
        Assert.Equal(Stage.Slow, ReadApiDegrade.StageOf(http));
        Assert.Empty(http.Response.Headers); // «тихо»: ни одного заголовка
        Assert.Equal(200, http.Response.StatusCode);
    }

    [Fact]
    public async Task Stage2_behaves_as_stage1_but_is_visible_to_code()
    {
        var rig = new Rig();
        await rig.HitMany(20);
        var (passed, http) = await rig.Hit();

        Assert.True(passed);
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(http));
        Assert.Equal(11, rig.Delays.Count);
    }

    [Fact]
    public async Task Stage3_is_the_same_429_as_the_limiter()
    {
        var rig = new Rig();
        await rig.HitMany(30);
        var (passed, http) = await rig.Hit();

        Assert.False(passed);
        Assert.Equal(429, http.Response.StatusCode);
        Assert.StartsWith("{\"error\":", Body(http));
        Assert.True(int.Parse(http.Response.Headers.RetryAfter.ToString()) is > 0 and <= 3600);

        // Тот же ответ, что у лимитера.
        var limiter = Http(Thief, null, Browser, "/api/results", false);
        await ReadApiRateLimiter.WriteRejectionAsync(limiter, TimeSpan.FromSeconds(10), default);
        Assert.Equal(Body(limiter), Body(http));
        Assert.Equal(limiter.Response.ContentType, http.Response.ContentType);
    }

    [Fact]
    public async Task Signed_in_thresholds_are_doubled()
    {
        var rig = new Rig();
        await rig.HitMany(20, userId: "42");
        var (_, http) = await rig.Hit(userId: "42");
        Assert.Equal(Stage.Slow, ReadApiDegrade.StageOf(http)); // 21 > 10×2, но не > 20×2

        // Аноним с тем же счётом — уже ступень 2.
        await rig.HitMany(20);
        var (_, anon) = await rig.Hit();
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(anon));
    }

    [Fact]
    public async Task Signed_in_reaches_stage3_only_after_doubled_threshold()
    {
        var rig = new Rig();
        await rig.HitMany(60, userId: "42");
        Assert.DoesNotContain(rig.Records, r => r.Get<int>("Stage") == 3);
        var (passed, http) = await rig.Hit(userId: "42");
        Assert.False(passed);
        Assert.Equal(429, http.Response.StatusCode);
    }

    [Fact]
    public async Task One_transition_one_record_and_again_next_hour()
    {
        var rig = new Rig();
        await rig.HitMany(15);
        var first = Assert.Single(rig.Records);
        Assert.Equal(LogLevel.Warning, first.Level);
        Assert.Equal("read-api-degrade", first.Event.Name);
        Assert.Equal(1, first.Get<int>("Stage"));
        Assert.Equal("threshold", first.Get<string>("Reason"));
        Assert.Equal(11, first.Get<int>("Requests"));
        Assert.Equal(Thief, first.Get<string>("Ip"));
        Assert.Equal("", first.Get<string>("UserId"));
        Assert.Equal("visitor", first.Get<string>("UserAgentClass"));
        Assert.False(string.IsNullOrEmpty(first.Get<string>("Key")));

        await rig.HitMany(20); // 35: ступени 2 и 3
        Assert.Equal([1, 2, 3], rig.Records.Select(r => r.Get<int>("Stage")));

        rig.Clock.Advance(TimeSpan.FromHours(1));
        await rig.HitMany(11);
        Assert.Equal(4, rig.Records.Count);
    }

    [Fact]
    public async Task Jump_straight_to_stage2_writes_one_record()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with
        {
            ForceStage2 = ReadApiAccessList.Parse([Thief]),
        });
        await rig.HitMany(5);
        var r = Assert.Single(rig.Records);
        Assert.Equal(2, r.Get<int>("Stage"));
        Assert.Equal("force-stage2", r.Get<string>("Reason"));
    }

    [Fact]
    public async Task Neighbour_key_is_not_touched()
    {
        var rig = new Rig();
        await rig.HitMany(40);
        var before = rig.Delays.Count;

        var (passed, http) = await rig.Hit(ip: "198.51.100.1");
        Assert.True(passed);
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(http));
        Assert.Equal(before, rig.Delays.Count);
    }

    [Fact]
    public async Task Disabled_switch_turns_everything_off()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with
        {
            Enabled = false, Stage1PerHour = 10, Stage2PerHour = 20, Stage3PerHour = 30,
            ForceStage3 = ReadApiAccessList.Parse([Thief]),
        });
        await rig.HitMany(50);
        var (passed, http) = await rig.Hit();

        Assert.True(passed);
        Assert.Empty(rig.Delays);
        Assert.Empty(rig.Records);
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(http));
    }

    [Fact]
    public async Task Not_read_requests_and_warmup_pass_by()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with { ForceStage3 = ReadApiAccessList.Parse(["0.0.0.0/0", "::/0"]) });
        Assert.True((await rig.Hit(path: "/assets/app.js")).Passed);
        Assert.True((await rig.Hit(path: "/api/admin/jobs")).Passed);
        Assert.True((await rig.Hit(ip: "127.0.0.1", warmup: true)).Passed);
        Assert.False((await rig.Hit(ip: "127.0.0.1")).Passed); // без заголовка прогрева — обычный клиент
    }

    [Fact]
    public async Task Always_allow_by_network_lifts_stages()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with
        {
            Stage1PerHour = 10, Stage2PerHour = 20, Stage3PerHour = 30,
            AlwaysAllow = ReadApiAccessList.Parse(["203.0.113.0/24"]),
        });
        await rig.HitMany(40);
        Assert.Empty(rig.Delays);
        Assert.Empty(rig.Records);
    }

    [Fact]
    public async Task Force_stage3_blocks_from_the_first_request()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with { ForceStage3 = ReadApiAccessList.Parse([Thief]) });
        var (passed, http) = await rig.Hit();
        Assert.False(passed);
        Assert.Equal(429, http.Response.StatusCode);
        Assert.Equal("force-stage3", Assert.Single(rig.Records).Get<string>("Reason"));
    }

    [Fact]
    public async Task User_entry_beats_address_entry()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with
        {
            AlwaysAllow = ReadApiAccessList.Parse(["203.0.113.0/24", "u:7"]),
            ForceStage3 = ReadApiAccessList.Parse(["u:42", "198.51.100.0/24"]),
        });
        // Вошедший вор из «своей» подсети — блок; вошедший свой из заблокированной — проходит.
        Assert.False((await rig.Hit(userId: "42")).Passed);
        Assert.True((await rig.Hit(ip: "198.51.100.5", userId: "7")).Passed);
        Assert.False((await rig.Hit(ip: "198.51.100.5", userId: "8")).Passed);
        var blocked = rig.Records.First();
        Assert.Equal("42", blocked.Get<string>("UserId"));
        Assert.True(blocked.Get<bool>("SignedIn"));
    }

    [Fact]
    public async Task Verified_search_bot_is_not_degraded_but_fake_one_is()
    {
        var rig = new Rig();
        rig.Dns.Google("66.249.66.1");

        await rig.HitMany(40, ip: "66.249.66.1", ua: SearchBotVerifierTests.GoogleUa);
        Assert.Empty(rig.Delays);
        Assert.Empty(rig.Records);

        await rig.HitMany(31, ip: "203.0.113.9", ua: SearchBotVerifierTests.GoogleUa);
        Assert.NotEmpty(rig.Delays);
        Assert.Equal(3, rig.Records.Count);
    }

    [Fact]
    public async Task Bot_check_runs_only_from_stage1()
    {
        var rig = new Rig();
        rig.Dns.Google("66.249.66.1");
        await rig.HitMany(10, ip: "66.249.66.1", ua: SearchBotVerifierTests.GoogleUa);
        Assert.Equal(0, rig.Dns.ReverseCalls);
        await rig.Hit(ip: "66.249.66.1", ua: SearchBotVerifierTests.GoogleUa);
        Assert.Equal(1, rig.Dns.ReverseCalls);
    }

    [Fact]
    public async Task Manual_list_overrides_even_a_verified_bot()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with { ForceStage3 = ReadApiAccessList.Parse(["66.249.66.1"]) });
        rig.Dns.Google("66.249.66.1");
        Assert.False((await rig.Hit(ip: "66.249.66.1", ua: SearchBotVerifierTests.GoogleUa)).Passed);
    }

    [Fact]
    public async Task Too_many_sleeping_requests_get_429()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with
        {
            Stage1PerHour = 1, Stage2PerHour = 100, Stage3PerHour = 200, MaxSleepingPerKey = 2,
        });
        await rig.Hit(); // 1 — норма
        rig.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = rig.Hit();
        var b = rig.Hit();
        Assert.Equal(2, rig.Degrade.SleepingTotal);

        var (passed, http) = await rig.Hit();
        Assert.False(passed);
        Assert.Equal(429, http.Response.StatusCode);

        // Соседний ключ спит в своём потолке: его второй запрос (ступень 1) не отбит, а ждёт.
        await rig.Hit(ip: "198.51.100.1");
        var c = rig.Hit(ip: "198.51.100.1");
        Assert.False(c.IsCompleted);
        Assert.Equal(3, rig.Degrade.SleepingTotal);

        rig.Hold.SetResult();
        Assert.True((await a).Passed);
        Assert.True((await b).Passed);
        Assert.True((await c).Passed);
        Assert.Equal(0, rig.Degrade.SleepingTotal);
    }

    [Fact]
    public async Task Aborted_client_releases_its_slot()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with { Stage1PerHour = 1, Stage2PerHour = 100, Stage3PerHour = 200 });
        await rig.Hit();
        rig.Hold = new TaskCompletionSource();
        var http = Http(Thief, null, Browser, "/api/results", false);
        using var cts = new CancellationTokenSource();
        http.RequestAborted = cts.Token;
        var task = rig.Degrade.ApplyAsync(http, rig.Watch.Record(http, false)).AsTask();
        Assert.Equal(1, rig.Degrade.SleepingTotal);

        cts.Cancel();
        Assert.False(await task);
        Assert.Equal(0, rig.Degrade.SleepingTotal);
    }

    [Fact]
    public async Task Stage3_rejections_are_counted_in_the_summary()
    {
        var rig = new Rig();
        await rig.HitMany(35); // 5 отказов ступени 3
        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        await rig.Hit(ip: "198.51.100.1"); // первая учтённая после интервала пишет сводку
        var summary = Assert.Single(rig.Summaries);
        Assert.Equal(5, summary.Get<int>("Rejected"));
    }

    [Fact]
    public async Task Without_watch_manual_lists_still_work_and_thresholds_do_not()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with
        {
            Stage1PerHour = 1, Stage2PerHour = 2, Stage3PerHour = 3,
            ForceStage3 = ReadApiAccessList.Parse(["198.51.100.1"]),
        }, watchEnabled: false);
        await rig.HitMany(10);
        Assert.Empty(rig.Delays);
        Assert.False((await rig.Hit(ip: "198.51.100.1")).Passed);
    }

    // ---- З3в: ступень 2 по разнообразию ----

    /// <summary>Пороги по запросам высоко; разнообразие — параметры /Admin/Settings: 5 соревнований / 4 пловца.</summary>
    private static readonly ReadApiDegradeOptions HighThresholds = ReadApiDegradeOptions.Default with
    {
        Stage1PerHour = 1000, Stage2PerHour = 2000, Stage3PerHour = 5000,
    };

    private static AdminSettingsService DiversitySettings(bool on = true)
    {
        var settings = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        Assert.True(settings.Update(ReadApiRules.DiversityStage2Key, on ? "true" : "false"));
        Assert.True(settings.Update(ReadApiRules.DiversitySwimmersKey, "4"));
        Assert.True(settings.Update(ReadApiRules.DiversityCompetitionsKey, "5"));
        return settings;
    }

    private static Rig DiversityRig(bool on = true, ReadApiDegradeOptions? options = null) =>
        new(options ?? HighThresholds, settings: DiversitySettings(on));

    private static async Task HitCompetitions(Rig rig, int count, string ip = Thief, string? userId = null)
    {
        for (var i = 1; i <= count; i++) await rig.Hit(ip, userId, path: $"/api/competitions/{i}");
    }

    [Fact]
    public async Task Diversity_competitions_give_stage2_with_strip_on_the_threshold_request()
    {
        var rig = DiversityRig();
        await HitCompetitions(rig, 4);
        Assert.Empty(rig.Delays);

        var (passed, http) = await rig.Hit(path: "/api/competitions/5"); // пятое разное
        Assert.True(passed);
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(http));
        Assert.True(ReadApiDegrade.StripsDerived(http));
        Assert.Single(rig.Delays);

        var record = Assert.Single(rig.Records);
        Assert.Equal(2, record.Get<int>("Stage"));
        Assert.Equal(ReadApiDegrade.ReasonDiversity, record.Get<string>("Reason"));

        // Дальше в этом часу — ступень 2 и на уже виденном соревновании, без новой записи.
        var (_, again) = await rig.Hit(path: "/api/competitions/1");
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(again));
        Assert.Single(rig.Records);
    }

    [Fact]
    public async Task Diversity_swimmers_give_stage2()
    {
        var rig = DiversityRig();
        for (var i = 1; i <= 4; i++) await rig.Hit(path: $"/api/swimmers/{i}");
        var (_, http) = await rig.Hit(path: "/api/swimmers/1");
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(http));
    }

    [Fact]
    public async Task Diversity_switch_off_leaves_only_request_thresholds()
    {
        var rig = DiversityRig(on: false);
        await HitCompetitions(rig, 20);
        var (_, http) = await rig.Hit(path: "/api/competitions/21");
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(http));
        Assert.Empty(rig.Delays);
        Assert.Empty(rig.Records);
    }

    [Fact]
    public async Task Diversity_is_per_client_and_doubled_for_signed_in()
    {
        var rig = DiversityRig();
        await HitCompetitions(rig, 5);                                // вор на ступени 2
        var (_, other) = await rig.Hit(ip: "198.51.100.9", path: "/api/competitions/1");
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(other));    // сосед — нет

        await HitCompetitions(rig, 9, ip: "198.51.100.20", userId: "42");
        var (_, member) = await rig.Hit(ip: "198.51.100.20", userId: "42", path: "/api/competitions/9");
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(member));   // 9 < 5×2
        var (_, member10) = await rig.Hit(ip: "198.51.100.20", userId: "42", path: "/api/competitions/10");
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(member10));
    }

    [Fact]
    public async Task Diversity_resets_next_hour()
    {
        var rig = DiversityRig();
        await HitCompetitions(rig, 5);
        rig.Clock.Advance(TimeSpan.FromHours(1));
        var (_, http) = await rig.Hit(path: "/api/competitions/6");
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(http));
    }

    [Fact]
    public async Task Diversity_does_not_lower_stage3()
    {
        var rig = DiversityRig(options: HighThresholds with { Stage3PerHour = 3 });
        await HitCompetitions(rig, 5); // 4-й и 5-й — сверх 3 запросов в час
        Assert.Contains(rig.Records, r => r.Get<int>("Stage") == 3);
    }

    [Fact]
    public async Task Diversity_skips_verified_search_bot()
    {
        var rig = DiversityRig();
        rig.Dns.Google("66.249.66.1");
        const string googlebot = "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)";
        for (var i = 1; i <= 6; i++) await rig.Hit(ip: "66.249.66.1", ua: googlebot, path: $"/api/competitions/{i}");
        var (_, http) = await rig.Hit(ip: "66.249.66.1", ua: googlebot, path: "/api/competitions/7");
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(http));
    }

    [Fact]
    public async Task Diversity_switch_in_admin_settings_applies_without_restart()
    {
        var settings = DiversitySettings(on: false);
        var rig = new Rig(HighThresholds, settings: settings);
        await HitCompetitions(rig, 5);
        Assert.Empty(rig.Records);

        Assert.True(settings.Update(ReadApiRules.DiversityStage2Key, "true")); // включили в /Admin/Settings
        var (_, http) = await rig.Hit(path: "/api/competitions/6");
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(http));
    }

    [Fact]
    public async Task Diversity_defaults_without_settings_are_code_thresholds()
    {
        var rig = new Rig(HighThresholds); // без ISettingsService — умолчания 200 / 100
        await HitCompetitions(rig, 99);
        Assert.Empty(rig.Records);
        var (_, http) = await rig.Hit(path: "/api/competitions/100");
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(http));
    }

    [Fact]
    public void Diversity_settings_are_registered_and_validated()
    {
        var settings = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        Assert.True(settings.GetValue(ReadApiRules.DiversityStage2Key, false));
        Assert.Equal(ReadApiRules.SuspectSwimmersPerHour, settings.GetValue(ReadApiRules.DiversitySwimmersKey, 0));
        Assert.Equal(ReadApiRules.SuspectCompetitionsPerHour, settings.GetValue(ReadApiRules.DiversityCompetitionsKey, 0));
        Assert.Equal("livesite", settings.Get(ReadApiRules.DiversityStage2Key)!.Scope);
        Assert.False(settings.Update(ReadApiRules.DiversityCompetitionsKey, "0"));
        Assert.False(settings.Update(ReadApiRules.DiversitySwimmersKey, "100001"));
        Assert.False(settings.Update(ReadApiRules.DiversityStage2Key, "yes"));
    }

    // ---- З3д: свой потолок ботов и темп страниц ----

    private const string Curl = "curl/8.14.1";

    /// <summary>Общие пороги высоко; ботам — 3 / 5 / 8 в час и 4 разных, темп — 6 страниц в минуту.</summary>
    private static AdminSettingsService BotSettings(bool bots = true, bool pace = true)
    {
        var settings = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        Assert.True(settings.Update(ReadApiRules.DiversityStage2Key, "false"));
        Assert.True(settings.Update(ReadApiRules.BotLimitsKey, bots ? "true" : "false"));
        Assert.True(settings.Update(ReadApiRules.BotStage1Key, "3"));
        Assert.True(settings.Update(ReadApiRules.BotStage2Key, "5"));
        Assert.True(settings.Update(ReadApiRules.BotStage3Key, "8"));
        Assert.True(settings.Update(ReadApiRules.BotDiversityKey, "4"));
        Assert.True(settings.Update(ReadApiRules.PagePaceStage2Key, pace ? "true" : "false"));
        Assert.True(settings.Update(ReadApiRules.PagePacePerMinuteKey, "6"));
        return settings;
    }

    private static async Task HitPages(Rig rig, int count, string ip = Thief, string? userId = null, string ua = Browser)
    {
        for (var i = 0; i < count; i++) await rig.Hit(ip, userId, ua, path: "/records");
    }

    [Fact]
    public async Task Bot_has_its_own_lower_ladder_and_a_browser_does_not()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        await rig.HitMany(9, ua: Curl); // 4-й — ступень 1, 6-й — 2, 9-й — 3
        Assert.Equal([1, 2, 3], rig.Records.Select(r => r.Get<int>("Stage")));
        Assert.All(rig.Records, r => Assert.Equal(ReadApiDegrade.ReasonBotThreshold, r.Get<string>("Reason")));
        Assert.Equal("bot", rig.Records[0].Get<string>("UserAgentClass"));
        var (passed, http) = await rig.Hit(ua: Curl);
        Assert.False(passed);
        Assert.Equal(429, http.Response.StatusCode);

        await rig.HitMany(20, ip: "198.51.100.1"); // браузер с тем же счётом — общие пороги
        Assert.Equal(3, rig.Records.Count);
    }

    [Fact]
    public async Task Bot_diversity_gives_stage2_on_few_distinct_competitions()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        await rig.Hit(ua: Curl, path: "/competitions/1");
        await rig.Hit(ua: Curl, path: "/competitions/2");
        await rig.Hit(ua: Curl, path: "/competitions/3");
        Assert.Empty(rig.Records);

        var (_, http) = await rig.Hit(ua: Curl, path: "/competitions/4"); // 4-й запрос ещё ступень 1, но 4 разных — ступень 2
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(http));
        Assert.True(ReadApiDegrade.StripsDerived(http));
        Assert.Equal(ReadApiDegrade.ReasonBotDiversity, Assert.Single(rig.Records).Get<string>("Reason"));
    }

    [Fact]
    public async Task Bot_switch_off_returns_bots_to_general_thresholds()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings(bots: false, pace: false));
        for (var i = 1; i <= 20; i++) await rig.Hit(ua: Curl, path: $"/competitions/{i}");
        Assert.Empty(rig.Records);
        Assert.Empty(rig.Delays);
    }

    [Fact]
    public async Task Bot_ceiling_is_never_softer_than_the_general_one()
    {
        // Общие пороги 10 / 20 / 30 ниже ботовых умолчаний 60 / 120 / 300 — действуют общие.
        var rig = new Rig();
        await rig.HitMany(11, ua: Curl);
        Assert.Equal(1, Assert.Single(rig.Records).Get<int>("Stage"));
    }

    [Fact]
    public async Task Bot_defaults_without_settings_are_code_thresholds()
    {
        var rig = new Rig(HighThresholds);
        await rig.HitMany(ReadApiRules.BotStage1PerHour, ua: Curl);
        Assert.Empty(rig.Records);
        await rig.Hit(ua: Curl);
        Assert.Equal(ReadApiDegrade.ReasonBotThreshold, Assert.Single(rig.Records).Get<string>("Reason"));
    }

    [Fact]
    public async Task Verified_search_bot_is_not_touched_by_the_bot_ceiling()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        rig.Dns.Google("66.249.66.1");
        for (var i = 1; i <= 12; i++)
            await rig.Hit(ip: "66.249.66.1", ua: SearchBotVerifierTests.GoogleUa, path: $"/competitions/{i}");
        Assert.Empty(rig.Records);
        Assert.Empty(rig.Delays);
    }

    [Fact]
    public async Task Page_pace_gives_stage2_to_a_browser_until_the_end_of_the_hour()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        await HitPages(rig, 5);
        Assert.Empty(rig.Records);

        var (passed, http) = await rig.Hit(path: "/records"); // шестая страница за минуту
        Assert.True(passed);
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(http));
        Assert.True(ReadApiDegrade.StripsDerived(http));
        var record = Assert.Single(rig.Records);
        Assert.Equal(ReadApiDegrade.ReasonPace, record.Get<string>("Reason"));
        Assert.Equal("visitor", record.Get<string>("UserAgentClass"));

        // Через 20 минут того же часа темп давно упал, но ступень держится — и на запросе API тоже.
        rig.Clock.Advance(TimeSpan.FromMinutes(20));
        var (_, later) = await rig.Hit();
        Assert.Equal(Stage.NoDerived, ReadApiDegrade.StageOf(later));

        rig.Clock.Advance(TimeSpan.FromHours(1));
        var (_, next) = await rig.Hit(path: "/records");
        Assert.Equal(Stage.Normal, ReadApiDegrade.StageOf(next));
    }

    [Fact]
    public async Task Page_pace_counts_pages_only_and_not_api_requests()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        await rig.HitMany(70); // одна тяжёлая страница — 70 запросов API за минуту
        await HitPages(rig, 5);
        Assert.Empty(rig.Records);
    }

    [Fact]
    public async Task Page_pace_slow_reader_is_not_a_robot()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        for (var i = 0; i < 30; i++)
        {
            await rig.Hit(path: "/records");
            rig.Clock.Advance(TimeSpan.FromSeconds(15)); // 4 страницы в минуту — полчаса подряд
        }
        Assert.Empty(rig.Records);
    }

    [Fact]
    public async Task Page_pace_sees_a_burst_across_the_minute_boundary()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        rig.Clock.Advance(TimeSpan.FromSeconds(58));
        await HitPages(rig, 3);                       // 12:00:58
        rig.Clock.Advance(TimeSpan.FromSeconds(3));
        await HitPages(rig, 3);                       // 12:01:01 — 6 страниц за 3 секунды
        Assert.Equal(ReadApiDegrade.ReasonPace, Assert.Single(rig.Records).Get<string>("Reason"));
    }

    [Fact]
    public async Task Page_pace_is_doubled_for_signed_in_and_can_be_switched_off()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        await HitPages(rig, 11, userId: "42");
        Assert.Empty(rig.Records);
        await HitPages(rig, 1, userId: "42"); // 12 = 6×2
        Assert.Single(rig.Records);

        var off = new Rig(HighThresholds, settings: BotSettings(pace: false));
        await HitPages(off, 50);
        Assert.Empty(off.Records);
    }

    [Fact]
    public async Task Page_pace_peak_goes_to_the_summary()
    {
        var rig = new Rig(HighThresholds, settings: BotSettings());
        await HitPages(rig, 4);
        rig.Clock.Advance(TimeSpan.FromMinutes(6));
        await rig.Hit(ip: "198.51.100.1");
        Assert.Contains("\"pm\":4", Assert.Single(rig.Summaries).Get<string>("Top"));
    }

    [Fact]
    public void Bot_and_pace_settings_are_registered_and_validated()
    {
        var settings = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        Assert.True(settings.GetValue(ReadApiRules.BotLimitsKey, false));
        Assert.True(settings.GetValue(ReadApiRules.PagePaceStage2Key, false));
        Assert.Equal(ReadApiRules.BotStage1PerHour, settings.GetValue(ReadApiRules.BotStage1Key, 0));
        Assert.Equal(ReadApiRules.BotStage2PerHour, settings.GetValue(ReadApiRules.BotStage2Key, 0));
        Assert.Equal(ReadApiRules.BotStage3PerHour, settings.GetValue(ReadApiRules.BotStage3Key, 0));
        Assert.Equal(ReadApiRules.BotDiversityPerHour, settings.GetValue(ReadApiRules.BotDiversityKey, 0));
        Assert.Equal(ReadApiRules.PagePacePerMinute, settings.GetValue(ReadApiRules.PagePacePerMinuteKey, 0));
        Assert.Equal("livesite", settings.Get(ReadApiRules.PagePacePerMinuteKey)!.Scope);
        Assert.False(settings.Update(ReadApiRules.BotStage1Key, "0"));
        Assert.False(settings.Update(ReadApiRules.PagePacePerMinuteKey, "100001"));
        Assert.False(settings.Update(ReadApiRules.BotLimitsKey, "yes"));
        Assert.Equal((2, 4, 15), (settings.GetValue(ReadApiRules.BotConcurrentPerClientKey, 0),
            settings.GetValue(ReadApiRules.BotConcurrentTotalKey, 0), settings.GetValue(ReadApiRules.BotConcurrentWaitKey, 0)));
        Assert.False(settings.Update(ReadApiRules.BotConcurrentPerClientKey, "0"));
        Assert.False(settings.Update(ReadApiRules.BotConcurrentTotalKey, "1001"));
        Assert.False(settings.Update(ReadApiRules.BotConcurrentWaitKey, "61"));
        Assert.True(settings.Update(ReadApiRules.BotConcurrentWaitKey, "60"));
    }

    [Theory]
    [InlineData(5, 0, 0.5, 5)]
    [InlineData(3, 3, 0.0, 6)]   // начало минуты: прошлая в окне целиком
    [InlineData(3, 10, 0.5, 8)]  // половина прошлой
    [InlineData(3, 10, 1.0, 3)]
    public void SlidingMinute_weighs_the_previous_bucket(int current, int previous, double elapsed, int expected) =>
        Assert.Equal(expected, ReadApiRules.SlidingMinute(current, previous, elapsed));

    [Fact]
    public void FromConfiguration_defaults_values_and_flat_lists()
    {
        Assert.Equal(ReadApiDegradeOptions.Default with { }, Normalize(ReadApiDegradeOptions.FromConfiguration(Config([]))));

        var o = ReadApiDegradeOptions.FromConfiguration(Config(new()
        {
            ["ReadApi:Degrade:Enabled"] = "false",
            ["ReadApi:Degrade:Stage1PerHour"] = "5",
            ["ReadApi:Degrade:Stage2PerHour"] = "0",
            ["ReadApi:Degrade:Stage3PerHour"] = "-1",
            ["ReadApi:Degrade:SignedInMultiplier"] = "3",
            ["ReadApi:Degrade:DelayMinMs"] = "500",
            ["ReadApi:Degrade:DelayMaxMs"] = "100",
            ["ReadApi:Degrade:MaxSleepingPerKey"] = "4",
            ["ReadApi:Degrade:AlwaysAllow:0"] = "10.0.0.0/8",
            ["ReadApi:Degrade:AlwaysAllow:1"] = "u:1, u:2",
            ["ReadApi:Degrade:ForceStage3"] = "203.0.113.7;2001:db8::/32",
        }));
        Assert.False(o.Enabled);
        Assert.Equal((5, 2000, 5000, 3), (o.Stage1PerHour, o.Stage2PerHour, o.Stage3PerHour, o.SignedInMultiplier));
        Assert.Equal((500, 500), (o.DelayMinMs, o.DelayMaxMs)); // верх ниже низа — поднимается до низа
        Assert.Equal(4, o.MaxSleepingPerKey);
        Assert.True(o.AlwaysAllow.HasAddress(IPAddress.Parse("10.1.2.3")));
        Assert.True(o.AlwaysAllow.HasUser("u:2"));
        Assert.True(o.ForceStage3.HasAddress(IPAddress.Parse("203.0.113.7")));
        Assert.True(o.ForceStage3.HasAddress(IPAddress.Parse("2001:db8::5")));
        Assert.True(o.ForceStage2.IsEmpty);
    }

    // Списки — классы без равенства по значению: для сравнения с умолчанием подменяем их одним и тем же.
    private static ReadApiDegradeOptions Normalize(ReadApiDegradeOptions o) =>
        o with { AlwaysAllow = ReadApiAccessList.Empty, ForceStage2 = ReadApiAccessList.Empty, ForceStage3 = ReadApiAccessList.Empty };

    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
