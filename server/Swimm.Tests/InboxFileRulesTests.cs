using Swimm.Application.Inbox;
using Xunit;

namespace Swimm.Tests;

/// <summary>Лимиты на файл из папки Azure (docs/plans/azure-inbox-plan.md §1, И1).</summary>
public class InboxFileRulesTests
{
    [Fact]
    public void Size_Exactly20Mb_IsAllowed() => Assert.Null(InboxFileRules.RejectBySize(20L * 1024 * 1024));

    [Fact]
    public void Size_OneByteOver20Mb_Rejected() =>
        Assert.Equal("больше 20 МБ", InboxFileRules.RejectBySize(20L * 1024 * 1024 + 1));

    [Fact]
    public void Size_Zero_RejectedAsEmpty() => Assert.Equal("пустой файл", InboxFileRules.RejectBySize(0));

    [Fact]
    public void Content_PdfSignature_Passes() =>
        Assert.Null(InboxFileRules.RejectByContent("%PDF-1.7\n..."u8));

    [Fact]
    public void Content_NotPdf_Rejected() =>
        Assert.Equal("не PDF", InboxFileRules.RejectByContent("PK\u0003\u0004zip"u8));

    [Fact]
    public void Content_ShorterThanSignature_Rejected() =>
        Assert.Equal("не PDF", InboxFileRules.RejectByContent("%PDF"u8));

    [Fact]
    public void Content_Empty_Rejected() =>
        Assert.Equal("пустой файл", InboxFileRules.RejectByContent(ReadOnlySpan<byte>.Empty));
}
