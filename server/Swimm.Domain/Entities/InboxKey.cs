using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Swimm.Domain.Entities;

/// <summary>
/// Ключ к API «что качать» для человека, который вручную скачивает файлы с loglig
/// (docs/plans/azure-inbox-plan.md §7-бис, этап И3-бис): <c>GET /api/inbox/status?user=&lt;ключ&gt;</c>.
///
/// 🔐 Хранится ТОЛЬКО отпечаток ключа (SHA-256, hex) — как у <see cref="UserSecurityToken"/>:
/// сам ключ показывается один раз при выдаче (CLI <c>--inbox-key-create</c>) и в базе не лежит.
/// Ключ API ≠ ключ SAS к Blob: отзыв одного другое не трогает.
///
/// Sys_-таблица: в прод-наполнение не едет, swimm_ro не видит.
/// </summary>
[Index(nameof(KeyHash), IsUnique = true)]
public class InboxKey
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    /// <summary>Чей ключ — для людей («друг Влада»). Не секрет.</summary>
    [Required, MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>SHA-256 ключа в hex (64 символа, нижний регистр).</summary>
    [Required, MaxLength(64)]
    public string KeyHash { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>После этого момента ключ не принимается.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>Когда отозван; null — действует (если не истёк срок).</summary>
    public DateTime? RevokedAt { get; set; }

    /// <summary>Последний успешный вход по ключу; null — ни разу.</summary>
    public DateTime? LastUsedAt { get; set; }
}
