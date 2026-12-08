using System;
using System.Text;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Parsing.Parsers.Loglig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Общий стартовый лист дня loglig («SL», 08.12.2026): разбор ответа и правило «изменился ли посев».
/// </summary>
public class LogligStartListSheetTests
{
    private static readonly DateOnly Day = new(2026, 12, 10);

    /// <summary>PDF с текстом; <paramref name="title"/> меняет только Info — как CreationDate у loglig.</summary>
    private static byte[] Pdf(string text, string title)
    {
        var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Title = title;
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        page.AddText(text, 12, new UglyToad.PdfPig.Core.PdfPoint(25, 700), font);
        return builder.Build();
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n")]
    public void Read_EmptyBody_IsNoSeed(string body)
    {
        var sheet = LogligStartListSheet.Read(Day, Encoding.ASCII.GetBytes(body));

        Assert.True(sheet.Empty);
        Assert.Null(sheet.Fingerprint);
        Assert.Equal(Day, sheet.Day);
    }

    [Fact]
    public void Read_NotPdf_Throws()
    {
        // Например, страница ошибки вместо файла: «пусто» тут было бы враньём.
        Assert.Throws<InvalidOperationException>(() =>
            LogligStartListSheet.Read(Day, Encoding.UTF8.GetBytes("<html>error</html>")));
    }

    [Fact]
    public void Read_SameTextDifferentInfo_SameFingerprint()
    {
        var a = LogligStartListSheet.Read(Day, Pdf("Heat 1 Lane 4 Cohen 00:42.10", "made 10:00"));
        var b = LogligStartListSheet.Read(Day, Pdf("Heat 1 Lane 4 Cohen 00:42.10", "made 13:00"));

        Assert.False(a.Empty);
        Assert.Equal(a.Fingerprint, b.Fingerprint);
    }

    [Fact]
    public void Read_LaneChanged_FingerprintChanges()
    {
        var a = LogligStartListSheet.Read(Day, Pdf("Heat 1 Lane 4 Cohen 00:42.10", "t"));
        var b = LogligStartListSheet.Read(Day, Pdf("Heat 1 Lane 5 Cohen 00:42.10", "t"));

        Assert.NotEqual(a.Fingerprint, b.Fingerprint);
    }

    // ── StartListSheetRules ──────────────────────────────────────────────────

    [Fact]
    public void Combine_AllDaysEmpty_IsAllEmpty_AndSecondDaySeededChangesHash()
    {
        var d2 = Day.AddDays(1);
        var empty = StartListSheetRules.Combine([new(Day, true, null), new(d2, true, null)]);
        var seeded = StartListSheetRules.Combine([new(Day, true, null), new(d2, false, "F")]);

        Assert.True(empty.AllEmpty);
        Assert.False(seeded.AllEmpty);
        Assert.NotEqual(empty.Hash, seeded.Hash);
    }

    [Fact]
    public void Combine_OrderOfDaysDoesNotMatter()
    {
        var d2 = Day.AddDays(1);
        LogligStartListSheetDto a = new(Day, false, "A"), b = new(d2, false, "B");

        Assert.Equal(StartListSheetRules.Combine([a, b]).Hash, StartListSheetRules.Combine([b, a]).Hash);
    }

    [Theory]
    [InlineData(StartListPullStatus.Ok, "H", true)]
    [InlineData(StartListPullStatus.Ok, "h", true)]
    [InlineData(StartListPullStatus.Ok, "X", false)]
    [InlineData(StartListPullStatus.Ok, null, false)]          // забор кнопкой — отпечатка нет
    [InlineData(StartListPullStatus.Partial, "H", false)]      // часть заплывов не сверена
    [InlineData(StartListPullStatus.Empty, "H", false)]
    public void IsUnchanged_OnlyAfterOkWithSameHash(string status, string? lastHash, bool expected) =>
        Assert.Equal(expected, StartListSheetRules.IsUnchanged(status, lastHash, "H"));

    [Fact]
    public void Days_FromProgramme_UntimedEventFallsBackToDateStart()
    {
        var start = new DateTime(2026, 12, 10);
        LogligDisciplineGridRowDto Ev(int id, DateTime? at) =>
            new(id, id, "", "", "freestyle", "50", "male", "10", false, null, at, 0, 0);

        var days = StartListSheetRules.Days(
            [Ev(1, new DateTime(2026, 12, 11, 9, 0, 0)), Ev(2, null), Ev(3, new DateTime(2026, 12, 10, 17, 0, 0))],
            s => s, start);

        Assert.Equal([new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 11)], days);
    }
}
