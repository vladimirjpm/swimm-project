using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Правило «мировые свежее национальных» (решение Влада 07.12.2026): страны отстают, если
/// мировые применены позже последней сверки стран или страны не сверялись ни разу.
/// </summary>
public class CountryRunBehindWorldTests
{
    private static readonly DateTime T0 = new(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void WorldNeverApplied_NotBehind() =>
        Assert.Null(CountryRunBehindWorld.Since(null, null));

    [Fact]
    public void CountriesNeverVerified_BehindSinceWorldApply() =>
        Assert.Equal(T0, CountryRunBehindWorld.Since(T0, null));

    [Fact]
    public void WorldAppliedAfterCountries_BehindSinceWorldApply() =>
        Assert.Equal(T0, CountryRunBehindWorld.Since(T0, T0.AddDays(-3)));

    [Fact]
    public void CountriesVerifiedAfterWorld_NotBehind() =>
        Assert.Null(CountryRunBehindWorld.Since(T0, T0.AddHours(2)));

    [Fact]
    public void SameMoment_NotBehind() =>
        Assert.Null(CountryRunBehindWorld.Since(T0, T0));
}
