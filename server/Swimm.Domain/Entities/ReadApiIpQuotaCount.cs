namespace Swimm.Domain.Entities;

/// <summary>
/// Суточный счёт лимита чтения на адрес (З3г, <c>ReadApiIpQuotaRules</c>): строка на правило и израильские сутки.
/// Sys_, приватная, БЕЗ гранта swimm_ro и НЕ в seed-tables: счёт свой у каждой базы. Хранится
/// <c>ReadApiIpQuotaRules.KeepDays</c> суток.
/// </summary>
public class ReadApiIpQuotaCount
{
    /// <summary>Сеть правила в каноничном виде (<c>141.226.13.176/32</c>, <c>203.0.113.0/24</c>). PK вместе с <see cref="Day"/>.</summary>
    public string Rule { get; set; } = string.Empty;

    /// <summary>Израильские сутки.</summary>
    public DateOnly Day { get; set; }

    /// <summary>Пропущено запросов чтения.</summary>
    public int Used { get; set; }

    /// <summary>Отбито (429) после исчерпания лимита.</summary>
    public int Rejected { get; set; }

    /// <summary>Последняя запись (UTC).</summary>
    public DateTime UpdatedAt { get; set; }
}
