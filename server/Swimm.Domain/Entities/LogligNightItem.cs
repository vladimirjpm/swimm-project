namespace Swimm.Domain.Entities;

/// <summary>
/// Элемент ночной очереди :2053 (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §5): работа «по соревнованию», которую
/// ночная служба <c>loglig-rows-night</c> делает в остаток дня — страницы заплывов (игроки без loglig-id), пол с карточек,
/// шкала очков зачёта. Помнит, какие страницы остались, сколько потрачено и сколько ночей подряд без продвижения.
/// Порядок очереди — <see cref="QueuedAt"/>, старые первыми. Смена клуба и предложения loglig-id очередью считают свои
/// таблицы. Sys_, приватная, БЕЗ гранта swimm_ro и НЕ в seed-tables.
/// </summary>
public class LogligNightItem
{
    public int Id { get; set; }

    /// <summary><c>heat-pages</c> / <c>gender-card</c> / <c>scale</c> (CHECK).</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>compID isr.org.il соревнования; у дня-соседа Р124 — compID события или 0.</summary>
    public int OrgCompId { get; set; }

    /// <summary>Только у дня-соседа Р124: прогон по одному дню.</summary>
    public int? DayId { get; set; }

    /// <summary>Номер соревнования на loglig (у дня-соседа — номер соседа); null — берётся из «Входящих» по compID.</summary>
    public int? LogligId { get; set; }

    /// <summary><c>pending</c> / <c>partial</c> / <c>done</c> / <c>gave-up</c> (CHECK).</summary>
    public string State { get; set; } = "pending";

    /// <summary>Когда поставлено (UTC).</summary>
    public DateTime QueuedAt { get; set; }

    /// <summary><c>heat-pages</c>: номера дисциплин loglig, которые ещё надо прочитать (JSON-массив); null — плана нет.</summary>
    public string? PagesJson { get; set; }

    /// <summary>Сколько страниц было в плане.</summary>
    public int PagesTotal { get; set; }

    /// <summary>Запросов к :2053, потраченных на элемент за все ночи.</summary>
    public int Requests { get; set; }

    /// <summary>Ночей, когда элемент брали.</summary>
    public int Nights { get; set; }

    /// <summary>Ночей подряд без продвижения (ни одной прочитанной страницы / карточки).</summary>
    public int IdleNights { get; set; }

    /// <summary>Когда брали последний раз (UTC).</summary>
    public DateTime? LastRunAt { get; set; }

    /// <summary>Итог последней ночи словами.</summary>
    public string? LastNote { get; set; }
}
