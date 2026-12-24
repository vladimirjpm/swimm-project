using System.Text.Json;
using Swimm.Parsing.Parsers.SplashMeetManager;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Перевод протокола Splash Meet Manager в JSON-контракт импорта (docs/plans/swim4you-parser-plan.md,
/// шаг 3, пробный). Модель собрана руками, фамилии выдуманы — настоящих протоколов в репозитории нет.
/// </summary>
public class SplashImportMapperTests
{
    private static readonly SplashImportOptions Options = new("Проба 2026");

    private static SplashEvent Event(string gender = "Девочки", string stroke = "Баттерфляй", string age = "Девушки 11-12 лет",
        int? relayLegs = null, string? round = null, DateOnly? date = null) => new()
    {
        Number = 1, Gender = gender, DistanceMeters = 50, RelayLegs = relayLegs, Stroke = stroke, AgeGroup = age,
        Round = round, Date = date ?? new DateOnly(2026, 12, 5), FirstPage = 1,
    };

    private static SplashResult Swim(int? place, string time, string? status = null) => new()
    {
        Place = place, Status = status, LastName = "ПЕРВАЯ-ВТОРАЯ", FirstName = "Анна", FullName = "ПЕРВАЯ-ВТОРАЯ Анна",
        BirthYear = 2015, BirthDate = new DateOnly(2015, 3, 14), Team = "СШ \"Проба\" г. Руза",
        Time = time.Length > 0 ? time : null, TimeCentis = time.Length > 0 ? SplashCellText.Centis(time) : null,
    };

    private static SplashImportFile Map(params SplashEvent[] events)
    {
        var meet = new SplashMeet { PoolLengthMeters = 25 };
        meet.Events.AddRange(events);
        return SplashImportMapper.Map(meet, Options);
    }

    [Fact]
    public void IndividualRow_GoesIntoImportContract()
    {
        var ev = Event();
        var swim = Swim(1, "31.81");
        swim.SeriesRecord = true;
        swim.Splits.AddRange([new SplashSplit(25, "14.35", 1435, null, null), new SplashSplit(50, "31.81", 3181, null, null)]);
        ev.Results.Add(swim);

        var row = Assert.Single(Map(ev).Rows);

        Assert.Equal("RUS", row.Country);
        Assert.Equal("Проба 2026", row.Competition);
        Assert.Equal("05/12/2026", row.Date);
        Assert.Equal("25m", row.PoolType);
        Assert.Equal("butterfly", row.EventStyleName);
        Assert.Equal("50", row.EventStyleLen);
        Assert.Equal("female", row.EventStyleGender);
        Assert.Equal("Первая-Вторая", row.LastName);
        Assert.Equal("Анна", row.FirstName);
        Assert.Equal(1, row.Position);
        Assert.Equal("31.81", row.Time);
        Assert.False(row.TimeFail);
        Assert.Equal("14.35;17.46", row.TimeSplit); // второй отрезок — разница нарастающих итогов
        Assert.Equal("РС", row.Note);
        Assert.Null(row.IsRelay);
    }

    [Fact]
    public void Age_ByCalendarYear_ProtocolGroupGoesToCategory()
    {
        var ev = Event(age: "Девушки 10-11 лет");
        ev.Results.Add(Swim(1, "31.81")); // 2015 г.р., старт в декабре 2026 → 11 лет, в группе протокола

        var row = Assert.Single(Map(ev).Rows);

        Assert.Equal("11", row.EventStyleAge);
        Assert.Equal("11-12", row.AgeGroup);      // наша полоса
        Assert.Equal("10-11", row.EventCategory); // группа, напечатанная в протоколе
    }

    [Fact]
    public void BirthDate_FullDateGoesOnlyToItsOwnField()
    {
        var ev = Event();
        ev.Results.Add(Swim(1, "31.81"));

        var json = Map(ev).ToJson();

        Assert.Contains("\"birth_year\":2015", json);
        Assert.Contains("\"birth_date\":\"2015-03-14\"", json);   // Р147: импорту — чтобы различать тёзок
        Assert.DoesNotContain("14", JsonDocument.Parse(json).RootElement[0].GetProperty("birth_year").GetRawText());
        Assert.DoesNotContain("14.03.2015", json);
    }

    [Theory]
    [InlineData("DSQ", "DQ")]
    [InlineData("DNS", "DNS")]
    public void FailedSwim_NoPlaceNoTime(string status, string note)
    {
        var ev = Event();
        ev.Results.Add(Swim(null, "", status));

        var row = Assert.Single(Map(ev).Rows);

        Assert.True(row.TimeFail);
        Assert.Equal(note, row.TimeFailNote);
        Assert.Null(row.Position);
        Assert.Equal("", row.Time);
    }

    [Fact]
    public void OutOfCompetition_TimeStays_PlaceDoesNot()
    {
        var ev = Event();
        ev.Results.Add(Swim(3, "33.10", "EXH"));

        var row = Assert.Single(Map(ev).Rows);

        Assert.False(row.TimeFail);
        Assert.Equal("33.10", row.Time);
        Assert.Null(row.Position);
        Assert.Equal("EXH", row.Note);
    }

    [Fact]
    public void Relay_OwnedByFirstLeg_MixedCategoryPrefixed()
    {
        var ev = Event(gender: "Смешанный", stroke: "Комбинированная", age: "12-13 лет", relayLegs: 4);
        var relay = new SplashRelayResult { Place = 1, EntryName = "СШ \"Проба\" 1", Team = "СШ \"Проба\"", Time = "2:08.51", TimeCentis = 12851 };
        relay.Legs.Add(new SplashRelayLeg(2, "ВТОРАЯ Вера", 2013, null, "32,00", 3200));
        relay.Legs.Add(new SplashRelayLeg(1, "ПЕРВЫЙ Пётр", 2014, null, "31,50", 3150));
        ev.Relays.Add(relay);

        var row = Assert.Single(Map(ev).Rows);

        Assert.True(row.IsRelay);
        Assert.Equal("individual_medley", row.EventStyleName);
        Assert.Equal("4X50", row.EventStyleLen);
        Assert.Equal("mixed", row.EventStyleGender);
        Assert.Equal("12-13", row.EventStyleAge);
        Assert.Equal("mix-12-13", row.EventCategory);
        Assert.Equal("Первый", row.LastName);
        Assert.Equal("Пётр", row.FirstName);
        Assert.Equal(2014, row.BirthYear);
        Assert.Equal("СШ \"Проба\" 1", row.RelayTeamName);
        Assert.Equal([1, 2], row.RelaySwimmers!.Select(m => m.Order));
        Assert.Equal("31.50", row.RelaySwimmers![0].SplitTime);
    }

    [Theory]
    [InlineData("Предварительный", "prelim")]
    [InlineData("Финальный", "final")]
    [InlineData(null, null)]
    public void Round_Mapped(string? printed, string? expected)
    {
        var ev = Event(round: printed);
        ev.Results.Add(Swim(1, "31.81"));

        var row = Assert.Single(Map(ev).Rows);

        Assert.Equal(expected, row.Round);
        Assert.Equal(expected, row.HeatType);
    }

    [Fact]
    public void SwimOff_IsExtraHeat_SeparateFromPrelim_NoNotes()
    {
        // Двое поделили 8-е место в отборе и переплыли за дорожку в финале — две строки за один день.
        var prelim = Event(round: "Предварительный");
        prelim.Results.Add(Swim(8, "28.92"));
        var swimOff = Event(round: "Предварительный (переплыв)");
        swimOff.Results.Add(Swim(1, "28.69"));

        var file = Map(prelim, swimOff);

        Assert.Empty(file.Notes); // замечание переводчика не даёт внести весь протокол
        Assert.Equal(["prelim", "prelim"], file.Rows.Select(r => r.Round));
        Assert.Equal(["prelim", "extra"], file.Rows.Select(r => r.HeatType));
        Assert.Equal("28.69", file.Rows[1].Time);
    }

    [Fact]
    public void UnknownStroke_IsReported_SeriesPointsCarried()
    {
        var ev = Event(stroke: "Ныряние");
        var swim = Swim(1, "31.81");
        swim.Points = 60m;
        ev.Results.Add(swim);

        var file = Map(ev);

        Assert.Contains(file.Notes, n => n.Contains("неизвестный стиль «Ныряние»"));
        Assert.Equal(60m, file.Rows[0].SeriesPoints);
    }

    [Fact]
    public void RanksAndSourceKeys_AreCarried()
    {
        var ev = Event();
        var swim = Swim(1, "31.81");
        swim.EntryRank = "II";
        swim.AchievedRank = "I";
        ev.Results.Add(swim);
        var meet = new SplashMeet { PoolLengthMeters = 25 };
        meet.Events.Add(ev);

        var row = Assert.Single(SplashImportMapper.Map(meet,
            new SplashImportOptions("Проба 2026", SourceKey: "swim4you", SourceExternalKey: "proba-2026")).Rows);

        Assert.Equal("II", row.EntryRank);
        Assert.Equal("I", row.AchievedRank);
        Assert.Equal("swim4you", row.SourceKey);
        Assert.Equal("proba-2026", row.SourceExternalKey);
        Assert.True(row.IsAward); // наградное по умолчанию: без флага витрина прячет медали
    }

    [Theory]
    [InlineData("DSQ", "DQ", "")]
    [InlineData("DNS", "DNS", "")]
    [InlineData("DNF", "DNF", "")]
    [InlineData("WDR", "DNS", "WDR")] // снялся до старта: неявка, напечатанная отметка — в примечании
    public void StatusWithoutTime_IsKnown(string printed, string failNote, string note)
    {
        var ev = Event();
        var swim = Swim(1, "31.81");
        (swim.Place, swim.Time, swim.TimeCentis, swim.Status) = (null, null, null, printed);
        ev.Results.Add(swim);
        var meet = new SplashMeet { PoolLengthMeters = 25 };
        meet.Events.Add(ev);

        var import = SplashImportMapper.Map(meet, new SplashImportOptions("Проба 2017"));

        var row = Assert.Single(import.Rows);
        Assert.True(row.TimeFail);
        Assert.Equal(failNote, row.TimeFailNote);
        Assert.Equal(note, row.Note ?? "");
        Assert.Empty(import.Notes);
    }

    [Theory]
    [InlineData("Девушки 11-12 лет", "11-12")]
    [InlineData("Юноши (9 лет)", "9")]
    [InlineData("15 лет и старше", "15+")]
    [InlineData("9 лет и младше", "-9")]
    [InlineData("", "")]
    // До 2018 года группы печатали годами рождения; возраст — на год старта (2017).
    [InlineData("Год рождения 2003 - 2004", "13-14")]
    [InlineData("Год рождения 2003", "14")]
    [InlineData("2005 и моложе", "-12")]
    [InlineData("2001 и старше", "16+")]
    public void AgeLabel_FromPrintedGroup(string printed, string expected) =>
        Assert.Equal(expected, SplashAgeGroup.Label(printed, 2017));

    [Theory]
    [InlineData("ИВАНОВ Пётр", "Иванов", "Пётр")]
    [InlineData("ДЕ ЛА КРУС Анна Мария", "Де Ла Крус", "Анна Мария")]
    [InlineData("ИВАНОВ", "Иванов", "")]
    [InlineData("ИВАНОВ, Пётр", "Иванов", "Пётр")]
    [InlineData("ИВАНОВ, пётр", "Иванов", "Пётр")]
    public void PersonName_SurnameIsTheUppercasePart(string full, string last, string first)
    {
        var printed = SplashPersonName.Split(full);
        Assert.Equal((last, first), (SplashPersonName.LastName(printed.Last), SplashPersonName.FirstName(printed.First)));
    }
}
