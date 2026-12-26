using Swimm.Parsing.Parsers.SplashMeetManager;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Итоговый протокол Splash Meet Manager (docs/plans/swim4you-parser-plan.md, шаг 1).
/// Фикстуры синтетические — страницы собраны из ячеек с координатами, фамилии выдуманы:
/// настоящие протоколы в репозиторий не кладём (в них имена и даты рождения детей).
/// Координаты взяты с настоящих файлов, чтобы раскладка колонок была как в жизни.
/// Прогон на настоящих образцах — <see cref="SplashRealSamplesTests"/>.
/// </summary>
public class SplashResultsParserTests
{
    private static SplashCell C(double x, string text, bool bold = false) => new(x, text, bold);

    private static SplashLine L(double y, params SplashCell[] cells) => new(y, cells);

    private static SplashMeet Parse(params SplashLine[] lines) =>
        new SplashResultsParser().Parse([new SplashPage(1, lines)]);

    private static readonly SplashLine[] Footer =
    [
        L(98, C(28, "ЦВВС «Тестовая Волна» , 25 метров"), C(271, "https://example.test/"), C(443, "Система электронной регистрации времени")),
        L(88, C(28, "г. Тестоград, 25-26 января 2020 г."), C(515, "OMEGA ARES 21")),
        L(72, C(28, "Splash Meet Manager, 11.62141"), C(247, "Registered to Test"), C(464, "26.01.2020 17:35 - Страница 1")),
    ];

    // ── раскладка 2020: год рождения, код региона после команды ─────────────────────────────

    private static readonly SplashLine Header2020 =
        L(718, C(25, "Место"), C(50, "Фамилия, Имя"), C(183, "г/р"), C(242, "Команда"), C(436, "R.T."), C(459, "Результат"));

    private static SplashLine Row2020(double y, string? place, string name, string time, string points = "60,00") =>
        L(y, [
            .. place is null ? Array.Empty<SplashCell>() : [C(37, place)],
            C(50, name), C(183, "2008"), C(215, "II"), C(242, "СШ \"Проба\" Тестоград"), C(396, "ТСТ"),
            C(426, "+0,66"), C(469, time, bold: true), C(500, "II"), C(533, points),
        ]);

