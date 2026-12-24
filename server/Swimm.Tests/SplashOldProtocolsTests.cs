using Swimm.Parsing.Parsers.SplashMeetManager;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Протоколы Splash 2015–2018 годов: в шапке таблицы другие слова или нет части колонок, год рождения
/// из двух цифр, запятая в имени, место слитно с командой. Раскладка — с настоящих файлов, фамилии
/// и команды выдуманы.
/// </summary>
public class SplashOldProtocolsTests
{
    private static SplashCell C(double x, string text, bool bold = false) => new(x, text, bold);

    private static SplashLine L(double y, params SplashCell[] cells) => new(y, cells);

    private static SplashMeet Parse(params SplashLine[] lines) => ParsePages(lines);

    private static SplashMeet ParsePages(params SplashLine[][] pages) =>
        new SplashResultsParser().Parse(pages.Select((p, i) => new SplashPage(i + 1, p)).ToList());

    private static SplashLine Swims(int n = 1) =>
        L(760, C(43, $"Дистанция {n}, Девочки, 50m Вольный стиль, 10 - 11 лет"));

    private static SplashLine Relay(int n = 2) =>
        L(760, C(43, $"Дистанция {n}, Девочки, 4 x 50m Вольный стиль, 10 - 11 лет"));

    private static SplashLine Date(string d = "05.11.2016") => L(748, C(43, d), C(500, "Результаты"));

    // ── шапка таблицы ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void ClubAndTime_InsteadOfTeamAndResult()
    {
        var meet = Parse(Swims(), Date("21.01.2017"),
            L(737, C(39, "Место"), C(68, "Фамилия Имя"), C(198, "г/р"), C(230, "разряд"), C(284, "Клуб"), C(459, "Время"),
                C(497, "Очки"), C(524, "Квалификация")),
            L(720, C(50, "1."), C(68, "ПЕРВАЯ Анна"), C(198, "2005"), C(230, "II"), C(284, "Волна, Тестоград"),
                C(462, "31.81", true), C(524, "I ю")));

        var r = Assert.Single(Assert.Single(meet.Events).Results);
        Assert.Equal((1, "ПЕРВАЯ", "Анна", 2005, "II", "Волна, Тестоград", "31.81", "Iюн"),
            (r.Place, r.LastName, r.FirstName, r.BirthYear, r.EntryRank, r.Team, r.Time, r.AchievedRank));
        Assert.Empty(meet.Unparsed);
        Assert.Empty(meet.Warnings);
    }

    [Fact]
    public void HeaderWithoutNameAndTeam_ColumnsComeFromRows_YearHasTwoDigits()
    {
        var meet = Parse(Swims(), Date("03.11.2018"),
            L(737, C(39, "Место"), C(226, "Год рождения"), C(472, "Время")),
            L(721, C(50, "1."), C(68, "ПЕРВАЯ Анна"), C(226, "07"), C(252, "BLR"), C(287, "Волна Тестоград"),
                C(465, "32.77", true), C(524, "45,00")),
            L(705, C(50, "2."), C(68, "ВТОРАЯ Ольга"), C(226, "08"), C(287, "Проба"), C(465, "33.04", true), C(524, "-")));

        var results = Assert.Single(meet.Events).Results;
        Assert.Equal([2007, 2008], results.Select(r => r.BirthYear));
        Assert.Equal(["Волна Тестоград", "Проба"], results.Select(r => r.Team));
        Assert.Equal(45m, results[0].Points);
        Assert.Empty(meet.Unparsed);
    }

