using Swimm.Application.Inbox;
using Xunit;

namespace Swimm.Tests;

/// <summary>Разбор путей папки Azure (docs/plans/azure-inbox-plan.md §2, И1).</summary>
public class InboxPathRulesTests
{
    [Fact]
    public void Parse_PlanExample_ReadsCountryCompAndLoglig()
    {
        var info = InboxPathRules.Parse("ISR/20261210_comp16929_loglig16322_גביע קרן טנדלר/x.pdf");

        Assert.NotNull(info);
        Assert.Equal("ISR", info!.Country);
        Assert.Equal("20261210_comp16929_loglig16322_גביע קרן טנדלר", info.Folder);
        Assert.Equal(16929, info.OrgCompId);
        Assert.Equal(16322, info.LogligId);
        Assert.Equal("x.pdf", info.FileName);
    }

    [Fact]
    public void Parse_FolderWithoutComp_KeepsFileWithNullIds()
    {
        var info = InboxPathRules.Parse("ISR/20261210_какое-то-соревнование/start.pdf");

        Assert.NotNull(info);
        Assert.Null(info!.OrgCompId);
        Assert.Null(info.LogligId);
    }

    [Fact]
    public void Parse_FolderWithCompOnly_LogligIsNull()
    {
        var info = InboxPathRules.Parse("ISR/20261210_comp16929/x.pdf");

        Assert.Equal(16929, info!.OrgCompId);
        Assert.Null(info.LogligId);
    }

    [Theory]
    [InlineData("ISR/20261210_comp16929/_итог.txt")]
    [InlineData("ISR/20261210_comp16929/_readme.txt")]
    [InlineData("ISR/20261210_comp16929/_anything.pdf")]
    [InlineData("ISR/_readme.txt")]
    [InlineData("ISR/20261210_comp16929/links.json")]
    [InlineData("ISR/20261210_comp16929/Links.JSON")]
    public void Parse_ServiceFiles_AreSkipped(string path) => Assert.Null(InboxPathRules.Parse(path));

    [Theory]
    [InlineData("ISR/readme.pdf")]          // файл прямо в ISR/ — без папки соревнования
    [InlineData("ISR/")]
    [InlineData("")]
    [InlineData(null)]
    public void Parse_NoCompetitionFolder_IsSkipped(string? path) => Assert.Null(InboxPathRules.Parse(path));

    [Fact]
    public void Parse_LowercaseCountry_UpperCased()
    {
        Assert.Equal("ISR", InboxPathRules.Parse("isr/20261210_comp1/x.pdf")!.Country);
    }

    [Theory]
    [InlineData("EN/20261210_comp1/x.pdf")]     // язык, не страна
    [InlineData("ISRAEL/20261210_comp1/x.pdf")]
    [InlineData("12A/20261210_comp1/x.pdf")]
    public void Parse_NotAThreeLetterCountry_IsSkipped(string path) => Assert.Null(InboxPathRules.Parse(path));

    [Fact]
    public void ScanPrefix_IsIsrOnly() => Assert.Equal("ISR/", InboxPathRules.ScanPrefix);
}
