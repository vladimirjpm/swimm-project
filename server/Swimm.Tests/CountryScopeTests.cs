using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Фильтр страны витрины (Р142, решение Влада 21.12.2026): правило <see cref="CountryScope"/> и
/// его применение к списку соревнований. Главное — «Израиль» включает дни БЕЗ страны: так лежит
/// почти вся израильская база, и равенство по коду спрятало бы её.
/// </summary>
public class CountryScopeTests
{
    [Theory]
    [InlineData(null, "ISR")]
    [InlineData("", "ISR")]
    [InlineData("  ", "ISR")]
    [InlineData("isr", "ISR")]
    [InlineData(" rus ", "RUS")]
    [InlineData("all", null)]
    [InlineData("ALL", null)]
    public void Key_EmptyIsHome_AllIsNoFilter(string? raw, string? expected) =>
        Assert.Equal(expected, CountryScope.Key(raw));

    [Fact]
    public void KeyOrAll_EmptyMeansNoFilter_OldEndpointsKeepContract()
    {
        Assert.Null(CountryScope.KeyOrAll(null));
        Assert.Null(CountryScope.KeyOrAll(" "));
        Assert.Equal("ISR", CountryScope.KeyOrAll("isr"));
        Assert.Null(CountryScope.KeyOrAll("all"));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "RUS", true)]
    [InlineData("ISR", null, true)]   // день без страны — израильский
    [InlineData("ISR", "", true)]
    [InlineData("ISR", "ISR", true)]
    [InlineData("ISR", "RUS", false)]
    [InlineData("RUS", "RUS", true)]
    [InlineData("RUS", null, false)]  // чужой стране дни без страны не достаются
    [InlineData("RUS", "ISR", false)]
    public void Matches_HomeIncludesCompetitionsWithoutCountry(string? key, string? code, bool expected) =>
        Assert.Equal(expected, CountryScope.Matches(key, code));

    private sealed class NullCacheService : ICacheService
    {
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveAsync(string key) => Task.CompletedTask;
        public Task InvalidateAllAsync() => Task.CompletedTask;
    }

    private static async Task<SwimmReadDbContext> SeedAsync(string name)
    {
        var db = new SwimmReadDbContext(new DbContextOptionsBuilder<SwimmReadDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);
        var isr = new Country { CountryCode = "ISR", CountryName = "Israel" };
        var rus = new Country { CountryCode = "RUS", CountryName = "Russia" };
        db.Competitions.Add(new Competition { Name = "No country", Date = "01/01/2024", PoolType = "25m" });
        db.Competitions.Add(new Competition { Name = "Israel Open", Country = isr, Date = "02/01/2024", PoolType = "50m" });
        db.Competitions.Add(new Competition { Name = "Ruza", Country = rus, Date = "03/01/2024", PoolType = "25m" });
        await db.SaveChangesAsync();
        return db;
    }

    [Fact]
    public async Task GetSources_Isr_IncludesCompetitionsWithoutCountry()
    {
        await using var db = await SeedAsync(nameof(GetSources_Isr_IncludesCompetitionsWithoutCountry));
        var result = await new ResultRepository(db, new NullCacheService()).GetSourcesAsync("ISR");

        Assert.Equal(2, result.Count);
        Assert.Contains(result, s => s.Name == "No country");
        Assert.Contains(result, s => s.Name == "Israel Open");
    }

    [Fact]
    public async Task GetSources_Rus_OnlyRussian()
    {
        await using var db = await SeedAsync(nameof(GetSources_Rus_OnlyRussian));
        var result = await new ResultRepository(db, new NullCacheService()).GetSourcesAsync("RUS");

        Assert.Equal("Ruza", Assert.Single(result).Name);
    }

    [Fact]
    public async Task InCountry_Query_HomeTakesNullAndIsr_ForeignExact_NullKeyEverything()
    {
        await using var db = await SeedAsync(nameof(InCountry_Query_HomeTakesNullAndIsr_ForeignExact_NullKeyEverything));
        var q = db.Competitions.AsNoTracking();

        Assert.Equal(2, await q.InCountry("ISR").CountAsync());
        Assert.Equal(1, await q.InCountry("RUS").CountAsync());
        Assert.Equal(0, await q.InCountry("FRA").CountAsync());
        Assert.Equal(3, await q.InCountry(null).CountAsync());
    }
}
