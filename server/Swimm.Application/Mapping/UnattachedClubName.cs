namespace Swimm.Application.Mapping;

/// <summary>
/// «Лично» в графе клуба российского протокола («лично», «Лично, Москва»): пловец заявлен сам,
/// без клуба. Это отсутствие клуба, а не клуб — импорт метит такую запись
/// <c>Club.IsPseudo</c>, и клубный зачёт её не видит.
/// </summary>
public static class UnattachedClubName
{
    private const string Word = "лично";

    /// <summary>Имя — слово «лично», одно или с уточнением после него («Лично, Москва»).</summary>
    public static bool Matches(string? clubName)
    {
        var name = clubName?.Trim();
        return name != null
            && name.StartsWith(Word, StringComparison.OrdinalIgnoreCase)
            && (name.Length == Word.Length || !char.IsLetterOrDigit(name[Word.Length]));
    }
}