    /// <summary>На странице с одной строкой колонки брать не по чему — берём их со страницы с такой же шапкой.</summary>
    [Fact]
    public void ColumnsWithoutTitle_AreRememberedBetweenPages()
    {
        var header = L(737, C(39, "Место"), C(226, "Год рождения"), C(472, "Время"));
        var meet = ParsePages(
            [
                Swims(), Date(), header,
                L(721, C(50, "1."), C(68, "ПЕРВАЯ Анна"), C(226, "2005"), C(287, "Волна"), C(465, "32.77", true)),
                L(705, C(50, "2."), C(68, "ВТОРАЯ Ольга"), C(226, "2006"), C(287, "Проба"), C(465, "33.04", true)),
            ],
            [
                Swims(3), Date(), header,
                L(721, C(48, "DNS"), C(68, "ТРЕТЬЯ Вера"), C(226, "2005"), C(287, "Волна")),
            ]);

        var r = Assert.Single(meet.Events[^1].Results);
        Assert.Equal(("DNS", "ТРЕТЬЯ", 2005, "Волна"), (r.Status, r.LastName, r.BirthYear, r.Team));
        Assert.Empty(meet.Unparsed);
    }

    // ── строка результата ───────────────────────────────────────────────────────────────────

    /// <summary>«1.ПЕРВЫЙ, Глеб» одной ячейкой, г/р без заголовка, очки FINA и юношеский разряд прописными.</summary>
    [Fact]
    public void PlaceGluedToName_CommaInName()
    {
        var meet = Parse(Swims(), Date("06.05.2016"),
            L(737, C(44, "Место"), C(68, "Фамилия Имя"), C(277, "Клуб"), C(431, "Время"), C(464, "Очки FINA"), C(534, "Очки")),
            L(721, C(60, "1.ПЕРВАЯ, Анна"), C(201, "2003"), C(242, "1юн"), C(277, "Волна"), C(432, "37.37", true),
                C(486, "351"), C(507, "II ЮН"), C(550, "-")),
            L(705, C(47, "DSQВТОРАЯ, Ольга"), C(201, "2003"), C(242, "I"), C(277, "Проба"), C(507, "II"), C(550, "-")));

        var results = Assert.Single(meet.Events).Results;
        Assert.Equal((1, "ПЕРВАЯ", "Анна", 351, "IIюн"),
            (results[0].Place, results[0].LastName, results[0].FirstName, results[0].WaPoints, results[0].AchievedRank));
        Assert.Equal(("DSQ", "ВТОРАЯ", "Проба"), (results[1].Status, results[1].LastName, results[1].Team));
        Assert.Empty(meet.Unparsed);
        Assert.Empty(meet.Warnings);
        Assert.Empty(SplashMeetCheck.Run(meet).Findings.Where(f => f.Check != "version"));
    }

    [Fact]
    public void YearGluedToLongName_AndQualifierWithRank()
    {
        var meet = Parse(Swims(), Date("23.01.2016"),
            L(737, C(39, "Место"), C(68, "Фамилия Имя"), C(203, "г/р"), C(234, "разряд"), C(285, "Клуб"), C(449, "Время")),
            L(721, C(50, "1."), C(68, "ДЛИННОФАМИЛЬНАЯ, Елизавета2004"), C(234, "I"), C(285, "Волна"), C(449, "31.81", true),
                C(512, "A II")));

        var r = Assert.Single(Assert.Single(meet.Events).Results);
        Assert.Equal(("ДЛИННОФАМИЛЬНАЯ", "Елизавета", 2004), (r.LastName, r.FirstName, r.BirthYear));
        Assert.Equal(("A", "II"), (r.Qualifier, r.AchievedRank));
        Assert.Empty(meet.Unparsed);
    }

    [Fact]
    public void Relay_PlaceGluedToTeam()
    {
        var meet = Parse(Relay(), Date("07.05.2016"),
            L(737, C(44, "Место"), C(277, "Клуб"), C(431, "Время"), C(464, "Очки FINA")),
            L(721, C(60, "1.Волна"), C(277, "Волна"), C(424, "2:05.10", true), C(486, "400")));

        var r = Assert.Single(Assert.Single(meet.Events).Relays);
        Assert.Equal((1, "Волна", "2:05.10"), (r.Place, r.Team, r.Time));
        Assert.Empty(meet.Unparsed);
    }

