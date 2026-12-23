using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Swimm.Infrastructure.Services.DataChecks;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Страж тёзок по всему событию (Р146, docs/data-integrity.md). День многодневки — отдельное соревнование,
/// и до 23.12.2026 тёзки, плывшие в РАЗНЫЕ дни, склеивались: Иванов Кирилл 2013 («Дельта» и «Тюлячи»).
/// </summary>
public class ImportNamesakeByEventTests
{
    private const int Event = 7, Day1 = 1, Day2 = 2, Day3 = 3;
    private const string Date1 = "01/12/2025", Date2 = "02/12/2025", Date3 = "03/12/2025";

    private readonly SwimmDbContext _db = new(new DbContextOptionsBuilder<SwimmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        .Options);
    private readonly List<string> _log = [];
    private readonly Club _delta = new() { Id = 11, Name = "СШ \"Дельта\" Саратов" };
    private readonly Club _tul = new() { Id = 12, Name = "СШ \"Тюлячи\"" };
    private readonly Club _town = new() { Id = 13, Name = "г.Одинцово" };
    private readonly Club _cska = new() { Id = 14, Name = "ЦСКА г.Одинцово" };
    private readonly Club _team = new() { Id = 15, Name = "Russia", IsPseudo = true };

    private async Task<ImportSwimmerResolver> SeedAsync(params string[] fileDates)
    {
        _db.AddRange(_delta, _tul, _town, _cska, _team, new CompetitionEvent { Id = Event, Name = "Первенство" });
        foreach (var (id, date) in new[] { (Day1, Date1), (Day2, Date2), (Day3, Date3) })
            _db.Competitions.Add(new Competition { Id = id, EventId = Event, Name = "Первенство", Date = date, PoolType = "25m" });
        await _db.SaveChangesAsync();
        return await ReloadAsync(fileDates);
    }

    private async Task<ImportSwimmerResolver> ReloadAsync(params string[] fileDates)
    {
        var r = await ImportSwimmerResolver.LoadAsync(_db, _log);
        r.NoteFileDates(fileDates);
        return r;
    }

    private static ResultJsonItem Row() => new() { LastName = "Иванов", FirstName = "Кирилл", BirthYear = 2013 };

    private static async Task<Swimmer> SwimAsync(ImportSwimmerResolver r, Club club, int day, int? ev = Event)
    {
        var (s, _) = await r.ResolveAsync(Row(), club, day, ev);
        if (!club.IsPseudo) s.ClubId ??= club.Id;   // как EnrichSwimmerFromResult
        return s;
    }

    private async Task StoreAsync(Swimmer s, Club club, int day)
    {
        _db.Results.Add(new ResultRecord
        {
            SwimmerId = s.Id, ClubId = club.Id, CompetitionId = day, StyleId = 1, Distance = "50", Gender = "male",
        });
        await _db.SaveChangesAsync();
    }

    private async Task<Swimmer> CardAsync(Club? club)
    {
        var s = new Swimmer { LastName = "Иванов", FirstName = "Кирилл", BirthYear = 2013, ClubId = club?.Id };
        _db.Swimmers.Add(s);
        await _db.SaveChangesAsync();
        return s;
    }

    [Fact]
    public async Task DifferentDays_DifferentClubs_AreTwoPeople()
    {
        var r = await SeedAsync(Date1, Date2, Date3);

        var a = await SwimAsync(r, _delta, Day1);
        var b = await SwimAsync(r, _tul, Day2);

        Assert.NotEqual(a.Id, b.Id);
        Assert.Same(a, await SwimAsync(r, _delta, Day3));
        Assert.Same(b, await SwimAsync(r, _tul, Day3));
        Assert.Contains(_log, l => l.Contains("Тёзки") && l.Contains("разные дни"));
    }

    [Fact]
    public async Task DayPulledLater_IsComparedWithDaysInDatabase()
    {
        var r = await SeedAsync(Date2);
        var a = await CardAsync(_delta);
        await StoreAsync(a, _delta, Day1);
        r = await ReloadAsync(Date2);

        Assert.NotEqual(a.Id, (await SwimAsync(r, _tul, Day2)).Id);
    }

