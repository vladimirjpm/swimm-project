namespace Swimm.Domain;

/// <summary>
/// Значения <c>PointRuleClubs.DivisionScheme</c> — схема, по которой правило делит клубные очки
/// соревнования на несколько зачётов. null/пусто — зачёт один, как у всех остальных правил.
/// </summary>
public static class ClubPointDivisions
{
    /// <summary>
    /// «אליפות ישראל לנוער ובוגרים»: юниорам очки за утренние прямые финалы по возрастам, взрослым —
    /// за вечерние финалы по общему месту (регламент зимы 12.2024, loglig doc 2120 §22; разбор —
    /// docs/data-integrity.md, И-72). Считает <c>YouthAdultClubPoints</c>.
    /// </summary>
    public const string YouthAdult = "youth-adult";

    /// <summary>Зачёт юниоров внутри схемы <see cref="YouthAdult"/>.</summary>
    public const string Youth = "youth";

    /// <summary>Зачёт взрослых внутри схемы <see cref="YouthAdult"/>.</summary>
    public const string Adult = "adult";

    /// <summary>Известна ли схема (валидация формы админки). Пусто — «без деления», допустимо.</summary>
    public static bool IsKnown(string? scheme) =>
        string.IsNullOrWhiteSpace(scheme) || scheme.Trim() == YouthAdult;
}
