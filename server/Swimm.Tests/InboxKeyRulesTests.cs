using Swimm.Application.Inbox;
using Xunit;

namespace Swimm.Tests;

/// <summary>Ключ API «что качать» (docs/plans/azure-inbox-plan.md §7-бис): вид, разбор, отпечаток.</summary>
public class InboxKeyRulesTests
{
    [Fact]
    public void Generate_EightGroupsOfFour_FromAlphabet()
    {
        var key = InboxKeyRules.Generate();
        var groups = key.Split('-');
        Assert.Equal(8, groups.Length);
        Assert.All(groups, g => Assert.Equal(4, g.Length));
        Assert.All(key.Replace("-", ""), c => Assert.Contains(c, InboxKeyRules.Alphabet));
        // 32 знака по 5 бит = 160 бит — план требует не меньше 128.
        Assert.True(InboxKeyRules.KeyLength * 5 >= 128);
    }

    [Fact]
    public void Generate_KeysDiffer() =>
        Assert.Equal(200, Enumerable.Range(0, 200).Select(_ => InboxKeyRules.Generate()).Distinct().Count());

    [Fact]
    public void Normalize_RoundTripsGenerated()
    {
        var key = InboxKeyRules.Generate();
        Assert.Equal(key.Replace("-", ""), InboxKeyRules.Normalize(key));
    }

    [Theory]
    // Нижний регистр, пробелы, спутанные O/I/L — тот же ключ.
    [InlineData("abcd-efgh-jkmn-pqrs-tvwx-yz01-2345-6789", "ABCDEFGHJKMNPQRSTVWXYZ0123456789")]
    [InlineData(" ABCD EFGH JKMN PQRS TVWX YZO1 2345 6789 ", "ABCDEFGHJKMNPQRSTVWXYZ0123456789")]
    [InlineData("ABCD-EFGH-JKMN-PQRS-TVWX-YZ0I-2345-6789", "ABCDEFGHJKMNPQRSTVWXYZ0123456789")]
    [InlineData("ABCD-EFGH-JKMN-PQRS-TVWX-YZ0L-2345-6789", "ABCDEFGHJKMNPQRSTVWXYZ0123456789")]
    public void Normalize_ForgivesCaseSpacesAndLookalikes(string raw, string expected) =>
        Assert.Equal(expected, InboxKeyRules.Normalize(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ABCD-EFGH")]                                       // коротко
    [InlineData("ABCD-EFGH-JKMN-PQRS-TVWX-YZ01-2345-67899")]        // длинно
    [InlineData("ABCD-EFGH-JKMN-PQRS-TVWX-YZ01-2345-678U")]         // U не из алфавита
    [InlineData("ABCD-EFGH-JKMN-PQRS-TVWX-YZ01-2345-678'")]         // кавычка
    public void Normalize_RejectsNonKeys(string? raw) => Assert.Null(InboxKeyRules.Normalize(raw));

    [Fact]
    public void Hash_IsLowerHexSha256_AndStable()
    {
        var h = InboxKeyRules.Hash("ABCDEFGHJKMNPQRSTVWXYZ0123456789");
        Assert.Equal(64, h.Length);
        Assert.Matches("^[0-9a-f]{64}$", h);
        Assert.Equal(h, InboxKeyRules.Hash("ABCDEFGHJKMNPQRSTVWXYZ0123456789"));
        Assert.NotEqual(h, InboxKeyRules.Hash("ABCDEFGHJKMNPQRSTVWXYZ0123456788"));
    }

    [Fact]
    public void HashEquals_OnlyExactMatch()
    {
        var a = InboxKeyRules.Hash("ABCDEFGHJKMNPQRSTVWXYZ0123456789");
        var b = InboxKeyRules.Hash("ABCDEFGHJKMNPQRSTVWXYZ0123456788");
        Assert.True(InboxKeyRules.HashEquals(a, a));
        Assert.False(InboxKeyRules.HashEquals(a, b));
        Assert.False(InboxKeyRules.HashEquals("", a));
    }
}