    [Fact]
    public async Task SeparateCompetitions_ClubChange_StaysOnePerson()
    {
        var r = await SeedAsync(Date1, Date2);

        var a = await SwimAsync(r, _delta, Day1, ev: null);

        Assert.Same(a, await SwimAsync(r, _tul, Day2, ev: null));
    }

    [Fact]
    public async Task SameClubPrintedShorter_OrPseudoClub_StaysOnePerson()
    {
        var r = await SeedAsync(Date1, Date2, Date3);

        var a = await SwimAsync(r, _town, Day1);

        Assert.Same(a, await SwimAsync(r, _cska, Day2));
        Assert.Same(a, await SwimAsync(r, _team, Day3));
    }

    [Fact]
    public async Task SeparatedNamesakes_NextStart_GoesToTheCardOfItsClub()
    {
        await SeedAsync();
        await CardAsync(_delta);
        var b = await CardAsync(_tul);
        var r = await ReloadAsync(Date1);

        Assert.Equal(b.Id, (await SwimAsync(r, _tul, Day1, ev: null)).Id);
        var members = await r.ResolveRelayMembersAsync(
            [new RelaySwimmerJson { LastName = "Иванов", FirstName = "Кирилл", BirthYear = 2013, Order = 1 }], _tul);
        Assert.Equal(b.Id, Assert.Single(members).SwimmerId);
        Assert.Equal(2, await _db.Swimmers.CountAsync());
    }

    [Fact]
    public async Task Reimport_DoesNotCreateNewCards()
    {
        await SeedAsync();
        var a = await CardAsync(_delta);
        var b = await CardAsync(null);   // клуба в карточке нет — решают строки базы
        await StoreAsync(a, _delta, Day1);
        await StoreAsync(b, _tul, Day2);
        var r = await ReloadAsync(Date1, Date2);

        Assert.Equal(a.Id, (await SwimAsync(r, _delta, Day1)).Id);
        Assert.Equal(b.Id, (await SwimAsync(r, _tul, Day2)).Id);
        Assert.Equal(2, await _db.Swimmers.CountAsync());
    }

    [Fact]
    public async Task Reimport_KeepsPersonMergedByHand()
    {
        await SeedAsync();
        var a = await CardAsync(_delta);
        await StoreAsync(a, _delta, Day1);
        await StoreAsync(a, _tul, Day2);
        var r = await ReloadAsync(Date1, Date2);

        await SwimAsync(r, _delta, Day1);

        Assert.Equal(a.Id, (await SwimAsync(r, _tul, Day2)).Id);
    }

    [Fact]
    public async Task Reimport_WithCorrectedClub_DoesNotSplit()
    {
        await SeedAsync();
        var a = await CardAsync(_delta);
        await StoreAsync(a, _delta, Day1);
        await StoreAsync(a, _delta, Day2);
        var r = await ReloadAsync(Date1, Date2);

        Assert.Equal(a.Id, (await SwimAsync(r, _tul, Day1)).Id);
        Assert.Equal(a.Id, (await SwimAsync(r, _tul, Day2)).Id);
    }

    [Fact]
    public async Task Check_FindsTwoClubsAcrossDays_ButNotWithinOneDay()
    {
        await SeedAsync();
        var across = await CardAsync(_delta);
        await StoreAsync(across, _delta, Day1);
        await StoreAsync(across, _tul, Day2);
        var sameDay = await CardAsync(_delta);
        await StoreAsync(sameDay, _delta, Day1);
        await StoreAsync(sameDay, _tul, Day1);
        var pseudo = await CardAsync(_delta);
        await StoreAsync(pseudo, _delta, Day1);
        await StoreAsync(pseudo, _team, Day2);

        var outcome = await new SwimmerTwoClubsInEventCheck(_db).RunAsync();

        Assert.Equal(across.Id, Assert.Single(outcome.Items).EntityId);
        Assert.Contains("Дельта", outcome.Items[0].Message);
    }
}
