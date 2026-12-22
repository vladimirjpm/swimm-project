using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>Внос русских протоколов: клуб в другом оформлении и дни не по порядку (первый прогон 22.12.2026).</summary>
public class ImportRussianProtocolTests
{
    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private sealed class NullCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveAsync(string key) => Task.CompletedTask;
        public Task InvalidateAllAsync() => Task.CompletedTask;
    }

    private static object Item(string lastName, string club, string date, int lane, string country = "RUS") => new
    {
        country, competition = "Проба", date,
        event_style_name = "Freestyle", event_style_len = "50", event_style_gender = "male",
        pool_type = "25m", position = lane, heat = 1, lane,
        last_name = lastName, first_name = "Пётр", birth_year = 2012, club, time = "00:30.00"
    };

    private static Task<ImportResult> ImportAsync(SwimmDbContext db, params object[] items) =>
        new JsonImportService(db, new NullCache()).ImportAsync(
            new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(items))),
            eventOptions: new ImportEventOptions(EventId: null, NewEventName: "Проба", OverwriteExisting: false));

    [Fact]
    public async Task ClubSpelledDifferently_IsOneClub_InBaseAndInsideFile()
    {
        await using var db = CreateDb(nameof(ClubSpelledDifferently_IsOneClub_InBaseAndInsideFile));
        var russia = new Country { CountryCode = "RUS", CountryName = "Russia" };
        db.Countries.Add(russia);
        await db.SaveChangesAsync();
        db.Clubs.Add(new Club { Name = "СШ \"Олимп\" г. Тула", CountryId = russia.Id });
        await db.SaveChangesAsync();

        var result = await ImportAsync(db,
            Item("Первый", "СШ \"Олимп\" Тула", "06/12/2025", 1),
            Item("Второй", "СШОР г. Тула", "06/12/2025", 2),
            Item("Третий", "СШОР, г.Тула", "06/12/2025", 3));

        Assert.Empty(result.ErrorMessages);
        Assert.Equal(["СШ \"Олимп\" г. Тула", "СШОР г. Тула"],
            await db.Clubs.OrderBy(c => c.Id).Select(c => c.Name).ToListAsync());
    }

    [Theory] // Р145: обрывок узнаётся, только если протокол режет имена, — то есть длиннее 30 знаков в файле нет
    [InlineData("ЦСКА", 2)]
    [InlineData("Общеобразовательная шк. №1 г. Нефтегорск", 3)]
    public async Task ClubNameCutByProtocol_IsFoundByPrefix(string otherClub, int clubs)
    {
        await using var db = CreateDb($"{nameof(ClubNameCutByProtocol_IsFoundByPrefix)}{clubs}");
        var russia = new Country { CountryCode = "RUS", CountryName = "Russia" };
        db.Countries.Add(russia);
        await db.SaveChangesAsync();
        db.Clubs.Add(new Club { Name = "СШОР \"Академия спорта\" Воскресенск", CountryId = russia.Id });
        await db.SaveChangesAsync();

        var result = await ImportAsync(db,
            Item("Первый", "СШОР \"Академия спорта\" Воскрес", "06/12/2025", 1),
            Item("Второй", otherClub, "06/12/2025", 2));

        Assert.Empty(result.ErrorMessages);
        Assert.Equal(clubs, await db.Clubs.CountAsync());
    }

    [Fact]
    public async Task SameSpellingInAnotherCountry_IsAnotherClub()
    {
        await using var db = CreateDb(nameof(SameSpellingInAnotherCountry_IsAnotherClub));
        var other = new Country { CountryCode = "KAZ", CountryName = "Kazakhstan" };
        db.Countries.AddRange(other, new Country { CountryCode = "RUS", CountryName = "Russia" });
        await db.SaveChangesAsync();
        db.Clubs.Add(new Club { Name = "СШ \"Олимп\" г. Тула", CountryId = other.Id });
        await db.SaveChangesAsync();

        await ImportAsync(db, Item("Первый", "СШ \"Олимп\" Тула", "06/12/2025", 1));

        Assert.Equal(2, await db.Clubs.CountAsync());
    }

    [Fact]
    public async Task FileStartsWithSecondDay_DaysAreNumberedByDate()
    {
        await using var db = CreateDb(nameof(FileStartsWithSecondDay_DaysAreNumberedByDate));

        var result = await ImportAsync(db,
            Item("Первый", "СШ Тула", "07/12/2025", 1),
            Item("Второй", "СШ Тула", "06/12/2025", 2),
            Item("Третий", "СШ Тула", "07/12/2025", 3));

        Assert.Empty(result.ErrorMessages);
        var days = await db.Competitions.OrderBy(c => c.DayNumber).ToListAsync();
        Assert.Equal([("06/12/2025", (int?)1), ("07/12/2025", (int?)2)], days.Select(d => (d.Date, d.DayNumber)));
    }
}