    /// <summary>«RC» отдельной строкой под командой — рекорд этой команды.</summary>
    [Fact]
    public void Relay_RecordMarkOnItsOwnLine()
    {
        var meet = Parse(Relay(), Date("31.10.2015"),
            L(737, C(44, "Место"), C(277, "Клуб"), C(431, "Время")),
            L(721, C(55, "1."), C(68, "Волна"), C(277, "Волна"), C(424, "2:05.10", true)),
            L(711, C(511, "RC")));

        Assert.True(Assert.Single(Assert.Single(meet.Events).Relays).SeriesRecord);
        Assert.Empty(meet.Unparsed);
    }

    // ── служебные строки ────────────────────────────────────────────────────────────────────

    [Fact]
    public void RunningTitlesAndStandards_AreNotResults()
    {
        SplashLine[] Page(int n, string name) =>
        [
            L(800, C(43, "Пробный турнир по плаванию")), L(790, C(43, "Тестоград, 24 - 25 января 2015")),
            Swims(n), Date("24.01.2015"), L(742, C(43, "Норматив II разряд 9 +: 40.25")),
            L(737, C(39, "Место"), C(68, "Фамилия Имя"), C(203, "г/р"), C(285, "Клуб"), C(449, "Время")),
            L(721, C(50, "1."), C(68, name), C(203, "2004"), C(285, "Волна"), C(449, "31.81", true)),
            L(711, C(511, "RC")),
        ];

        var meet = ParsePages(Page(1, "ПЕРВАЯ Анна"), Page(2, "ВТОРАЯ Ольга"), Page(3, "ТРЕТЬЯ Вера"));

        Assert.Equal(3, meet.Events.Count);
        Assert.All(meet.Events, e => Assert.True(Assert.Single(e.Results).SeriesRecord));
        Assert.Empty(meet.Unparsed);
    }

    /// <summary>В подвале Рузы 2017 длины бассейна нет, но отсечка на 25-м метре бывает только в 25-метровом.</summary>
    [Fact]
    public void PoolLength_FromSplits()
    {
        var header = L(737, C(26, "Место"), C(55, "Фамилия Имя"), C(222, "г/р"), C(298, "Команда"), C(480, "Время"), C(548, "Очки"));
        var row = L(721, C(37, "1."), C(55, "ПЕРВАЯ Анна"), C(222, "2006"), C(298, "Волна"), C(482, "30.65", true));

        Assert.Null(Parse(Swims(), Date(), header, row).PoolLengthMeters);
        Assert.Equal(25, Parse(Swims(), Date(), header, row,
            L(710, C(82, "25m:"), C(120, "15.25"), C(158, "15.25"), C(200, "50m:"), C(237, "30.65"), C(275, "15.40")))
            .PoolLengthMeters);
    }

    /// <summary>Своего подвала нет: последняя строка таблицы стоит вплотную к строке программы и теряться не должна.</summary>
    [Fact]
    public void LastRowNextToProgramLine_IsKept()
    {
        var meet = Parse(Swims(), Date("18.03.2017"),
            L(120, C(26, "Место"), C(55, "Фамилия Имя"), C(222, "г/р"), C(298, "Команда"), C(480, "Время"), C(548, "Очки")),
            L(106, C(37, "1."), C(55, "ПЕРВАЯ Анна"), C(222, "2006"), C(298, "Волна"), C(482, "30.64", true)),
            L(97, C(82, "25m:"), C(120, "15.27"), C(158, "15.27"), C(200, "50m:"), C(237, "30.64"), C(275, "15.37")),
            L(78, C(28, "Splash Meet Manager 11, 11.47828"), C(239, "Registered to Test"), C(470, "18.03.2017 15:17 - Страница 1")));

        var r = Assert.Single(Assert.Single(meet.Events).Results);
        Assert.Equal(2, r.Splits.Count);
        Assert.Equal("11.47828", meet.SplashVersion);
        Assert.Empty(meet.Unparsed);
    }
}
