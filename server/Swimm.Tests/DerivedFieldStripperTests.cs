using System.Text.Json;
using System.Text.Json.Nodes;
using Swimm.API.Hosting;
using Swimm.Application.Dtos;
using Xunit;

namespace Swimm.Tests;

/// <summary>Урезание готового JSON по реестру (З3б): наше — нейтральным, протокольное — как было.</summary>
public class DerivedFieldStripperTests
{
    private static string ResultsPage() => JsonSerializer.Serialize(new ResultsPageDto(1, 100, false, 2,
    [
        new ResultDto
        {
            Id = 1, FirstName = "דנה", Position = 1, TimeOriginal = "01:02.34", TimeMillisecond = 62340, ClubPoints = 9,
            InternationalPoints = 512, Record = new ResultRecordMarkDto { Kind = "age", Scope = "13" },
            IsBestResult = true, BestTimeMs = 62340, CombinedPlace = 3, CombinedClubPoints = 7,
        },
        new ResultDto { Id = 2, FirstName = "Ann", Position = 2, TimeOriginal = "01:03.00", IsBestResult = false },
    ]));

    [Fact]
    public void Results_rows_lose_our_marks_and_keep_protocol()
    {
        var (json, replaced) = DerivedFieldStripper.Strip("/api/results", ResultsPage());

        var rows = JsonNode.Parse(json)!["data"]!.AsArray();
        var first = rows[0]!.AsObject();
        Assert.Null(first["record"]);
        Assert.Null(first["is_best_result"]);
        Assert.Null(first["best_time_ms"]);
        Assert.Null(first["combined_place"]);
        Assert.Null(first["combined_club_points"]);
        Assert.True(first.ContainsKey("record")); // поле есть, значение пустое: клиент не спотыкается
        Assert.Equal(1, (int)first["position"]!);
        Assert.Equal("01:02.34", (string)first["time"]!);
        Assert.Equal(62340, (int)first["time_ms"]!);
        Assert.Equal(512, (int)first["international_points"]!);
        Assert.Equal(9, (int)first["club_points"]!);
        Assert.Equal("דנה", (string)first["first_name"]!);
        Assert.Equal(2, (int)JsonNode.Parse(json)!["total"]!);
        // 5 у первой строки + is_best_result=false у второй (null ≠ false)
        Assert.Equal(6, replaced);
    }

    [Fact]
    public void Output_escapes_like_cached_json()
    {
        var (json, _) = DerivedFieldStripper.Strip("/api/results", ResultsPage());
        Assert.Contains("\\u05D3", json); // иврит экранирован, как у JsonSerializer.Serialize в CachedJson
    }

    [Fact]
    public void Nothing_to_strip_returns_the_same_string()
    {
        var page = JsonSerializer.Serialize(new ResultsPageDto(1, 100, false, 1,
            [new ResultDto { Id = 1, Position = 1 }]));
        var (json, replaced) = DerivedFieldStripper.Strip("/api/results", page);
        Assert.Equal(0, replaced);
        Assert.Same(page, json);
    }

    [Fact]
    public void Route_without_rules_is_untouched()
    {
        const string body = """{"data":[{"record":{"kind":"age"},"is_pb":true}]}""";
        var (json, replaced) = DerivedFieldStripper.Strip("/api/records", body);
        Assert.Same(body, json);
        Assert.Equal(0, replaced);
    }

    [Fact]
    public void Root_array_becomes_empty_array()
    {
        const string body = """[{"kind":"regular","level":3},{"kind":"masters","level":5}]""";
        var (json, replaced) = DerivedFieldStripper.Strip("/api/normative-standards", body);
        Assert.Equal("[]", json);
        Assert.Equal(1, replaced);
    }

    [Fact]
    public void Empty_keeps_kind_number_bool_array()
    {
        const string body = """{"swimmer_id":5,"swims":[{"is_pb":true,"is_sb":true,"place":1,"points":400},{"is_pb":false,"is_sb":true}]}""";
        var (json, replaced) = DerivedFieldStripper.Strip("/api/swimmers/5/swims", body);
        var swims = JsonNode.Parse(json)!["swims"]!.AsArray();
        Assert.False((bool)swims[0]!["is_pb"]!);
        Assert.False((bool)swims[0]!["is_sb"]!);
        Assert.Equal(1, (int)swims[0]!["place"]!);   // место протокола — не трогаем, хотя «place» наше в Season best
        Assert.Equal(400, (int)swims[0]!["points"]!);
        Assert.Equal(3, replaced); // уже false у второй строки не считается
    }

    [Fact]
    public void Nested_object_paths_and_counts()
    {
        const string body = """{"rows":[{"key":"a"}],"sharedCount":4,"mineFaster":3,"rivalFaster":1,"ties":0,""" +
            """ "mine":{"id":1,"name":"A","seasonBests":2,"bestPoints":600,"records":{"national":1,"age":2,"masters":0}},""" +
            """ "rival":{"id":2,"name":"B","seasonBests":0,"bestPoints":550,"records":{"national":0,"age":0,"masters":0}}}""";
        var (json, _) = DerivedFieldStripper.Strip("/api/swimmers/1/compare", body);
        var o = JsonNode.Parse(json)!;
        Assert.Empty(o["rows"]!.AsArray());
        Assert.Equal(0, (int)o["sharedCount"]!);
        Assert.Equal(0, (int)o["mine"]!["seasonBests"]!);
        Assert.Equal(0, (int)o["mine"]!["records"]!["age"]!);
        Assert.Equal(600, (int)o["mine"]!["bestPoints"]!); // очки протокола
        Assert.Equal("A", (string)o["mine"]!["name"]!);
    }

    [Fact]
    public void Hub_group_rows_inside_last_start()
    {
        const string body = """{"slug":"g","bests":[{"time_original":"1:00"}],"last_start":{"rows":[{"position":2,"record":{"kind":"age"}}]},""" +
            """ "recent_results":[{"position":1,"is_best_result":true}],"standings":[{"club_points":9}]}""";
        var (json, _) = DerivedFieldStripper.Strip("/api/hub-groups/g", body);
        var o = JsonNode.Parse(json)!;
        Assert.Empty(o["bests"]!.AsArray());
        Assert.Empty(o["standings"]!.AsArray());
        Assert.Null(o["last_start"]!["rows"]![0]!["record"]);
        Assert.Equal(2, (int)o["last_start"]!["rows"]![0]!["position"]!);
        Assert.Null(o["recent_results"]![0]!["is_best_result"]);
    }

    [Fact]
    public void Missing_paths_and_null_parents_are_ignored()
    {
        const string body = """{"slug":"g","last_start":null}""";
        var (json, replaced) = DerivedFieldStripper.Strip("/api/hub-groups/g", body);
        Assert.Same(body, json);
        Assert.Equal(0, replaced);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("{\"data\":")]
    public void Broken_body_is_returned_as_is(string body)
    {
        var (json, replaced) = DerivedFieldStripper.Strip("/api/results", body);
        Assert.Same(body, json);
        Assert.Equal(0, replaced);
    }
}
