using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Data.Configurations;

// Счётчик запросов к loglig.com:2053 (docs/plans/loglig-week-budget-plan.md §4) — Sys_-таблица, БЕЗ grant swimm_ro,
// не в seed-tables: счёт свой у каждой базы. Пишется сырым UPSERT мимо трекера (Loglig2053CountStore).
internal sealed class Loglig2053CountConfiguration : IEntityTypeConfiguration<Loglig2053Count>
{
    public void Configure(EntityTypeBuilder<Loglig2053Count> entity)
    {
        entity.ToTable("Sys_Loglig2053Counts");
        entity.HasKey(e => new { e.Day, e.Process, e.Job, e.Kind, e.Level });
        entity.Property(e => e.Process).HasMaxLength(16);
        entity.Property(e => e.Job).HasMaxLength(64);
        entity.Property(e => e.Kind).HasMaxLength(16);
        // Отдельный индекс по Day не нужен: ключ начинается с Day (чистка и сумма дня идут по нему).
    }
}

// «:2053 закрыт до» по процессу (П1, §5) — Sys_, без гранта swimm_ro, не в seed-tables.
internal sealed class Loglig2053BlockConfiguration : IEntityTypeConfiguration<Loglig2053Block>
{
    public void Configure(EntityTypeBuilder<Loglig2053Block> entity)
    {
        entity.ToTable("Sys_Loglig2053Blocks");
        entity.HasKey(e => e.Process);
        entity.Property(e => e.Process).HasMaxLength(16);
        entity.Property(e => e.RetryAfterRaw).HasMaxLength(200);
    }
}

// Ночная очередь :2053 (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §5) — Sys_, без гранта swimm_ro, не в seed-tables:
// очередь своя у каждой базы. Элемент ставится один раз: UNIQUE (Kind, OrgCompId, DayId), DayId NULL — значение.
internal sealed class LogligNightItemConfiguration : IEntityTypeConfiguration<LogligNightItem>
{
    public void Configure(EntityTypeBuilder<LogligNightItem> entity)
    {
        entity.ToTable("Sys_LogligNightQueue", t =>
        {
            t.HasCheckConstraint("CK_Sys_LogligNightQueue_Kind", @"""Kind"" IN ('heat-pages', 'gender-card', 'scale', 'splits')");
            t.HasCheckConstraint("CK_Sys_LogligNightQueue_State", @"""State"" IN ('pending', 'partial', 'done', 'gave-up')");
        });
        entity.HasKey(e => e.Id);
        entity.Property(e => e.Kind).HasMaxLength(16);
        entity.Property(e => e.State).HasMaxLength(12);
        entity.Property(e => e.LastNote).HasMaxLength(500);
        entity.HasIndex(e => new { e.Kind, e.OrgCompId, e.DayId }).IsUnique().AreNullsDistinct(false);
        // Ночь берёт живые элементы старыми первыми.
        entity.HasIndex(e => new { e.State, e.QueuedAt });
    }
}
