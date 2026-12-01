using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Data.Configurations;

// Уровни пловцов группы — оценка тренера, ПРИВАТНЫЕ данные, Sys_-таблица БЕЗ grant swimm_ro
// (docs/plans/lane-plans-plan.md). Rank НЕ уникален: список сохраняется целиком с новой
// нумерацией, и уникальный индекс падал бы на перестановке «1↔2» посреди UPDATE.
internal sealed class HubGroupLevelConfiguration : IEntityTypeConfiguration<HubGroupLevel>
{
    public void Configure(EntityTypeBuilder<HubGroupLevel> entity)
    {
        entity.ToTable("Sys_HubGroupLevels");
        entity.HasIndex(e => new { e.HubGroupId, e.Rank });
        // Цель составного FK уровня пловца: уровень обязан быть из той же группы.
        entity.HasAlternateKey(e => new { e.HubGroupId, e.Id });

        entity.HasOne(e => e.HubGroup)
            .WithMany()
            .HasForeignKey(e => e.HubGroupId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasCheckConstraint("CK_HubGroupLevels_SubLevels", @"""SubLevels"" BETWEEN 1 AND 5");
    }
}

// Уровень пловца: ключ (HubGroupId, SwimmerId), а не строка состава — клубная пересборка
// удаляет и заводит HubGroupMembers заново. Удаление уровня → пловец «без уровня» (cascade).
internal sealed class HubGroupSwimmerLevelConfiguration : IEntityTypeConfiguration<HubGroupSwimmerLevel>
{
    public void Configure(EntityTypeBuilder<HubGroupSwimmerLevel> entity)
    {
        entity.ToTable("Sys_HubGroupSwimmerLevels");
        entity.HasKey(e => new { e.HubGroupId, e.SwimmerId });
        entity.HasIndex(e => new { e.HubGroupId, e.LevelId });

        entity.HasOne(e => e.HubGroup)
            .WithMany()
            .HasForeignKey(e => e.HubGroupId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.Swimmer)
            .WithMany()
            .HasForeignKey(e => e.SwimmerId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.Level)
            .WithMany()
            .HasForeignKey(e => new { e.HubGroupId, e.LevelId })
            .HasPrincipalKey(l => new { l.HubGroupId, l.Id })
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasCheckConstraint("CK_HubGroupSwimmerLevels_SubLevel", @"""SubLevel"" IS NULL OR ""SubLevel"" BETWEEN 1 AND 5");
    }
}

// Уровень аккаунта без пловца (Ш3.1) — пара к Sys_HubGroupSwimmerLevels, тот же составной
// FK на уровень этой же группы; удаление уровня → «без уровня» (cascade).
internal sealed class HubGroupAccountLevelConfiguration : IEntityTypeConfiguration<HubGroupAccountLevel>
{
    public void Configure(EntityTypeBuilder<HubGroupAccountLevel> entity)
    {
        entity.ToTable("Sys_HubGroupAccountLevels");
        entity.HasKey(e => new { e.HubGroupId, e.UserId });
        entity.HasIndex(e => new { e.HubGroupId, e.LevelId });
        entity.HasIndex(e => e.UserId);

        entity.HasOne(e => e.HubGroup)
            .WithMany()
            .HasForeignKey(e => e.HubGroupId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.User)
            .WithMany()
            .HasForeignKey(e => e.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.Level)
            .WithMany()
            .HasForeignKey(e => new { e.HubGroupId, e.LevelId })
            .HasPrincipalKey(l => new { l.HubGroupId, l.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

// План дорожек занятия — ПРИВАТНЫЕ данные группы, Sys_-таблицы БЕЗ grant swimm_ro
// (docs/plans/lane-plans-plan.md, L2). План — снимок: удаление уровня только снимает
// подпись с дорожки (SET NULL), уход пловца из состава план не трогает.
// Ключ — занятие (группа + дата + начало, CF5 плана trainings-coach-flow). NULLS NOT DISTINCT:
// план дня без занятия (Start null, архив) тоже один на дату.
internal sealed class LanePlanConfiguration : IEntityTypeConfiguration<LanePlan>
{
    public void Configure(EntityTypeBuilder<LanePlan> entity)
    {
        entity.ToTable("Sys_LanePlans");
        entity.HasIndex(e => new { e.HubGroupId, e.Date, e.Start }).IsUnique().AreNullsDistinct(false);

        entity.HasOne(e => e.HubGroup)
            .WithMany()
            .HasForeignKey(e => e.HubGroupId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.CreatedBy)
            .WithMany()
            .HasForeignKey(e => e.CreatedByUserId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasCheckConstraint("CK_LanePlans_Status", @"""Status"" IN ('draft', 'published')");
        entity.HasCheckConstraint("CK_LanePlans_LaneCount", @"""LaneCount"" BETWEEN 1 AND 12");
        entity.HasCheckConstraint("CK_LanePlans_MaxPerLane", @"""MaxPerLane"" IS NULL OR ""MaxPerLane"" BETWEEN 1 AND 20");
        entity.HasCheckConstraint("CK_LanePlans_ReservedLanes", @"""ReservedLanes"" BETWEEN 0 AND 11");
        entity.HasCheckConstraint("CK_LanePlans_Start", @"""Start"" IS NULL OR ""Start"" ~ '^([01][0-9]|2[0-3]):[0-5][0-9]$'");
    }
}

internal sealed class LanePlanLaneConfiguration : IEntityTypeConfiguration<LanePlanLane>
{
    public void Configure(EntityTypeBuilder<LanePlanLane> entity)
    {
        entity.ToTable("Sys_LanePlanLanes");
        entity.HasKey(e => new { e.PlanId, e.LaneNo });
        entity.HasIndex(e => e.LevelId);

        entity.HasOne(e => e.Plan)
            .WithMany(p => p.Lanes)
            .HasForeignKey(e => e.PlanId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.Level)
            .WithMany()
            .HasForeignKey(e => e.LevelId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasCheckConstraint("CK_LanePlanLanes_LaneNo", @"""LaneNo"" >= 1");
    }
}

// Пловец плана. Нет FK (PlanId, LaneNo) → дорожка: при сокращении числа дорожек пловцов
// сначала переносят, и EF пришлось бы угадывать порядок команд; границы держит сервис.
internal sealed class LanePlanSwimmerConfiguration : IEntityTypeConfiguration<LanePlanSwimmer>
{
    public void Configure(EntityTypeBuilder<LanePlanSwimmer> entity)
    {
        entity.ToTable("Sys_LanePlanSwimmers");
        entity.HasKey(e => new { e.PlanId, e.SwimmerId });
        entity.HasIndex(e => e.SwimmerId);

        entity.HasOne(e => e.Plan)
            .WithMany(p => p.Swimmers)
            .HasForeignKey(e => e.PlanId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.Swimmer)
            .WithMany()
            .HasForeignKey(e => e.SwimmerId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasCheckConstraint("CK_LanePlanSwimmers_LaneNo", @"""LaneNo"" IS NULL OR ""LaneNo"" >= 1");
        // Заплыв — только у стоящего на дорожке (потоки занятия, этап 3). Уникальность клетки
        // (PlanId, LaneNo, HeatNo) — отложенное ограничение UQ_LanePlanSwimmers_Cell, заведённое SQL в
        // миграции AddRaceHeats: обычный уникальный индекс падал бы на обмене клетками посреди UPDATE.
        entity.HasCheckConstraint("CK_LanePlanSwimmers_HeatNo",
            @"""HeatNo"" IS NULL OR (""HeatNo"" BETWEEN 1 AND 20 AND ""LaneNo"" IS NOT NULL)");
    }
}

// Лента «Since publishing» опубликованного плана (CF8 плана trainings-coach-flow) — Sys_, БЕЗ grant
// swimm_ro. Удаление плана уносит ленту; удаление пловца — его строки (склейка пловцов переносит их
// на канонического, SwimmerMergeService); удаление аккаунта только стирает автора.
internal sealed class LanePlanEventConfiguration : IEntityTypeConfiguration<LanePlanEvent>
{
    public void Configure(EntityTypeBuilder<LanePlanEvent> entity)
    {
        entity.ToTable("Sys_LanePlanEvents");
        entity.HasIndex(e => new { e.PlanId, e.At });
        entity.HasIndex(e => e.SwimmerId);
        entity.HasIndex(e => e.ActorUserId);

        entity.HasOne(e => e.Plan)
            .WithMany(p => p.Events)
            .HasForeignKey(e => e.PlanId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.Swimmer)
            .WithMany()
            .HasForeignKey(e => e.SwimmerId)
            .OnDelete(DeleteBehavior.Cascade);

        entity.HasOne(e => e.Actor)
            .WithMany()
            .HasForeignKey(e => e.ActorUserId)
            .OnDelete(DeleteBehavior.SetNull);

        entity.HasCheckConstraint("CK_LanePlanEvents_Kind",
            @"""Kind"" IN ('published', 'going', 'cant_come', 'moved', 'not_racing', 'racing')");
        entity.HasCheckConstraint("CK_LanePlanEvents_Lanes",
            @"(""FromLane"" IS NULL OR ""FromLane"" >= 0) AND (""ToLane"" IS NULL OR ""ToLane"" >= 0)");
    }
}
