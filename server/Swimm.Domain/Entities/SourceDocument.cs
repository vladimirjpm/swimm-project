using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Swimm.Domain.Entities;

/// <summary>
/// Документ соревнования у внешнего источника: одна строка на ссылку (итоговый протокол, онлайн-
/// результаты, прочее). Статусы и виды — <c>Swimm.Application.Sources.SourceDocStatuses</c> /
/// <c>SourceDocKinds</c> (CHECK в конфигурации должен совпадать). Сам файл лежит в папке Azure
/// (<see cref="BlobPath"/>), здесь — что есть у источника и что с этим сделано.
///
/// Sys_-таблица: в прод-наполнение не едет, swimm_ro не видит.
/// </summary>
public class SourceDocument
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public int SourceCompetitionId { get; set; }
    public SourceCompetition SourceCompetition { get; set; } = null!;

    [Required, MaxLength(32)]
    public string Kind { get; set; } = string.Empty;

    /// <summary>Подпись ссылки у источника: «Итоговый протокол».</summary>
    [MaxLength(200)]
    public string? Label { get; set; }

    [Required, MaxLength(1000)]
    public string Url { get; set; } = string.Empty;

    [Required, MaxLength(32)]
    public string Status { get; set; } = string.Empty;

    /// <summary>Путь в контейнере после скачивания: <c>RUS/20261003_swim4you_…/final-protocol.pdf</c>.</summary>
    [MaxLength(1024)]
    public string? BlobPath { get; set; }

    public long? Size { get; set; }

    /// <summary>SHA-256 содержимого в hex (64).</summary>
    [MaxLength(64)]
    public string? ContentHash { get; set; }

    /// <summary>Заголовок <c>Last-Modified</c> источника (UTC); null — не прислал.</summary>
    public DateTime? SourceLastModifiedAt { get; set; }

    public DateTime FirstSeenAt { get; set; }

    /// <summary>Когда ссылка последний раз была на странице источника (UTC).</summary>
    public DateTime LastSeenAt { get; set; }

    public DateTime? LastAttemptAt { get; set; }

    public DateTime? DownloadedAt { get; set; }

    /// <summary>Сколько раз пробовали скачать.</summary>
    public int Attempts { get; set; }

    /// <summary>Причина последней неудачи.</summary>
    [MaxLength(1000)]
    public string? Error { get; set; }

    /// <summary>
    /// Внесён ли протокол в базу: null — не пробовали, <c>imported</c>, <c>failed</c>
    /// (<c>Swimm.Application.Sources.SourceImportStatuses</c>; CHECK в конфигурации должен совпадать).
    /// </summary>
    [MaxLength(16)]
    public string? ImportStatus { get; set; }

    /// <summary>Когда внос последний раз пробовали (UTC).</summary>
    public DateTime? ImportAttemptAt { get; set; }

    /// <summary>Сколько строк результатов легло в базу; null — не вносили или соревнование уже было в базе.</summary>
    public int? ImportedRows { get; set; }

    /// <summary>Причина неудачного вноса или пометка к удачному («уже было в базе»).</summary>
    [MaxLength(1000)]
    public string? ImportError { get; set; }
}
