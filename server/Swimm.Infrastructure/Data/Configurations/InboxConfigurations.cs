using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Data.Configurations;

// Sys_-таблица: ключи API «что качать» (docs/plans/azure-inbox-plan.md §7-бис). Публичной роли
// не нужна, в прод-наполнение не едет (server/db/seed-tables.txt, раздел «НЕ переносится»).
internal sealed class InboxKeyConfiguration : IEntityTypeConfiguration<InboxKey>
{
    public void Configure(EntityTypeBuilder<InboxKey> entity)
    {
        entity.ToTable("Sys_InboxKeys");
    }
}

// Sys_-таблица: журнал папки Azure (docs/plans/azure-inbox-plan.md §4, И1). Одна строка на версию файла.
internal sealed class InboxFileConfiguration : IEntityTypeConfiguration<InboxFile>
{
    /// <summary>Тело CHECK по статусам: список берётся из <see cref="InboxFileStatuses.All"/>, расхождения быть не может.</summary>
    internal static string StatusCheckSql =>
        @"""Status"" IN (" + string.Join(", ", InboxFileStatuses.All.Select(s => $"'{s}'")) + ")";

    public void Configure(EntityTypeBuilder<InboxFile> entity)
    {
        entity.ToTable("Sys_InboxFiles", t => t.HasCheckConstraint("CK_Sys_InboxFiles_Status", StatusCheckSql));
        entity.HasIndex(e => new { e.Path, e.ETag }).IsUnique();
        entity.HasIndex(e => e.ContentHash);
        entity.HasIndex(e => e.OrgCompId);
    }
}
