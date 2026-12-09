using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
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
