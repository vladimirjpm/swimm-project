using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Swimm.Domain.Entities;

/// <summary>
/// Соревнование, как его видит ВНЕШНИЙ источник (docs/plans/data-sources-plan.md §5): строка архива
/// сайта-источника, а не наше <see cref="Competition"/>. Первый источник — <c>swim4you</c>
/// (архив https://swim4you.ru/results). Ключ — пара (<see cref="SourceKey"/>, <see cref="ExternalKey"/>).
/// Документы соревнования — <see cref="SourceDocument"/>.
///
/// Sys_-таблица: в прод-наполнение не едет, swimm_ro не видит.
/// </summary>
public class SourceCompetition
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    /// <summary>Ключ источника: <c>swim4you</c>. Список — <c>Swimm.Application.Sources.SourceKeys</c>.</summary>
    [Required, MaxLength(32)]
    public string SourceKey { get; set; } = string.Empty;

    /// <summary>Ключ соревнования у источника: у swim4you — хвост адреса события (<c>mad-wave-challenge-2026-ruza</c>).</summary>
    [Required, MaxLength(200)]
    public string ExternalKey { get; set; } = string.Empty;

    /// <summary>ISO alpha-3 страны источника (<c>RUS</c>) — первый сегмент пути в папке Azure.</summary>
    [Required, MaxLength(3)]
    public string Country { get; set; } = string.Empty;

    [Required, MaxLength(300)]
    public string Title { get; set; } = string.Empty;

    [MaxLength(200)]
    public string? City { get; set; }

    /// <summary>Даты, как напечатаны у источника: «31 окт. - 1 нояб. 2026».</summary>
    [MaxLength(100)]
    public string? DateLabel { get; set; }

    /// <summary>Первый день, разобранный из <see cref="DateLabel"/>; null — не разобрался.</summary>
    public DateOnly? DateStart { get; set; }

    /// <summary>Страница соревнования у источника.</summary>
    [MaxLength(500)]
    public string? EventUrl { get; set; }

    public DateTime FirstSeenAt { get; set; }

    /// <summary>Когда соревнование последний раз было в списке источника (UTC).</summary>
    public DateTime LastSeenAt { get; set; }

    /// <summary>
    /// Когда за документами этого соревнования последний раз ходили к источнику (UTC). По нему
    /// держится правило «одно соревнование — не чаще раза в <c>SourceDocsCompetitionGapHours</c>».
    /// </summary>
    public DateTime? LastPulledAt { get; set; }

    /// <summary>
    /// Есть ли у соревнования файл Lenex (структурные результаты Splash): <c>unknown</c> — ещё не
    /// проверяли, <c>absent</c> — нет, <c>present</c> — есть, не скачан, <c>downloaded</c> — есть и скачан.
    /// Значения — <c>Swimm.Application.Sources.SourceLenexStatuses</c> (CHECK в конфигурации должен
    /// совпадать). Сам файл — строка <see cref="SourceDocument"/> вида <c>lenex</c>.
    /// </summary>
    [Required, MaxLength(16)]
    public string LenexStatus { get; set; } = "unknown";

    /// <summary>Когда наличие Lenex последний раз проверяли у источника (UTC); null — ни разу.</summary>
    public DateTime? LenexCheckedAt { get; set; }

    /// <summary>
    /// Когда страницу соревнования (<see cref="EventUrl"/>) последний раз читали ради раздела
    /// «Документы» (UTC); null — ни разу. Правило повтора — <c>SourceDocRules.IsEventPageDue</c>.
    /// </summary>
    public DateTime? EventPageCheckedAt { get; set; }

    public List<SourceDocument> Documents { get; set; } = [];
}
