using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Swimm.Domain.Entities;

/// <summary>
/// Журнал папки Azure (docs/plans/azure-inbox-plan.md §4, этап И1): одна строка на ВЕРСИЮ файла
/// (путь + ETag). В Blob файл не трогаем: истина в журнале, Blob — склад.
/// Статусы — <c>Swimm.Application.Inbox.InboxFileStatuses</c> (CHECK в конфигурации должен совпадать).
///
/// Sys_-таблица: в прод-наполнение не едет, swimm_ro не видит.
/// </summary>
public class InboxFile
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    /// <summary>Путь в контейнере: <c>ISR/20261210_comp16929_loglig16322_…/файл.pdf</c>.</summary>
    [Required, MaxLength(1024)]
    public string Path { get; set; } = string.Empty;

    /// <summary>ETag версии файла в Blob.</summary>
    [Required, MaxLength(128)]
    public string ETag { get; set; } = string.Empty;

    /// <summary>SHA-256 содержимого в hex (64); null — файл не читали (отказ до чтения).</summary>
    [MaxLength(64)]
    public string? ContentHash { get; set; }

    public long Size { get; set; }

    /// <summary>Когда файл изменён в Blob (UTC).</summary>
    public DateTime BlobLastModifiedAt { get; set; }

    /// <summary>Когда обход увидел эту версию (UTC).</summary>
    public DateTime SeenAt { get; set; }

    /// <summary>ISO alpha-3 — первый сегмент пути.</summary>
    [Required, MaxLength(3)]
    public string Country { get; set; } = string.Empty;

    /// <summary>compID из имени папки; null — в имени нет <c>comp&lt;число&gt;</c>.</summary>
    public int? OrgCompId { get; set; }

    /// <summary>loglig-id из имени папки; null — нет.</summary>
    public int? LogligId { get; set; }

    /// <summary>Распознанный тип файла; в И1 не распознаём — null.</summary>
    [MaxLength(32)]
    public string? Kind { get; set; }

    [Required, MaxLength(32)]
    public string Status { get; set; } = string.Empty;

    /// <summary>Итог текстом: причина отказа, «тот же файл: &lt;путь первой&gt;».</summary>
    [MaxLength(1000)]
    public string? Note { get; set; }

    /// <summary>Прогон журнала (без FK); в И1 не заполняется — у журнала прогонов нет удобного id.</summary>
    public int? JobRunId { get; set; }
}
