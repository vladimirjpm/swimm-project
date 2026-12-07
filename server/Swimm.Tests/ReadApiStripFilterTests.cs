using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Swimm.API.Hosting;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Фильтр ступени 2 (З3б): урезает ответ после кэша, ставит <c>private, no-store</c>, снимает ETag, считает урезанное;
/// на ступенях 0 и 1 не трогает ни тела, ни заголовков.
/// </summary>
public class ReadApiStripFilterTests
{
    private const string Thief = "203.0.113.7";
    private const string Visitor = "198.51.100.1";
    private const string Public = "public, max-age=60";
    private const string ETag = "\"abc\"";

    private sealed class Rig
    {
        private readonly TimeProvider _clock = TimeProvider.System;
        public readonly ReadApiWatch Watch;
        public readonly ReadApiDegrade Degrade;
        public readonly ReadApiStripFilter Filter;

        public Rig(ReadApiDegradeOptions options)
        {
            Watch = new ReadApiWatch(new ReadApiWatchOptions(true, 100_000, 100_000, 100_000, 5),
                new ReadApiLimits(true, 300, 15_000, 2), _clock, NullLoggerFactory.Instance);
            var bots = new SearchBotVerifier(new SearchBotVerifierTests.FakeDns(), _clock, 100, TimeSpan.FromSeconds(2));
            Degrade = new ReadApiDegrade(options, Watch, bots, _clock, NullLoggerFactory.Instance, (_, _) => Task.CompletedTask);
            Filter = new ReadApiStripFilter(Options.Create(new JsonOptions()), Watch);
        }

        /// <summary>Как конвейер: учёт → ступень → контроллер (заголовки кэша) → фильтр результата.</summary>
        public async Task<(DefaultHttpContext Http, IActionResult Result)> Run(string ip, string path, IActionResult result)
        {
            var http = new DefaultHttpContext();
            http.Request.Method = "GET";
            http.Request.Path = path;
            http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            http.Request.Headers.UserAgent = "Mozilla/5.0";
            Assert.True(await Degrade.ApplyAsync(http, Watch.Record(http, rejected: false)));

            http.Response.Headers[HeaderNames.CacheControl] = Public;
            http.Response.Headers[HeaderNames.ETag] = ETag;

            var action = new ActionContext(http, new RouteData(), new ActionDescriptor());
            var executing = new ResultExecutingContext(action, [], result, new object());
            await Filter.OnResultExecutionAsync(executing,
                () => Task.FromResult(new ResultExecutedContext(action, [], executing.Result, new object())));
            return (http, executing.Result);
        }
    }

    private static ReadApiDegradeOptions ForceThief(bool strip = true) => ReadApiDegradeOptions.Default with
    {
        ForceStage2 = ReadApiAccessList.Parse([Thief]),
        StripDerived = strip,
    };

    private static readonly string Page = JsonSerializer.Serialize(new ResultsPageDto(1, 100, false, 1,
        [new ResultDto { Id = 1, Position = 1, TimeOriginal = "00:30.00", IsBestResult = true, BestTimeMs = 30000 }]));

    private static ContentResult Cached() => new() { Content = Page, ContentType = "application/json; charset=utf-8" };

    [Fact]
    public async Task Stage2_cached_json_is_stripped_and_not_cacheable()
    {
        var rig = new Rig(ForceThief());
        var original = Cached();
        var (http, result) = await rig.Run(Thief, "/api/results", original);

        Assert.True(ReadApiDegrade.StripsDerived(http));
        var content = Assert.IsType<ContentResult>(result);
        Assert.Contains("\"is_best_result\":null", content.Content);
        Assert.Contains("\"best_time_ms\":null", content.Content);
        Assert.Contains("\"time\":\"00:30.00\"", content.Content);
        Assert.Equal(ReadApiStripFilter.NoStore, http.Response.Headers.CacheControl.ToString());
        Assert.False(http.Response.Headers.ContainsKey(HeaderNames.ETag));
        Assert.Equal(Page, original.Content); // то, что лежит в кэше, — полный ответ, его не правили
    }

    [Fact]
    public async Task Stage2_ok_object_is_serialized_with_mvc_options_and_stripped()
    {
        var rig = new Rig(ForceThief());
        var dto = new ResultsPageDto(1, 100, false, 1,
            [new ResultDto { Id = 1, Position = 1, Record = new ResultRecordMarkDto { Kind = "age", Scope = "13" } }]);
        var (_, result) = await rig.Run(Thief, "/api/results", new OkObjectResult(dto));

        var content = Assert.IsType<ContentResult>(result);
        Assert.Equal(200, content.StatusCode);
        using var doc = JsonDocument.Parse(content.Content!);
        var row = doc.RootElement.GetProperty("data")[0];
        Assert.Equal(JsonValueKind.Null, row.GetProperty("record").ValueKind);
        Assert.Equal(1, row.GetProperty("position").GetInt32());
        Assert.True(doc.RootElement.TryGetProperty("pageSize", out _)); // имена MVC (camelCase) сохранены
    }

    [Fact]
    public async Task Normal_client_gets_the_response_untouched()
    {
        var rig = new Rig(ForceThief());
        var original = Cached();
        var (http, result) = await rig.Run(Visitor, "/api/results", original);

        Assert.False(ReadApiDegrade.StripsDerived(http));
        Assert.Same(original, result);
        Assert.Equal(Public, http.Response.Headers.CacheControl.ToString());
        Assert.Equal(ETag, http.Response.Headers.ETag.ToString());
    }

    [Fact]
    public async Task Stage1_only_delays_does_not_strip()
    {
        var rig = new Rig(ReadApiDegradeOptions.Default with { Stage1PerHour = 1, Stage2PerHour = 1000, Stage3PerHour = 2000 });
        await rig.Run(Thief, "/api/results", Cached());
        var original = Cached();
        var (http, result) = await rig.Run(Thief, "/api/results", original);

        Assert.Equal(Swimm.Application.Mapping.ReadApiRules.Stage.Slow, ReadApiDegrade.StageOf(http));
        Assert.Same(original, result);
        Assert.Equal(Public, http.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Strip_switch_off_leaves_stage2_as_delay_only()
    {
        var rig = new Rig(ForceThief(strip: false));
        var original = Cached();
        var (http, result) = await rig.Run(Thief, "/api/results", original);

        Assert.Equal(Swimm.Application.Mapping.ReadApiRules.Stage.NoDerived, ReadApiDegrade.StageOf(http));
        Assert.False(ReadApiDegrade.StripsDerived(http));
        Assert.Same(original, result);
    }

    [Fact]
    public async Task Stage2_route_without_rules_still_gets_no_store()
    {
        var rig = new Rig(ForceThief());
        var body = """{"data":[{"name":"x"}]}""";
        var (http, result) = await rig.Run(Thief, "/api/clubs/7/roster",
            new ContentResult { Content = body, ContentType = "application/json" });

        Assert.Equal(body, Assert.IsType<ContentResult>(result).Content);
        Assert.Equal(ReadApiStripFilter.NoStore, http.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task Not_modified_and_text_results_pass_through()
    {
        var rig = new Rig(ForceThief());
        var notModified = new StatusCodeResult(304);
        var (_, r1) = await rig.Run(Thief, "/api/results", notModified);
        Assert.Same(notModified, r1);

        var text = new OkObjectResult("plain");
        var (_, r2) = await rig.Run(Thief, "/api/results", text);
        Assert.Same(text, r2);
    }
}
