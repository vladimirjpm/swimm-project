using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// <see cref="LogligRelayBandService"/> на уровне выборки из БД: какое имя клуба уходит в
/// сопоставление. Само сопоставление — в <see cref="LogligRelayBandMatcherTests"/>.
/// </summary>
public class LogligRelayBandServiceTests
{
    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    /// <summary>
    /// Клуб переименован после старта (события 60 и 61, 01.12.2026): у источника и в протоколе
    /// «הפועל עירוני הוד השרון», текущее имя клуба — «אלומה עירוני הוד השרון», строка помечена
    /// прежним названием (<see cref="ResultRecord.ClubNameId"/>). Пара должна найтись.
    /// </summary>
    [Fact]
    public async Task RenamedClub_MatchesSourceByPrintedName()
    {
        await using var db = CreateDb(nameof(RenamedClub_MatchesSourceByPrintedName));
        var style = new Style { Name = "individual_medley" };
        var club = new Club { Name = "אלומה עירוני הוד השרון", NameEn = "Aluma Hod Hasharon" };
        var comp = new Competition { Name = "Arena", Date = "25/12/2024", PoolType = "25m", OrgCompId = 6594 };
        db.Styles.Add(style); db.Clubs.Add(club); db.Competitions.Add(comp);
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition { OrgCompId = 6594, LogligId = 11606, Name = "Arena" });
        await db.SaveChangesAsync();

        var printed = new ClubName { ClubId = club.Id, Name = "הפועל עירוני הוד השרון", Kind = "former" };
        var relay = new Relay { TeamName = "הוד השרון", SwimmersName = "א, ב, ג, ד" };
        db.ClubNames.Add(printed); db.Relays.Add(relay);
        await db.SaveChangesAsync();

        db.Results.Add(new ResultRecord
        {
            CompetitionId = comp.Id, ClubId = club.Id, ClubNameId = printed.Id, StyleId = style.Id,
            RelayId = relay.Id, Distance = "4X50", Gender = "female",
            CompetitionDate = DateTime.SpecifyKind(new DateTime(2024, 12, 25), DateTimeKind.Unspecified),
            Position = 120, TimeMillisecond = 122780, TimeOriginal = "02:02.78",
        });
        await db.SaveChangesAsync();
        var discoveredId = (await db.DiscoveredCompetitions.SingleAsync()).Id;

        var provider = new Mock<ICompetitionDiscoveryProvider>();
        provider.Setup(p => p.FetchEventIdsAsync(11606, It.IsAny<CancellationToken>())).ReturnsAsync([58534]);
        provider.Setup(p => p.FetchEventResultsAsync(58534, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogligEventResultsDto(
                "Arena", "28/12/2024", "individual_medley", "4x50", "female", "13-99", IsRelay: true,
                [
                    new LogligResultRowDto(10, "timed-final", "כללי", "א, ב, ג, ד", null,
                        "הפועל עירוני הוד השרון", 3, 5, "02:02.78", null, 579, null, 40),
                ]));

        var service = new LogligRelayBandService(
            db, provider.Object, Mock.Of<ICompetitionRecalculationService>(),
            NullLogger<LogligRelayBandService>.Instance);

        var report = await service.RepairAsync(discoveredId, apply: false);

        Assert.True(report.Plan.CanApply, string.Join("; ", report.Plan.Problems));
        var change = Assert.Single(report.Plan.Changes);
        Assert.Equal(10, change.PositionAfter);
    }

    /// <summary>
    /// --whole-event: две команды из разных секций страницы, обе «1-е» у loglig, получают 1 и 2
    /// по времени. Без флага остаётся место секции — решение 16891 не трогаем.
    /// </summary>
    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(true, 1, 2)]
    public async Task WholeEventPlaces_RankAcrossSections(bool wholeEvent, int fastPlace, int slowPlace)
    {
        await using var db = CreateDb(nameof(WholeEventPlaces_RankAcrossSections) + wholeEvent);
        var style = new Style { Name = "individual_medley" };
        var seals = new Club { Name = "מכבי ראשון לציון SEALS", NameEn = "" };
        var bialik = new Club { Name = "מכבי קרית ביאליק", NameEn = "" };
        var comp = new Competition { Name = "Arena", Date = "25/12/2024", PoolType = "25m", OrgCompId = 6594 };
        db.Styles.Add(style); db.Clubs.AddRange(seals, bialik); db.Competitions.Add(comp);
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition { OrgCompId = 6594, LogligId = 11606, Name = "Arena" });
        var r1 = new Relay { TeamName = "SEALS", SwimmersName = "א, ב, ג, ד" };
        var r2 = new Relay { TeamName = "ביאליק", SwimmersName = "ה, ו, ז, ח" };
        db.Relays.AddRange(r1, r2);
        await db.SaveChangesAsync();
        foreach (var (club, relay, ms, pos) in new[] { (seals, r1, 114780, 1), (bialik, r2, 124800, 94) })
            db.Results.Add(new ResultRecord
            {
                CompetitionId = comp.Id, ClubId = club.Id, StyleId = style.Id, RelayId = relay.Id,
                Distance = "4X50", Gender = "female",
                CompetitionDate = DateTime.SpecifyKind(new DateTime(2024, 12, 25), DateTimeKind.Unspecified),
                Position = pos, TimeMillisecond = ms, TimeOriginal = "",
            });
        await db.SaveChangesAsync();
        var discoveredId = (await db.DiscoveredCompetitions.SingleAsync()).Id;

        var provider = new Mock<ICompetitionDiscoveryProvider>();
        provider.Setup(p => p.FetchEventIdsAsync(11606, It.IsAny<CancellationToken>())).ReturnsAsync([58534]);
        provider.Setup(p => p.FetchEventResultsAsync(58534, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogligEventResultsDto(
                "Arena", "25/12/2024", "individual_medley", "4x50", "female", "13-99", IsRelay: true,
                [
                    new LogligResultRowDto(1, "timed-final", "כללי", "א, ב, ג, ד", null,
                        "מכבי ראשון לציון SEALS", 4, 5, "01:54.78", null, 709, null, null),
                    new LogligResultRowDto(1, "timed-final", "בנות 14", "ה, ו, ז, ח", null,
                        "מכבי קרית ביאליק", 3, 2, "02:04.80", null, 551, 5, 50),
                ]));

        var service = new LogligRelayBandService(
            db, provider.Object, Mock.Of<ICompetitionRecalculationService>(),
            NullLogger<LogligRelayBandService>.Instance);

        var report = await service.RepairAsync(discoveredId, apply: false, wholeEventPlaces: wholeEvent);

        Assert.True(report.Plan.CanApply, string.Join("; ", report.Plan.Problems));
        Assert.Equal(fastPlace, report.Plan.Changes.Single(c => c.Club == seals.Name).PositionAfter);
        Assert.Equal(slowPlace, report.Plan.Changes.Single(c => c.Club == bialik.Name).PositionAfter);
    }
}
