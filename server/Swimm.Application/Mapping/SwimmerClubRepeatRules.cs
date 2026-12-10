namespace Swimm.Application.Mapping;

/// <summary>
/// Повторная сверка старых кандидатов смены клуба (этап 3, спецификация §6): кандидат с вердиктом, которого сверяли
/// не раньше чем неделю назад, ждёт. Чистые правила; отбор и порядок — в <c>SwimmerClubLogligCheckService</c>.
/// </summary>
public static class SwimmerClubRepeatRules
{
    /// <summary>Один и тот же кандидат — не чаще раза в стольких днях (решение 3-4).</summary>
    public const int RecheckAfterDays = 7;

    /// <summary>Кандидата пора сверить заново: вердикт есть, сверяли, и это было давно.</summary>
    public static bool Due(string? verdict, DateTime? checkedAt, DateTime nowUtc) =>
        verdict is not null && checkedAt is DateTime at && at <= nowUtc.AddDays(-RecheckAfterDays);

    /// <summary>Граница: сверенные раньше неё — к повторной сверке.</summary>
    public static DateTime Cutoff(DateTime nowUtc) => nowUtc.AddDays(-RecheckAfterDays);
}