    [Fact]
    public void ReactionGluedToTeam_IsNotPartOfClubName()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девушки 11-12 лет")),
            L(743, C(28, "25.01.2020"), C(509, "Результаты")),
            Header2020,
            L(704, C(37, "1."), C(50, "ПЕРВАЯ Анна"), C(183, "2008"), C(215, "II"),
                C(242, "СШОР по плаванию г. Тестоград+0,69"), C(469, "31.81", bold: true), C(533, "60,00")),
            .. Footer,
        ]);

        var r = Assert.Single(Assert.Single(meet.Events).Results);
        Assert.Equal("СШОР по плаванию г. Тестоград", r.Team);
        Assert.Equal(0.69m, r.ReactionTime);
        Assert.Equal(3181, r.TimeCentis);
    }

    [Fact]
    public void Event_Header_Footer_AndPlainRow()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девушки 11-12 лет")),
            L(743, C(28, "25.01.2020"), C(509, "Результаты")),
            Header2020,
            Row2020(704, "1.", "ПЕРВАЯ Анна", "31.81"),
            .. Footer,
        ]);

        Assert.Equal("11.62141", meet.SplashVersion);
        Assert.Equal(25, meet.PoolLengthMeters);
        Assert.Equal("ЦВВС «Тестовая Волна» , 25 метров", meet.Venue);
        Assert.Equal("г. Тестоград, 25-26 января 2020 г.", meet.PlaceAndDates);
        Assert.Equal("OMEGA ARES 21", meet.Timing);

        var ev = Assert.Single(meet.Events);
        Assert.Equal((1, "Девочки", 50, "Баттерфляй", "Девушки 11-12 лет"),
            (ev.Number, ev.Gender, ev.DistanceMeters, ev.Stroke, ev.AgeGroup));
        Assert.False(ev.IsRelay);
        Assert.Equal(new DateOnly(2020, 1, 25), ev.Date);
        Assert.Null(ev.Round);

        var r = Assert.Single(ev.Results);
        Assert.Equal(1, r.Place);
        Assert.Equal(("ПЕРВАЯ", "Анна"), (r.LastName, r.FirstName));
        Assert.Equal(2008, r.BirthYear);
        Assert.Null(r.BirthDate);
        Assert.Equal("II", r.EntryRank);
        Assert.Equal("СШ \"Проба\" Тестоград", r.Team);
        Assert.Equal("ТСТ", r.RegionCode);
        Assert.Equal(0.66m, r.ReactionTime);
        Assert.Equal(("31.81", 3181), (r.Time, r.TimeCentis));
        Assert.Equal("II", r.AchievedRank);
        Assert.Equal(60m, r.Points);
        Assert.Empty(meet.Unparsed);
        Assert.Empty(meet.Warnings);
    }

    /// <summary>
    /// Вопрос из §4 плана: строка результата без номера места — делёж. Splash печатает номер
    /// только у первого из пловцов с одинаковым временем, следующий номер идёт с пропуском.
    /// </summary>
    [Fact]
    public void RowWithoutPlace_SharesPlaceOfRowAbove()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 2"), C(233, "Мальчики, 50m Баттерфляй"), C(483, "Юноши 11-12 лет")),
            Header2020,
            Row2020(547, "15.", "ПЕРВЫЙ Глеб", "31.67", "12,00"),
            Row2020(536, null, "ВТОРОЙ Артём", "31.67", "12,00"),
            Row2020(524, "17.", "ТРЕТИЙ Матвей", "31.71", "9,00"),
        ]);

        var rows = meet.Events[0].Results;
        Assert.Equal([15, 15, 17], rows.Select(r => r.Place));
        Assert.Equal([true, true, false], rows.Select(r => r.PlaceShared));
        Assert.Equal("ВТОРОЙ", rows[1].LastName);
        Assert.Empty(meet.Warnings);
    }

    /// <summary>Казань 2024: номера нет, а время на 0,01 хуже строки выше. Место ставим то же, случай выписываем.</summary>
    [Fact]
    public void RowWithoutPlace_DifferentTime_IsFlagged()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 2"), C(233, "Мальчики, 50m Баттерфляй"), C(483, "Юноши 11-12 лет")),
            Header2020,
            Row2020(547, "7.", "ПЕРВЫЙ Глеб", "35.08"),
            Row2020(536, null, "ВТОРОЙ Артём", "35.09"),
        ]);

        Assert.Equal(7, meet.Events[0].Results[1].Place);
        Assert.Contains("35.08 / 35.09", Assert.Single(meet.Warnings).Reason);
    }

    [Fact]
    public void Statuses_Dsq_Dns_Exh()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девушки 11-12 лет")),
            Header2020,
            L(718, C(25, "DSQ"), C(50, "ПЕРВАЯ Таисия"), C(183, "2009"), C(215, "Iюн"), C(242, "СШОР \"Проба\""), C(396, "МОС"), C(500, "Iюн"), C(553, "-")),
            L(706, C(25, "DNS"), C(50, "ВТОРАЯ Майя"), C(183, "2008"), C(242, "СШ \"Проба\""), C(396, "СПБ"), C(553, "-")),
            L(694, C(25, "EXH"), C(50, "ТРЕТЬЯ Дана"), C(183, "2008"), C(215, "KAZ"), C(242, "Костанайская область"), C(426, "+0,70"), C(461, "1:10.25", bold: true), C(500, "I")),
        ]);

        var rows = meet.Events[0].Results;
        Assert.Equal(["DSQ", "DNS", "EXH"], rows.Select(r => r.Status));
        Assert.All(rows, r => Assert.Null(r.Place));
        Assert.Null(rows[0].Time);
        Assert.Equal("Iюн", rows[0].AchievedRank);
        Assert.Null(rows[1].EntryRank);
        // У иностранца вне конкурса на месте разряда стоит код страны.
        Assert.Equal("KAZ", rows[2].RegionCode);
        Assert.Equal(7025, rows[2].TimeCentis);
        Assert.Empty(meet.Warnings);
    }

    // ── отсечки ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Splits_ReadByLabel_SortedByDistance_LastEqualsTime()
    {
        // У 100 м метки идут 25, 75 в первой строке и 50, 100 во второй.
        var meet = Parse([
            L(755, C(28, "Дистанция 3"), C(211, "Девочки, 100m Комплексное плавание"), C(462, "Девушки (11-12 лет)")),
            Header2020,
            Row2020(701, "1.", "ПЕРВАЯ Рита", "1:10.25"),
            L(692, C(91, "25m:"), C(127, "14.71"), C(164, "14.71"), C(320, "75m:"), C(357, "53.24"), C(394, "20.56")),
            L(683, C(91, "50m:"), C(127, "32.68"), C(164, "17.97"), C(320, "100m:"), C(357, "1:10.25"), C(394, "17.01")),
        ]);

        var r = meet.Events[0].Results[0];
        Assert.Equal([25, 50, 75, 100], r.Splits.Select(s => s.DistanceMeters));
        Assert.Equal(r.TimeCentis, r.Splits[^1].CumulativeCentis);
        Assert.Equal(("53.24", "20.56", 2056), (r.Splits[2].Cumulative, r.Splits[2].Lap, r.Splits[2].LapCentis));
    }

    /// <summary>Руза 2021/2022: у отсечки одно число — время отрезка. Итог досчитывается.</summary>
    [Fact]
    public void Splits_LapOnlyLayout_CumulativeIsComputed()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девушки 11-12 лет")),
            Header2020,
            Row2020(550, "14.", "ПЕРВАЯ Катя", "33.33"),
            L(541, C(76, "25m:"), C(118, "15.38"), C(155, "50m:"), C(198, "17.95")),
        ]);

        var splits = meet.Events[0].Results[0].Splits;
        Assert.Equal(["15.38", "17.95"], splits.Select(s => s.Lap));
        Assert.Equal(["15.38", "33.33"], splits.Select(s => s.Cumulative));
        Assert.Equal(3333, splits[1].CumulativeCentis);
    }

    // ── раскладка 2025: полная дата, код перед командой, очки WA, «РС», слипания ────────────

    private static readonly SplashLine Header2025 =
        L(713, C(34, "МестоФамилия, Имя"), C(175, "д/р"), C(264, "Команда"), C(410, "R.T."), C(450, "Рез-т"), C(493, "Очки WA /"), C(539, "МВЧ"));

    [Fact]
    public void Layout2025_FullBirthDate_CodeBeforeTeam_WaPoints_SeriesRecord_Subgroups()
    {
        var meet = Parse([
            L(753, C(43, "Дистанция 1"), C(239, "Девочки, 50m Баттерфляй"), C(511, "9 - 15 лет")),
            L(741, C(43, "18.10.2025 - 10:00"), C(501, "Результаты")),
            L(729, C(43, "Очки: AQUA 2025")),
            Header2025,
            L(698, C(43, "Девушки (9-10 лет)")),
            // место слиплось с фамилией; разряд латинской «l» и с точкой
            L(682, C(46, "1.ПЕРВАЯ Алиса"), C(175, "21.03.2015"), C(219, "lюн."), C(239, "СВРД"), C(264, "СШ \"Проба\", Тестоград"),
                C(403, "+0,75"), C(446, "35.53", bold: true), C(471, "РСlll"), C(514, "305"), C(550, "-")),
            L(660, C(46, "2."), C(55, "ВТОРАЯ-ДВОЙНАЯ В."), C(175, "15.06.2015"), C(219, "ll"), C(239, "Н-Н"), C(264, "СШ ДС \"Проба\""),
                C(446, "35.87", bold: true), C(471, "кмс"), C(514, "297"), C(533, "52,00")),
            L(640, C(43, "Девушки (11-13 лет)")),
            // «II» порвано кернингом на две ячейки
            L(620, C(46, "1."), C(55, "ТРЕТЬЯ Ксения"), C(175, "03.08.2012"), C(219, "I"), C(239, "СПБ"), C(264, "СК \"Проба\""),
                C(446, "31.01", bold: true), C(471, "I"), C(472.1, "I"), C(514, "460"), C(533, "41,00")),
        ]);

        var ev = Assert.Single(meet.Events);
        Assert.Equal("9 - 15 лет", ev.AgeGroup);
        Assert.Equal("10:00", ev.StartTime);
        Assert.Equal("AQUA 2025", ev.PointsSystem);

        var a = ev.Results[0];
        Assert.Equal((1, "ПЕРВАЯ", "Алиса"), (a.Place, a.LastName, a.FirstName));
        Assert.Equal(new DateOnly(2015, 3, 21), a.BirthDate);
        Assert.Equal(2015, a.BirthYear);
        Assert.Equal("Iюн", a.EntryRank);
        Assert.Equal("СВРД", a.RegionCode);
        Assert.Equal("СШ \"Проба\", Тестоград", a.Team);
        Assert.True(a.SeriesRecord);
        Assert.Equal("III", a.AchievedRank);
        Assert.Equal(305, a.WaPoints);
        Assert.Null(a.Points);
        Assert.Equal("Девушки (9-10 лет)", a.AgeSubgroup);

        var b = ev.Results[1];
        Assert.Equal(("ВТОРАЯ-ДВОЙНАЯ", "В."), (b.LastName, b.FirstName));
        Assert.Equal(("II", "Н-Н", "кмс"), (b.EntryRank, b.RegionCode, b.AchievedRank));
        Assert.False(b.SeriesRecord);
        Assert.Equal((297, 52m), (b.WaPoints, b.Points));

        var c = ev.Results[2];
        Assert.Equal("Девушки (11-13 лет)", c.AgeSubgroup);
        Assert.Equal(1, c.Place);          // в каждой подгруппе места свои
        Assert.Equal("II", c.AchievedRank);
        Assert.Empty(meet.Unparsed);
        Assert.Empty(meet.Warnings);
    }

    /// <summary>
    /// «Мэд Вейв Классик» 2026: колонка названа «очки», над таблицей «Очки: AQUA 2026» — это очки
    /// World Aquatics за заплыв, а не очки серии (их у Classic нет).
    /// </summary>
    [Fact]
    public void Classic2026_PlainPointsColumnUnderAquaLine_IsWaPoints()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девочки (9 лет)")),
            L(743, C(28, "19.12.2026"), C(509, "Результаты")),
            L(731, C(28, "Очки: AQUA 2026")),
            L(718, C(25, "место"), C(50, "фамилия, имя"), C(183, "дата рождения"), C(242, "команда"), C(459, "результат"), C(520, "очки")),
            L(704, C(37, "1."), C(50, "ПЕРВАЯ Анна"), C(183, "06.06.2017"), C(225, "III"), C(242, "СШ г. Тестоград"),
                C(469, "40.03", bold: true), C(500, "Iюн"), C(533, "227")),
            L(690, C(28, "EXH"), C(50, "ВТОРАЯ Ева"), C(183, "20.06.2017"), C(242, "УОР г. Проба"),
                C(469, "41.26", bold: true), C(500, "Iюн"), C(533, "207")),
        ]);

        var rows = Assert.Single(meet.Events).Results;
        Assert.Equal((227, (decimal?)null, "Iюн"), (rows[0].WaPoints, rows[0].Points, rows[0].AchievedRank));
        Assert.Equal((207, (decimal?)null), (rows[1].WaPoints, rows[1].Points));
        Assert.Empty(meet.Unparsed);
        Assert.Empty(meet.Warnings);
    }

    /// <summary>Без строки «Очки: …» та же колонка «очки» — очки серии Challenge, и целое число тоже.</summary>
    [Fact]
    public void Challenge_PlainPointsColumnWithoutSystemLine_StaysSeriesPoints()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девушки (12-13 лет)")),
            L(743, C(28, "05.12.2026"), C(509, "Результаты")),
            L(718, C(25, "место"), C(50, "фамилия, имя"), C(183, "дата рождения"), C(242, "команда"), C(459, "результат"), C(520, "очки")),
            L(704, C(37, "1."), C(50, "ПЕРВАЯ Анна"), C(183, "06.06.2013"), C(225, "III"), C(242, "СШ г. Тестоград"),
                C(469, "40.03", bold: true), C(500, "Iюн"), C(533, "60")),
        ]);

        var r = Assert.Single(Assert.Single(meet.Events).Results);
        Assert.Equal((60m, (int?)null), (r.Points, r.WaPoints));
    }

    /// <summary>Руза 2023: дата двумя цифрами года («02.12.23») — и у дистанции, и в строке рекорда.</summary>
    [Fact]
    public void Classic2023_TwoDigitYearDateLine_IsEventDate()
    {
        var meet = Parse([
            L(748, C(28, "Дистанция 1"), C(252, "Девочки, 50m Брасс"), C(449, "Год рождения 2011 - 2014")),
            L(736, C(28, "02.12.23"), C(515, "Результаты")),
            L(722, C(28, "РС 12"), C(197, "35.92"), C(228, "РЕКОРДОВА Анна"), C(362, "RUS"), C(405, "Тестоград"), C(536, "03.12.22")),
            L(681, C(28, "Очки: FINA 2023")),
            L(663, C(26, "Место"), C(50, "Фамилия Имя"), C(190, "г/р"), C(249, "Команда"), C(434, "R.T."), C(464, "Результат"), C(546, "Очки")),
            L(629, C(38, "1."), C(50, "ПЕРВАЯ Анна"), C(190, "2013"), C(217, "II"), C(249, "СШ \"Проба\" Тестоград"),
                C(425, "+0,76"), C(474, "38.75", bold: true), C(502, "II"), C(546, "432")),
        ]);

        Assert.Empty(meet.Unparsed);
        var ev = Assert.Single(meet.Events);
        Assert.Equal(new DateOnly(2023, 12, 2), ev.Date);
        Assert.Equal(new DateOnly(2022, 12, 3), Assert.Single(ev.Records).Date);
        Assert.Equal(432, Assert.Single(ev.Results).WaPoints);
    }

    /// <summary>СПб 2019: длина бассейна — в правой ячейке подвала, слева только город.</summary>
    [Fact]
    public void Footer_PoolLengthInRightCell_IsRead()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девушки 11-12 лет")),
            L(743, C(28, "22.06.2019"), C(509, "Результаты")),
            Header2020,
            Row2020(704, "1.", "ПЕРВАЯ Анна", "31.81"),
            L(99, C(28, "СК «Тестовая Волна»"), C(270, "https://example.test/"), C(507, "22-23 июня 2019 г.")),
            L(89, C(28, "г. Тестоград"), C(521, "Бассейн 50 м.")),
            L(74, C(28, "Splash Meet Manager, 11.59270"), C(250, "Registered to Test"), C(470, "23.06.2019 14:04 - Страница 1")),
        ]);

        Assert.Equal(50, meet.PoolLengthMeters);
    }

    /// <summary>Москва, 3 этап 2026: отметка рекорда одной буквой перед нормативом — «Ркмс», «РII».</summary>
    [Theory]
    [InlineData("Ркмс", "кмс")]
    [InlineData("РII", "II")]
    [InlineData("Рмс", "МС")]
    public void ShortRecordMarkBeforeRank_IsRecordAndRank(string cell, string rank)
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 24"), C(238, "Юноши, 200m Баттерфляй"), C(520, "14 - 18 лет")),
            L(742, C(28, "04.04.2026"), C(515, "Результаты")),
            L(730, C(28, "Очки: AQUA 2026")),
            L(712, C(26, "место"), C(53, "фамилия, имя"), C(193, "дата рождения"), C(284, "команда"), C(489, "результат"), C(564, "очки")),
            L(457, C(38, "1."), C(53, "ПЕРВЫЙ Глеб"), C(193, "23.08.2009"), C(252, "кмс"), C(284, "СК \"Проба\", г. Тестоград"),
                C(490, "2:07.48", bold: true), C(532, cell), C(564, "648")),
        ]);

        Assert.Empty(meet.Warnings);
        var r = Assert.Single(Assert.Single(meet.Events).Results);
        Assert.True(r.SeriesRecord);
        Assert.Equal((rank, 648), (r.AchievedRank, r.WaPoints));
    }

    /// <summary>Разряд «Р…» без норматива за буквой отметкой рекорда не считается.</summary>
    [Fact]
    public void ShortRecordMark_NeedsRankAfterIt() =>
        Assert.Null(SplashRank.ReadTail("Р648"));

    /// <summary>
    /// Москва 11.2024: очки и длинная фамилия напечатаны на 1,6 pt выше остальной строки —
    /// это одна строка таблицы, а не две.
    /// </summary>
    [Fact]
    public void Reader_CellsShiftedByLessThanTwoPoints_StayOnOneLine()
    {
        var page = new List<SplashGlyph>();
        page.AddRange(Word(537, 131.3, "333"));
        page.AddRange(Word(35, 129.7, "EXH"));
        page.AddRange(Word(461, 129.7, "1:22.06", bold: true));
        page.AddRange(Word(87, 120.6, "50m:"));

        var lines = SplashPageReader.Build([page])[0].Lines;

        Assert.Equal(2, lines.Count);
        Assert.Equal(["EXH", "1:22.06", "333"], lines[0].Cells.Select(c => c.Text));
    }

    /// <summary>«РСШОР» в названии команды — не отметка рекорда.</summary>
    [Fact]
    public void SeriesRecordMark_NotTakenFromTeamName()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девушки 11-12 лет")),
            Header2020,
            L(704, C(37, "1."), C(50, "ПЕРВАЯ Анна"), C(183, "2008"), C(215, "II"), C(242, "РСШОР \"Проба\" Тестоград"), C(396, "ТАТР"),
                C(469, "31.81", bold: true), C(500, "II"), C(533, "60,00")),
            // до 2024 года отметка латиницей — «RC»
            L(693, C(37, "2."), C(50, "ВТОРАЯ Анна"), C(183, "2009"), C(215, "II"), C(242, "СШ \"Проба\""), C(396, "МОС"),
                C(469, "32.00", bold: true), C(500, "RCI"), C(533, "52,00")),
        ]);

        var rows = meet.Events[0].Results;
        Assert.False(rows[0].SeriesRecord);
        Assert.Equal("РСШОР \"Проба\" Тестоград", rows[0].Team);
        Assert.True(rows[1].SeriesRecord);
        Assert.Equal("I", rows[1].AchievedRank);
    }

    // ── несколько страниц, раунды, рекорды над таблицей ──────────────────────────────────────

    [Fact]
    public void ContinuationPage_SameEvent_KeepsColumnsAndSubgroup()
    {
        var parser = new SplashResultsParser();
        var meet = parser.Parse([
            new SplashPage(1, [
                L(750, C(43, "Дистанция 1"), C(232, "Девочки, 50m Вольный стиль"), C(511, "9 - 13 лет")),
                L(738, C(43, "02.11.2024"), C(417, "Результаты Предварительный")),
                L(726, C(43, "Mad Wave Challenge 12"), C(197, "33.61"), C(228, "РЕКОРДНАЯ Вика"), C(362, "RUS"), C(405, "Брест (BLR)"), C(527, "05.11.2017")),
                Header2020,
                L(699, C(43, "Девушки (9-10 лет)")),
                Row2020(682, "1.", "ПЕРВАЯ Арина", "31.86"),
            ]),
            // Короткая шапка через запятую, шапки таблицы нет.
            new SplashPage(2, [
                L(760, C(43, "Дистанция 1, Девочки, 50m Вольный стиль, Предварительный, Девушки (9-10 лет)")),
                Row2020(725, "2.", "ВТОРАЯ Соня", "31.95", "52,00"),
            ]),
        ]);

        var ev = Assert.Single(meet.Events);
        Assert.Equal("Предварительный", ev.Round);
        var rec = Assert.Single(ev.Records);
        Assert.Equal(("Mad Wave Challenge 12", 3361, "РЕКОРДНАЯ Вика", "RUS", "Брест (BLR)"),
            (rec.Label, rec.TimeCentis, rec.Holder, rec.Code, rec.Place));
        Assert.Equal(new DateOnly(2017, 11, 5), rec.Date);

        Assert.Equal([1, 2], ev.Results.Select(r => r.Place));
        Assert.Equal([1, 2], ev.Results.Select(r => r.Page));
        Assert.All(ev.Results, r => Assert.Equal("Девушки (9-10 лет)", r.AgeSubgroup));
        Assert.Empty(meet.Unparsed);
    }

    /// <summary>2026: у одного номера дистанции несколько возрастных групп, у каждой своя шапка и свои места.</summary>
    [Fact]
    public void SameEventNumber_DifferentAgeGroupOrRound_AreSeparateEvents()
    {
        var meet = Parse([
            L(701, C(14, "Дистанция 1"), C(232, "Девочки, 50m Баттерфляй"), C(498, "Девочки (9 лет)")),
            Header2020,
            Row2020(634, "1.", "ПЕРВАЯ Тая", "39.88"),
            L(600, C(14, "Дистанция 1"), C(232, "Девочки, 50m Баттерфляй"), C(476, "Девушки (10-11 лет)")),
            Header2020,
            Row2020(560, "1.", "ВТОРАЯ Варя", "30.72"),
            L(520, C(14, "Дистанция 1"), C(232, "Девочки, 50m Баттерфляй"), C(476, "Девушки (10-11 лет)")),
            L(510, C(14, "04.10.2026"), C(447, "Результаты Финальный")),
            Header2020,
            Row2020(480, "1.", "ВТОРАЯ Варя", "30.50"),
        ]);

        Assert.Equal(3, meet.Events.Count);
        Assert.Equal(["Девочки (9 лет)", "Девушки (10-11 лет)", "Девушки (10-11 лет)"], meet.Events.Select(e => e.AgeGroup));
        Assert.Equal([null, null, "Финальный"], meet.Events.Select(e => e.Round));
        Assert.All(meet.Events, e => Assert.Single(e.Results));
    }

    [Fact]
    public void Qualifier_Q_AfterPoints()
    {
        var meet = Parse([
            L(735, C(28, "Дистанция 1"), C(252, "Девочки, 50m Брасс"), C(476, "Девушки (11-12 лет)")),
            L(722, C(28, "26.11.2020 - 10:00"), C(431, "Результаты Предварительный")),
            Header2020,
            L(660, C(38, "1."), C(50, "ПЕРВАЯ Анна"), C(183, "2008"), C(215, "I"), C(242, "СШ \"Проба\""), C(396, "МО"),
                C(426, "+0,81"), C(469, "35.28", bold: true), C(500, "I"), C(542, "-"), C(551, "Q")),
        ]);

        var r = meet.Events[0].Results[0];
        Assert.Equal("Q", r.Qualifier);
        Assert.Null(r.Points);
        Assert.Empty(meet.Warnings);
    }

    // ── эстафеты ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Relay_TeamRow_AndLegs_ColumnMajorOrder()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 25"), C(224, "Смешанный, 4 x 50m Комплекс"), C(431, "Юноши и Девушки 11-12 лет")),
            L(743, C(28, "26.01.2020"), C(509, "Результаты")),
            L(718, C(25, "Место"), C(183, "г/р"), C(242, "Команда"), C(436, "R.T."), C(459, "Результат")),
            L(704, C(37, "1."), C(50, "КСШОР №1 Тестоград 2"), C(242, "КСШОР №1 Тестоград"), C(396, "ТВР"), C(426, "+0,53"), C(461, "2:08.51", bold: true), C(528, "120,00")),
            L(695, C(55, "ПЕРВАЯ Ангелина"), C(197, "08"), C(225, "+0,53"), C(267, "33.85"), C(306, "ТРЕТИЙ Прохор"), C(448, "08"), C(475, "+0,16"), C(518, "31.36")),
            // у смены R.T. бывает «0.00» — это не время этапа
            L(686, C(55, "ВТОРАЯ София"), C(197, "09"), C(267, "35.04"), C(306, "ЧЕТВЁРТЫЙ Иван"), C(448, "08"), C(475, "0.00"), C(518, "28.26")),
            L(670, C(25, "DSQ"), C(50, "СШ \"Проба\" 1"), C(242, "СШ \"Проба\""), C(396, "МОС"), C(553, "-")),
        ]);

        var ev = Assert.Single(meet.Events);
        Assert.True(ev.IsRelay);
        Assert.Equal((4, 50, "Комплекс", "Смешанный"), (ev.RelayLegs, ev.DistanceMeters, ev.Stroke, ev.Gender));
        Assert.Empty(ev.Results);

        var team = ev.Relays[0];
        Assert.Equal((1, "КСШОР №1 Тестоград 2", 2, "КСШОР №1 Тестоград", "ТВР"),
            (team.Place, team.EntryName, team.TeamNumber, team.Team, team.RegionCode));
        Assert.Equal((12851, 120m, 0.53m), (team.TimeCentis, team.Points, team.ReactionTime));

        // Этапы: сверху вниз по левой колонке, потом по правой.
        Assert.Equal(["ПЕРВАЯ Ангелина", "ВТОРАЯ София", "ТРЕТИЙ Прохор", "ЧЕТВЁРТЫЙ Иван"], team.Legs.Select(l => l.FullName));
        Assert.Equal([1, 2, 3, 4], team.Legs.Select(l => l.Leg));
        Assert.Equal([2008, 2009, 2008, 2008], team.Legs.Select(l => l.BirthYear));
        Assert.Equal([0.53m, null, 0.16m, 0m], team.Legs.Select(l => l.ReactionTime));
        Assert.Equal([3385, 3504, 3136, 2826], team.Legs.Select(l => l.TimeCentis));

        Assert.Equal("DSQ", ev.Relays[1].Status);
        Assert.Empty(ev.Relays[1].Legs);
        Assert.Empty(meet.Unparsed);
        Assert.Empty(meet.Warnings);
    }

    // ── непонятое ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void UnknownLine_GoesToUnparsed_WithText()
    {
        var meet = Parse([
            L(755, C(28, "Дистанция 1"), C(236, "Девочки, 50m Баттерфляй"), C(476, "Девушки 11-12 лет")),
            Header2020,
            L(700, C(120, "что-то постороннее в таблице")),
        ]);

        var note = Assert.Single(meet.Unparsed);
        Assert.Equal((1, "что-то постороннее в таблице"), (note.Page, note.Text));
    }

    [Fact]
    public void NotAProtocol_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Parse(L(700, C(28, "Просто текст"))));
        Assert.Contains("Дистанция", ex.Message);
        Assert.Throws<InvalidOperationException>(() => new SplashResultsParser().Parse("не pdf"u8.ToArray()));
    }

    [Theory]
    [InlineData("31.81", 3181)]
    [InlineData("1:10.25", 7025)]
    [InlineData("10:02.33", 60233)]
    public void Centis_ParsesTimes(string text, int expected) =>
        Assert.Equal(expected, SplashCellText.Centis(text));

    [Theory]
    [InlineData("lll", "III")]
    [InlineData("lюн.", "Iюн")]
    [InlineData("1юн", "Iюн")]
    [InlineData("IIIюн", "IIIюн")]
    [InlineData("КМС", "кмс")]
    [InlineData("мс", "МС")]
    public void Rank_IsNormalised(string text, string expected) =>
        Assert.Equal(expected, SplashRank.Read(text));

    [Theory]
    [InlineData("МОС")]
    [InlineData("KAZ")]
    [InlineData("Н-Н")]
    public void Rank_RejectsRegionCodes(string text) =>
        Assert.Null(SplashRank.Read(text));

    // ── читалка страниц: буквы → ячейки ──────────────────────────────────────────────────────

    /// <summary>Буквы слова подряд, каждая шириной <paramref name="w"/>; возвращает и X конца.</summary>
    private static List<SplashGlyph> Word(double x, double y, string text, bool bold = false, double w = 5)
    {
        var glyphs = new List<SplashGlyph>();
        foreach (var ch in text)
        {
            glyphs.Add(new SplashGlyph(x, x + w, y, ch.ToString(), bold, 9));
            x += w;
        }
        return glyphs;
    }

    [Fact]
    public void Reader_KerningPieceIsGlued_ButCellAtColumnStartIsNot()
    {
        // Три строки: команда с «обрывком» кернинга («Дельта» + «" Казань», зазор −1,0) и код региона,
        // который стоит вплотную к команде (зазор 0,7), но на X колонки (396).
        var page = new List<SplashGlyph>();
        foreach (var y in new[] { 700.0, 690.0, 680.0 })
        {
            page.AddRange(Word(37, y, "1."));
            page.AddRange(Word(242, y, "СШОР \"Дельта"));                 // кончается на 302
            page.AddRange(Word(301, y, "\" Казань"));                     // зазор −1,0 → та же ячейка
            page.AddRange(Word(469, y, "31.81", bold: true));
        }
        // строка, где длинная команда кончается вплотную к колонке кода
        page.AddRange(Word(37, 670, "2."));
        const string longTeam = "СШОР Длинное Название";
        page.AddRange(Word(396 - 0.7 - longTeam.Length * 5, 670, longTeam));   // кончается за 0,7 pt до колонки кода
        page.AddRange(Word(396, 670, "СПБ"));
        // код региона в своих строках начинается после большого зазора — так X=396 становится колонкой
        foreach (var y in new[] { 660.0, 650.0, 640.0 })
        {
            page.AddRange(Word(242, y, "СШ"));
            page.AddRange(Word(396, y, "МОС"));
        }

        var lines = SplashPageReader.Build([page])[0].Lines;

        Assert.Equal(["1.", "СШОР \"Дельта\" Казань", "31.81"], lines[0].Cells.Select(c => c.Text));
        Assert.True(lines[0].Cells[2].Bold);
        Assert.Equal(["2.", longTeam, "СПБ"], lines[3].Cells.Select(c => c.Text));
        Assert.Equal(396, lines[3].Cells[2].X);
    }

    [Fact]
    public void Reader_LinesGoTopDown_CellsLeftToRight()
    {
        var page = new List<SplashGlyph>();
        page.AddRange(Word(200, 500, "вторая"));
        page.AddRange(Word(100, 700, "первая"));
        page.AddRange(Word(30, 700, "А"));

        var lines = SplashPageReader.Build([page])[0].Lines;

        Assert.Equal([700, 500], lines.Select(l => l.Y));
        Assert.Equal(["А", "первая"], lines[0].Cells.Select(c => c.Text));
    }
}

