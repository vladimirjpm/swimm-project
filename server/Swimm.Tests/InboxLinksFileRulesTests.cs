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
}
