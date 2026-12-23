using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>Полная дата рождения различает тёзок раньше клуба (Р147, docs/data-integrity.md).</summary>
public class ImportNamesakeByBirthDateTests
{
    private static readonly DateOnly D = new(2015, 3, 14), Other = new(2015, 8, 2), Typo = new(2015, 3, 24);

    private readonly SwimmDbContext _db = new(new DbContextOptionsBuilder<SwimmDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
        .Options);
    private readonly List<string> _log = [];
    private readonly Club _a = new() { Id = 11, Name = "СШ Дельта" };
    private readonly Club _b = new() { Id = 12, Name = "СШ Тюлячи" };

    private async Task<Swimmer> CardAsync(Club club, DateOnly? date)
    {
        if (!await _db.Clubs.AnyAsync()) _db.AddRange(_a, _b);
        var s = new Swimmer { LastName = "Иванов", FirstName = "Кирилл", BirthYear = 2015, ClubId = club.Id, FullBirthDate = date };
        _db.Swimmers.Add(s);
        await _db.SaveChangesAsync();
        return s;
    }

    private async Task<Swimmer> SwimAsync(Club club, DateOnly? date, ImportSwimmerResolver? r = null, int comp = 1)
    {
        r ??= await ImportSwimmerResolver.LoadAsync(_db, _log);
        return (await r.ResolveAsync(new ResultJsonItem
            { LastName = "Иванов", FirstName = "Кирилл", BirthYear = 2015, BirthDate = date }, club, comp)).Swimmer;
    }

    [Fact]
    public async Task OtherDate_SameClub_IsAnotherPerson_AndTheDateIsNotLogged()
    {
        var card = await CardAsync(_a, D);

        var found = await SwimAsync(_a, Other);

        Assert.NotEqual(card.Id, found.Id);
        Assert.Equal(Other, found.FullBirthDate);
        Assert.DoesNotContain(_log, l => l.Contains("02.08") || l.Contains("08-02") || l.Contains("8/2") || l.Contains("02/08"));
    }

    [Fact]
    public async Task SameDate_OtherClub_IsTheSamePerson_EvenInOneCompetition()
    {
        var card = await CardAsync(_a, D);
        var r = await ImportSwimmerResolver.LoadAsync(_db, _log);

        Assert.Equal(card.Id, (await SwimAsync(_a, D, r)).Id);
        Assert.Equal(card.Id, (await SwimAsync(_b, D, r)).Id);
    }

    [Fact]
    public async Task OnePartOfTheDateDiffers_TypoInTheSameClub_NamesakeInAnother()
    {
        var card = await CardAsync(_a, D);

        Assert.Equal(card.Id, (await SwimAsync(_a, Typo)).Id);
        Assert.Equal(D, card.FullBirthDate);
        Assert.NotEqual(card.Id, (await SwimAsync(_b, Typo)).Id);
    }

    [Fact]
    public async Task DateChoosesTheCard_AmongNamesakes()
    {
        await CardAsync(_a, D);
        var second = await CardAsync(_b, Other);

        Assert.Equal(second.Id, (await SwimAsync(_a, Other)).Id);
    }

    [Fact]
    public async Task CardWithoutDate_GetsIt_ButNotFromAnotherYear()
    {
        var card = await CardAsync(_a, null);

        await SwimAsync(_a, new DateOnly(2014, 3, 14));
        Assert.Null(card.FullBirthDate);
        await SwimAsync(_a, D);
        Assert.Equal(D, card.FullBirthDate);
    }

    [Fact]
    public async Task ProtocolWithoutDate_WorksAsBefore()
    {
        var card = await CardAsync(_a, D);

        Assert.Equal(card.Id, (await SwimAsync(_a, null)).Id);
        Assert.Equal(D, card.FullBirthDate);
    }

    [Theory]
    [InlineData(2, false)]   // другая дата — конфликт
    [InlineData(1, true)]    // дубль без даты — склеивается, дата остаётся
    public async Task Merge_RefusesDifferentPeople(int kind, bool merged)
    {
        var canon = await CardAsync(_a, kind == 1 ? null : D);
        var dup = await CardAsync(_b, kind == 1 ? D : Other);

        var report = await new SwimmerMergeService(_db).MergeAsync([new SwimmerMergePair(canon.Id, dup.Id)], dryRun: false);

        Assert.Equal(merged ? "merged" : "conflict", report.Pairs[0].Status);
        if (merged) Assert.Equal(D, (await _db.Swimmers.SingleAsync()).FullBirthDate);
    }

    [Fact]
    public async Task Dedup_DateDecides()
    {
        await CardAsync(_a, D);
        await CardAsync(_b, D);
        Assert.True(Assert.Single((await new SwimmerDedupService(_db).FindCandidatesAsync()).Candidates).Sure);

        (await _db.Swimmers.OrderBy(s => s.Id).LastAsync()).FullBirthDate = Other;
        await _db.SaveChangesAsync();
        Assert.Empty((await new SwimmerDedupService(_db).FindCandidatesAsync()).Candidates);
    }
}