/// <summary>
/// Прогон парсера на настоящих протоколах из <c>!protocol-sources/swim4you/</c>. Папка в git не
/// лежит (в файлах имена и даты рождения детей), поэтому на чужой машине и в CI тест ничего не
/// делает. Проверяет то, что записано в «Готово, когда» плана: файлы разбираются без исключений,
/// непонятых строк нет, самопроверки <see cref="SplashMeetCheck"/> сходятся.
/// </summary>
public class SplashRealSamplesTests
{
    private static string? SamplesDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "!protocol-sources", "swim4you");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    [Fact]
    public void AllSamples_ParseClean()
    {
        var dir = SamplesDir();
        if (dir is null) return;

        var problems = new List<string>();
        foreach (var file in Directory.GetFiles(dir, "*.pdf", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            var meet = new SplashResultsParser().Parse(File.ReadAllBytes(file));

            // Самопроверки — те же, что печатает отчёт сверки (--splash-report): SplashMeetCheck.
            var report = SplashMeetCheck.Run(meet);

            if (report.PoolLengthMeters != 25) problems.Add($"{name}: бассейн {report.PoolLengthMeters}");
            problems.AddRange(report.Unparsed.Select(u => $"{name} стр. {u.Page}: не понята «{u.Text}» ({u.Reason})"));
            problems.AddRange(report.Findings.Select(f =>
                $"{name} стр. {f.Page}, дистанция {f.EventNumber}: {SplashMeetCheck.Title(f.Check)} — {f.Message} («{f.Row}»)"));
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems.Take(50)));
    }
}
