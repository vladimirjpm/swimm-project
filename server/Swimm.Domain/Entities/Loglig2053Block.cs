namespace Swimm.Domain.Entities;

/// <summary>
/// «:2053 закрыт до» по процессу (П1, docs/plans/loglig-week-budget-plan.md §5): после 429 от <c>loglig.com:2053</c>
/// срок из <c>Retry-After</c> (не меньше <c>LogligBlockPauseMinutes</c>, не больше 14 суток) пишется сюда, чтобы
/// переждать его и после перезапуска. Открывается само, по сроку; строка остаётся до следующего 429.
/// Sys_, приватная, БЕЗ гранта swimm_ro и НЕ в seed-tables.
/// </summary>
public class Loglig2053Block
{
    /// <summary>prod / prodadmin / local (<c>Loglig2053Process</c>). Ключ.</summary>
    public string Process { get; set; } = string.Empty;

    /// <summary>До какого момента (UTC) процесс не ходит на :2053.</summary>
    public DateTime Until { get; set; }

    /// <summary>Заголовок <c>Retry-After</c> как прислали; null — заголовка не было.</summary>
    public string? RetryAfterRaw { get; set; }

    /// <summary>Когда записано (UTC) — момент ответа 429.</summary>
    public DateTime SetAt { get; set; }
}
