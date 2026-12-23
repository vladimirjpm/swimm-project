namespace Swimm.Application.Mapping;

/// <summary>
/// Две полные даты рождения при одном имени (Р147). В протоколах 2025–2026 годов у 11 карточек из 4565 даты
/// разошлись: где клуб тот же — отличался только день или только месяц (опечатка в заявке), где и день, и
/// месяц — клубы разные (тёзки). Поэтому одна дата сама по себе не доказательство, что люди разные.
/// </summary>
public static class BirthDateRule
{
    /// <summary>Похоже на опечатку: год тот же, а разошёлся только день, только месяц или они переставлены.</summary>
    public static bool LooksLikeTypo(DateOnly a, DateOnly b) =>
        a != b && a.Year == b.Year
        && (a.Day == b.Day || a.Month == b.Month || (a.Day == b.Month && a.Month == b.Day));

    /// <summary>Разные люди: даты разные, и опечаткой при том же клубе это не объяснить.</summary>
    public static bool DifferentPeople(DateOnly a, DateOnly b, bool sameClub) =>
        a != b && !(sameClub && LooksLikeTypo(a, b));
}
