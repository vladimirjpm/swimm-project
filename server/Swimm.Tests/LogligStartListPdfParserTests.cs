using Swimm.Parsing.Parsers.Loglig;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// PDF общего стартового листа дня loglig («SL»), загруженный руками. Фикстура — compID 16907
/// «גביע חנוכה רמת השרון», 09.12.2026: 10 событий, 188 заявок — столько же, сколько забор по
/// страницам заплывов положил в базу 08.12.
/// </summary>
public class LogligStartListPdfParserTests
{
    private static readonly Lazy<Swimm.Application.Dtos.LogligStartListPdfDto> Sheet = new(() =>
        new LogligStartListPdfParser().Parse(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "Loglig", "loglig-startlist-sl-16907-2026-12-09.pdf"))));

    [Fact]
    public void Header_DayAndCompetition()
    {
        Assert.Equal(new DateOnly(2026, 12, 9), Sheet.Value.Day);
        Assert.Equal("גביע חנוכה רמת השרון", Sheet.Value.CompetitionName);
    }

    /// <summary>
    /// Общий лист ВСЕХ дней одним файлом («הכל») — compID 16718 «אליפות ישראל arena לצעירים», 24–26.02.2026,
    /// скачан Владом 18.12.2026: 121 страница, 92 события.
    /// </summary>
    private static readonly Lazy<Swimm.Application.Dtos.LogligStartListPdfDto> AllDays = new(() =>
        new LogligStartListPdfParser().Parse(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "Loglig", "loglig-startlist-sl-all-16718-3days.pdf"))));

    [Fact]
    public void AllDaysSheet_DayIsCompetitionDay_NotDownloadDate()
    {
        // В шапке «Start list: 18/12/2026» — это день скачивания; день старта — в строке «название - 24/02/2026».
        Assert.Equal(new DateOnly(2026, 2, 24), AllDays.Value.Day);
        Assert.Equal("אליפות ישראל arena לצעירים בריכות קצרות 2026", AllDays.Value.CompetitionName);
    }

    [Fact]
    public void AllDaysSheet_EveryEventCarriesItsDay()
    {
        var events = AllDays.Value.Events;
        Assert.Equal(92, events.Count);
        Assert.All(events, e => Assert.NotNull(e.Day));
        var byDay = events.GroupBy(e => e.Day!.Value).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(32, byDay[new DateOnly(2026, 2, 24)]);
        Assert.Equal(37, byDay[new DateOnly(2026, 2, 25)]);
        Assert.Equal(20, byDay[new DateOnly(2026, 2, 26)]);
        // Опечатка loglig: у трёх событий первого дня стоит март. Разбор отдаёт как напечатано, сверяет забор.
        Assert.Equal([4, 5, 8], events.Where(e => e.Day == new DateOnly(2026, 3, 24)).Select(e => e.EventNumber));
        Assert.Equal(47, events.First(e => e.Day == new DateOnly(2026, 2, 25)).EventNumber);
        Assert.Equal(97, events.First(e => e.Day == new DateOnly(2026, 2, 26)).EventNumber);
    }

    [Fact]
    public void AllEventsAndRows_SameCountsAsPagePull()
    {
        Assert.Equal(Enumerable.Range(1, 10), Sheet.Value.Events.Select(e => e.EventNumber));
        Assert.Equal(188, Sheet.Value.Events.Sum(e => e.Rows.Count));
        Assert.All(Sheet.Value.Events, e => Assert.False(e.IsRelay));
    }

    [Fact]
    public void Event_TitleSplitIntoDisciplineAndCategory()
    {
        var e = Sheet.Value.Events[0];
        Assert.Equal("50 חופשי", e.DisciplineRaw);
        Assert.Equal("בנות 8-13", e.Category);
        Assert.Equal("freestyle", e.StyleName);
        Assert.Equal("50", e.Distance);
        Assert.Equal("female", e.Gender);
        Assert.Equal("8-13", e.AgeBand);
        Assert.Equal(17, e.Rows.Count);
        Assert.Equal([1, 2, 3], e.Rows.Select(r => r.Heat).Distinct());
    }

    [Fact]
    public void Rows_ColumnsByHeaderPosition_HebrewReadRightToLeft()
    {
        var heat1 = Sheet.Value.Events[0].Rows.Where(r => r.Heat == 1).ToList();

        var first = heat1[0];
        Assert.Equal((1, "אדווה שחר", (int?)2018, "מכבי א.ס. רמת השרון"),
            (first.Lane, first.FullName, first.BirthYear, first.Club));
        Assert.Null(first.SeedTime);                     // «NT»
        Assert.Null(first.LogligId);                     // ссылок на карточки в PDF нет
        Assert.Equal("16:30", first.HeatStartAt);
        Assert.Equal(LogligRounds.TimedFinal, first.Round); // «גמר ישיר»

        Assert.Equal("01:05.14", heat1.Single(r => r.Lane == 3).SeedTime);
        // Фамилия из двух слов: по одному порядку слов граница имени не видна — только по колонкам.
        Assert.Equal("רוני בן נון", heat1.Single(r => r.Lane == 5).FullName);
        // Дорожка 6 пустая — строки нет.
        Assert.DoesNotContain(heat1, r => r.Lane == 6);
    }

    [Fact]
    public void NotAPdf_Throws() =>
        Assert.Throws<InvalidOperationException>(() => new LogligStartListPdfParser().Parse("<html>"u8.ToArray()));

    [Theory]
    [InlineData("החשמ", "משחה")]
    [InlineData(".ס.א", "א.ס.")]
    [InlineData("01:05.14", "01:05.14")]
    [InlineData("8-13", "8-13")]
    public void Logical_ReversesOnlyHebrewWords(string visual, string logical) =>
        Assert.Equal(logical, LogligStartListPdfParser.Logical(visual));
}
