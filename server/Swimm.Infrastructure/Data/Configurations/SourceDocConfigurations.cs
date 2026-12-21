using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Swimm.Application.Sources;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Data.Configurations;

// Sys_-таблица: соревнования внешних источников (docs/plans/data-sources-plan.md §5). Публичной роли
// не нужна, в прод-наполнение не едет (server/db/seed-tables.txt, раздел «НЕ переносится»).
internal sealed class SourceCompetitionConfiguration : IEntityTypeConfiguration<SourceCompetition>
{
    /// <summary>Тело CHECK — из списка в Application.</summary>
    internal static string LenexStatusCheckSql =>
        @"""LenexStatus"" IN (" + string.Join(", ", SourceLenexStatuses.All.Select(v => $"'{v}'")) + ")";

    public void Configure(EntityTypeBuilder<SourceCompetition> entity)
    {
        entity.ToTable("Sys_SourceCompetitions", t =>
            t.HasCheckConstraint("CK_Sys_SourceCompetitions_LenexStatus", LenexStatusCheckSql));
        entity.HasIndex(e => new { e.SourceKey, e.ExternalKey }).IsUnique();
        entity.Property(e => e.LenexStatus).HasDefaultValue(SourceLenexStatuses.Unknown);
    }
}

// Sys_-таблица: документы этих соревнований и что с ними сделано. Одна строка на ссылку.
internal sealed class SourceDocumentConfiguration : IEntityTypeConfiguration<SourceDocument>
{
    /// <summary>Тела CHECK — из списков в Application: расхождения с кодом быть не может.</summary>
    internal static string StatusCheckSql => In("Status", SourceDocStatuses.All);
    internal static string KindCheckSql => In("Kind", SourceDocKinds.All);
    internal static string ImportStatusCheckSql => @"""ImportStatus"" IS NULL OR " + In("ImportStatus", SourceImportStatuses.All);

    public void Configure(EntityTypeBuilder<SourceDocument> entity)
    {
        entity.ToTable("Sys_SourceDocuments", t =>
        {
            t.HasCheckConstraint("CK_Sys_SourceDocuments_Status", StatusCheckSql);
            t.HasCheckConstraint("CK_Sys_SourceDocuments_Kind", KindCheckSql);
            t.HasCheckConstraint("CK_Sys_SourceDocuments_ImportStatus", ImportStatusCheckSql);
        });
        entity.HasIndex(e => new { e.SourceCompetitionId, e.Url }).IsUnique();
        entity.HasIndex(e => e.Status);
        entity.HasIndex(e => e.ContentHash);

        entity.HasOne(e => e.SourceCompetition)
            .WithMany(c => c.Documents)
            .HasForeignKey(e => e.SourceCompetitionId)
            .OnDelete(DeleteBehavior.Cascade);
    }

    private static string In(string column, IReadOnlyList<string> values) =>
        $@"""{column}"" IN (" + string.Join(", ", values.Select(v => $"'{v}'")) + ")";
}
