using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Swimm.Domain.Entities;

/// <summary>
/// Журнал попыток друга по заданиям «что качать» (Влад, 19.12.2026): после каждой попытки его программа
/// шлёт <c>POST /api/inbox/report</c> — «нашёл» или «не нашёл». По журналу сайт сам считает, сколько раз
/// сегодня уже пробовали и когда просить снова (<c>InboxAttemptRules</c>), вместо счётчиков в <c>links.json</c>.
///
/// Sys_-таблица: в прод-наполнение не едет, swimm_ro не видит.
/// </summary>
[Index(nameof(TaskId), nameof(AttemptedAt))]
public class InboxAttempt
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    /// <summary>Id задания, как в списке <c>tasks</c>: <c>comp16923.SL_ALL</c>, <c>card313120</c> (<c>InboxTaskRules</c>).</summary>
    [Required, MaxLength(64)]
    public string TaskId { get; set; } = string.Empty;

    /// <summary><c>found</c> | <c>not_found</c> (<c>InboxTaskRules.Results</c>).</summary>
    [Required, MaxLength(16)]
    public string Result { get; set; } = string.Empty;

    /// <summary>Ссылка, по которой файл нашёлся (например, документ таканона); null — не сообщили.</summary>
    [MaxLength(1000)]
    public string? Url { get; set; }

    /// <summary>loglig-id соревнования, который сообщил друг; null — не сообщал.</summary>
    public int? LogligId { get; set; }

    public DateTime AttemptedAt { get; set; }

    /// <summary>Каким ключом прислан отчёт (<c>Sys_InboxKeys.Id</c>).</summary>
    public int InboxKeyId { get; set; }
}
