using System.Collections.Generic;
using System.Linq;
using Swimm.Domain;
using Swimm.Parsing.Parsers.IsrOrg;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Регресс И-73: перепроплыв «100 פרפר - Swim off».
///
/// Реальный протокол «אליפות ישראל arena … חורף 2024» (compID 469, стр. 181, 24/02/2024): две
/// пловчихи проплыли утренние 100 баттерфляем за одинаковые 01:10.35, и место разыграли
/// отдельным заплывом. Заголовок без пола и возраста, хвост латиницей — его не брал ни один
/// шаблон, и обе строки дописались в стоявшую перед ним мужскую эстафету 4X100 комплексом
/// (дистанция 4X100, пол male, места 1 и 2). В админке — «Эстафетная дистанция у личного
/// результата» и «пол против карточки».
///
/// Строки ниже — сырой текст страниц (до RTL-реверса), как его отдаёт PdfPig.
/// </summary>
public class IsrOrgCompetitionParserSwimOffHeaderTests
{
    private const string Title = "2024 ףרוח םירגובו רעונל arena לארשי תופילא";
    private const string Range = "24/02/2024 - 20/02/2024";
    private const string TableHeader =
        "ימואלניב דוקינ האצות ןודעומ הדיל תנש יטרפ םש החפשמ םש לולסמ הצקמ םוקימ";

    private static readonly string[] RelayPage =
    {
        Title, Range, "תואצות",
        "13-99 םירבג - םיחילש ברועמ 4X100",
        "18:30 24/02/2024",
        "1 םוקימ 03:45.10 הינתנ ןיפלוד לעופה 4 1",
    };

    private static readonly string[] SwimOffPage =
    {
        Title, Range, "תואצות",
        "Swim off - רפרפ 100",
        "12:41 24/02/2024",
        TableHeader,
        "534 01:08.37 ןורשה דוה ינוריע לעופה 2006 יליג דקש 4 1 1",
        "465 01:11.59 הינתנ ןיפלוד לעופה 2010 היל ץיבלבא 5 1 2",
    };

    private static List<IsrOrgCompetitionResult> Parse() =>
        IsrOrgCompetitionParser.ParseLines(new List<string[]> { RelayPage, SwimOffPage }, "HE").ToList();

    [Fact]
    public void SwimOffHeader_StartsOwnIndividualEvent_NotAppendedToRelay()
    {
        var events = Parse();

        var swimOff = events.SingleOrDefault(e => e.EventStyleLen == "100");
        Assert.NotNull(swimOff);
        Assert.Equal("butterfly", swimOff!.EventStyleName);
        Assert.Equal(2, swimOff.Results.Count);
        Assert.Contains(swimOff.Results, r => r.Time == "01:08.37");
        Assert.Contains(swimOff.Results, r => r.Time == "01:11.59");

        var relay = events.Single(e => e.EventStyleLen == "4X100");
        Assert.DoesNotContain(relay.Results, r => r.Time is "01:08.37" or "01:11.59");
    }

    [Fact]
    public void SwimOffHeader_FlaggedNoGenderNoAge_DateFromOwnHeader()
    {
        var swimOff = Parse().Single(e => e.EventStyleLen == "100");

        Assert.True(swimOff.IsSwimOff);
        // Пол и возраст не выдумываем — импорт возьмёт их с пловца (как у «שומרי שבת»).
        Assert.Equal("none", swimOff.EventStyleGender);
        Assert.Equal(string.Empty, swimOff.EventStyleAge);
        Assert.Equal("24/02/2024", swimOff.Date);
    }

    [Fact]
    public void SwimOff_GetsExtraHeatType_RelayUntouched()
    {
        var events = Parse();
        var types = IsrOrgParser.AssignHeatTypes(events);

        var swimOffIdx = events.FindIndex(e => e.EventStyleLen == "100");
        var relayIdx = events.FindIndex(e => e.EventStyleLen == "4X100");
        Assert.Equal(HeatTypes.Extra, types[swimOffIdx]);   // мест и очков не даёт
        Assert.Null(types[relayIdx]);
    }

    [Fact]
    public void TwoSwimOffsSameDay_BothExtra_NotPairedAsPrelimFinal()
    {
        var page2 = SwimOffPage.Take(5).Concat(new[]
        {
            "500 01:00.00 הינתנ ןיפלוד לעופה 2008 ינד יול 4 1 1",
        }).ToArray();
        var events = IsrOrgCompetitionParser.ParseLines(
            new List<string[]> { SwimOffPage, page2 }, "HE").ToList();
        var types = IsrOrgParser.AssignHeatTypes(events);

        Assert.Equal(2, events.Count(e => e.IsSwimOff));
        Assert.All(Enumerable.Range(0, events.Count).Where(i => events[i].IsSwimOff),
            i => Assert.Equal(HeatTypes.Extra, types[i]));
    }

    // Сырые строки заголовка: HE — в визуальном порядке PdfPig, EN — как есть.
    [Theory]
    [InlineData("Swim off - רפרפ 100", "HE")]
    [InlineData("Swim-off - רפרפ 100", "HE")]
    [InlineData("100m Butterfly - Swim off", "EN")]
    [InlineData("100m Butterfly - Swim-off", "EN")]
    public void SwimOffHeader_RecognizedInBothLanguages(string rawHeader, string language)
    {
        var events = IsrOrgCompetitionParser.ParseLines(new List<string[]>
        {
            new[] { Title, Range, rawHeader, "12:41 24/02/2024" },
        }, language).ToList();

        var swimOff = Assert.Single(events, e => e.IsSwimOff);
        Assert.Equal("butterfly", swimOff.EventStyleName);
        Assert.Equal("100", swimOff.EventStyleLen);
        Assert.Equal("none", swimOff.EventStyleGender);
        Assert.Equal(string.Empty, swimOff.EventStyleAge);
    }

    [Fact]
    public void RegularHeader_NotSwimOff()
    {
        var events = IsrOrgCompetitionParser.ParseLines(new List<string[]>
        {
            new[] { Title, Range, "16-99 םישנ - רפרפ 100", "10:00 21/02/2024" },
        }, "HE").ToList();

        Assert.DoesNotContain(events, e => e.IsSwimOff);
    }
}
