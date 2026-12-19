using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Xunit;

namespace Swimm.Tests;

/// <summary>loglig-id из <c>links.json</c> папки — <see cref="InboxLinksFileRules"/>.</summary>
public class InboxLinksFileRulesTests
{
    [Theory]
    [InlineData("{\"logligId\": 16175}", 16175)]
    [InlineData("{\"LogligID\": \"16175\"}", 16175)]
    [InlineData("{\"loglig_id\": 16175, \"takanon\": null}", 16175)]
    [InlineData("{\"loglig\": \" 16175 \"}", 16175)]
    [InlineData("{}", null)]
    [InlineData("{\"logligId\": null}", null)]
    [InlineData("{\"logligId\": 0}", null)]
    [InlineData("{\"logligId\": -5}", null)]
    [InlineData("{\"logligId\": \"abc\"}", null)]
    [InlineData("{\"logligId\": 16175.5}", null)]
    [InlineData("[16175]", null)]
    [InlineData("не json", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void LogligId_reads_top_level_key(string? json, int? expected) =>
        Assert.Equal(expected, InboxLinksFileRules.LogligId(json));

    [Theory]
    [InlineData("ISR/20270101_comp16922_x/links.json", 16922)]
    [InlineData("ISR/20270101_comp16922_x/Links.JSON", 16922)]
    [InlineData("ISR/20270101_comp16922_x/start-list.pdf", null)]
    [InlineData("ISR/20270101_без-номера/links.json", null)]
    [InlineData("ISR/links.json", null)]
    [InlineData("ISR/a_comp1/sub/links.json", null)]
    public void LinksFileCompId_reads_folder_compId(string path, int? expected) =>
        Assert.Equal(expected, InboxPathRules.LinksFileCompId(path));

    [Fact]
    public void Attempts_reads_friend_counters()
    {
        const string json = """
            {"logligId": 16174, "takanon": "https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3551", "SL_ALL": null, "RES": null,
             "SL_ALL_checkedAt": "2026-12-19T11:17:00+02:00", "SL_ALL_attemptDate": "2026-12-19", "SL_ALL_attemptsToday": 1}
            """;
        Assert.Equal(
            new InboxAttempts(new DateTimeOffset(2026, 12, 19, 11, 17, 0, TimeSpan.FromHours(2)), new DateOnly(2026, 12, 19), 1),
            InboxLinksFileRules.Attempts(json, "SL_ALL"));
        Assert.Equal(16174, InboxLinksFileRules.LogligId(json));

        // Полей нет, не JSON, кривые значения — попыток нет / нули.
        Assert.Null(InboxLinksFileRules.Attempts("{\"SL_ALL\": null}", "SL_ALL"));
        Assert.Null(InboxLinksFileRules.Attempts("не json", "SL_ALL"));
        Assert.Equal(new InboxAttempts(null, null, 0),
            InboxLinksFileRules.Attempts("{\"sl_all_checkedat\": 5, \"SL_ALL_attemptDate\": \"вчера\", \"SL_ALL_attemptsToday\": \"1\"}", "SL_ALL"));
    }

    [Fact]
    public void CardAttempts_reads_counters_per_player()
    {
        var cards = InboxLinksFileRules.CardAttempts("""
            {"313120": {"checkedAt": "2026-12-19T09:00:00+02:00", "attemptDate": "2026-12-19", "attemptsToday": 1},
             "abc": {"attemptsToday": 1}, "5": 7, "304199": {}}
            """);
        var one = Assert.Single(cards);
        Assert.Equal(313120, one.Key);
        Assert.Equal(1, one.Value.AttemptsToday);
        Assert.Empty(InboxLinksFileRules.CardAttempts("[]"));
    }
}
