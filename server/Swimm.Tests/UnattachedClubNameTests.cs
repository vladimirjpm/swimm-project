using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>«Лично» в графе клуба — пловец без клуба, а не клуб.</summary>
public class UnattachedClubNameTests
{
    [Theory]
    [InlineData("лично")]
    [InlineData(" Лично ")]
    [InlineData("Лично, Москва")]
    [InlineData("ЛИЧНО (Тула)")]
    public void Unattached(string name) => Assert.True(UnattachedClubName.Matches(name));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Личность, Москва")]
    [InlineData("СК \"Отлично\" Тула")]
    [InlineData("Динамо, Москва")]
    public void RealClub(string? name) => Assert.False(UnattachedClubName.Matches(name));
}
