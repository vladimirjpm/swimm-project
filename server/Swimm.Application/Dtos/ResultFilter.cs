namespace Swimm.Application.Dtos;

public class ResultFilter
{
    public string? Competition { get; set; }
    /// <summary>Фильтр по событию (все дни многодневного соревнования).</summary>
    public int? EventId { get; set; }
    /// <summary>Фильтр по конкретному соревнованию (одному дню/однодневному).</summary>
    public int? CompetitionId { get; set; }
    /// <summary>Последнее по дате соревнование (?competitionId=last); если оно — день события, берутся все дни.</summary>
    public bool Latest { get; set; }
    public string? Name { get; set; }
    public string? Club { get; set; }
    public string? StyleName { get; set; }
    public string? Distance { get; set; }
    public string? Gender { get; set; }
    public string? PoolType { get; set; }
    /// <summary>Страна соревнования, alpha-3 (World Aquatics, "ISR"…); null — без фильтра.</summary>
    public string? Country { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }

    /* Параметры paged-режима (фаза 3.2, контракт docs/tasks/phase3-paged-results-contract.md) */

    /// <summary>Клиентский фильтр Age — диапазон ГОДОВ РОЖДЕНИЯ (Swimmer.BirthYear), не возрастов.</summary>
    public int? BirthYearFrom { get; set; }
    public int? BirthYearTo { get; set; }
    /// <summary>Masters-режим фильтра Age: точное совпадение строки Results.AgeGroup ("25-29", …).</summary>
    public string? AgeGroup { get; set; }
    /// <summary>Верхняя граница места: 10 (top) / 3 (podium); null — без фильтра. Маппинг из query — в контроллере.</summary>
    public int? PositionMax { get; set; }
    /// <summary>Зеркало клиентской семантики: top ОСТАВЛЯЕТ строки без места (DSQ/DNS), podium — исключает.</summary>
    public bool PositionKeepUnranked { get; set; }
    /// <summary>Конкретный день события: CompetitionDate == дата.</summary>
    public DateTime? EventDate { get; set; }

    /// <summary>Ограничение по ростеру группы (HubGroups «Competitions» tab) — null = без ограничения.</summary>
    public List<int>? SwimmerIds { get; set; }

    /// <summary>
    /// Считать агрегаты по объединённым местам «Combine All Results» (тоггл на клиенте):
    /// место в общем зачёте дисциплины по всему событию вместо места внутри своего заплыва.
    /// false — как в таблице с выключенным тогглом. Действует только у соревнований
    /// с <c>ShowCombineAllResults</c>: у остальных объединённых мест попросту нет.
    /// </summary>
    public bool Combined { get; set; }

    /// <summary>
    /// Возрастная категория клубного зачёта — ключ категории с полосой (<c>results-youth-team</c>)
    /// или группы протокола (<c>12-13</c>, Россия),
    /// правило <c>AgeBandRule</c>. Действует ТОЛЬКО в клубном зачёте (<c>/api/club-summary</c>):
    /// строки отбираются до подсчёта, места и очки не пересчитываются. null — все возраста.
    /// </summary>
    public string? AgeBand { get; set; }
}
