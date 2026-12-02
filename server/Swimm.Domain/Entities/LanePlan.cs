using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Swimm.Domain.Entities;

/// <summary>Статус плана дорожек: черновик видят только управляющие, опубликованный — участники.</summary>
public static class LanePlanStatus
{
    public const string Draft = "draft";
    public const string Published = "published";
}

/// <summary>
/// План дорожек ЗАНЯТИЯ группы (docs/plans/lane-plans-plan.md, L2; с CF5 плана
/// trainings-coach-flow — занятия, а не даты): сколько дорожек, какой уровень и задание на каждой,
/// кто где плывёт. ПРИВАТНЫЕ данные — <c>Sys_LanePlans</c>, БЕЗ grant <c>swimm_ro</c>. План —
/// СНИМОК: смена уровней или состава группы его не переписывает. Один план на занятие
/// (UNIQUE HubGroupId+Date+Start).
/// </summary>
public class LanePlan
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    public int Id { get; set; }

    public int HubGroupId { get; set; }

    [ForeignKey(nameof(HubGroupId))]
    public HubGroup? HubGroup { get; set; }

    /// <summary>Дата тренировки (календарная, по Израилю).</summary>
    public DateOnly Date { get; set; }

    /// <summary>
    /// Начало занятия, «HH:mm» по стенным часам (CF5): вместе с <see cref="Date"/> — ключ занятия
    /// <c>yyyy-MM-dd-HHmm</c>, тот же, что у ответов. null — старый план «на день», которому миграция
    /// <c>AddLanePlanSessionStart</c> не нашла занятия: только для чтения (архив).
    /// </summary>
    [MaxLength(5)]
    public string? Start { get; set; }

    /// <summary>Сколько дорожек свободно (1..12). Строки дорожек 1..LaneCount есть всегда.</summary>
    public int LaneCount { get; set; }

    [MaxLength(500)]
    public string? Note { get; set; }

    /// <summary>
    /// Лимит людей на дорожку (1..20) — вход перелива по подуровням в Distribute / Auto lanes
    /// (решение Влада 20.10.2026); null — лимита нет, перелива нет.
    /// </summary>
    public int? MaxPerLane { get; set; }

    /// <summary>
    /// Сколько дорожек «Auto-arrange» оставляет пустыми про запас (0..11; решение Влада 14.11.2026,
    /// CF2 плана trainings-coach-flow). Запас держится всегда, и когда дорожек не хватает; людям
    /// остаётся хотя бы одна дорожка.
    /// </summary>
    public int ReservedLanes { get; set; } = 1;

    /// <summary>
    /// Workout занятия одним документом JSON (docs/plans/trainings-coach-flow-plan.md, §5.5, CF6):
    /// сеты, строки и времена по уровням группы; разбирает <c>WorkoutRules</c>. Публикуется вместе
    /// с планом (тот же статус). null — workout нет; тогда дорожки показывают старое
    /// <see cref="LanePlanLane.Workout"/>. CF5 перенесёт ключ плана на занятие — поле едет с ним.
    /// </summary>
    public string? Workout { get; set; }

    /// <summary><see cref="LanePlanStatus.Draft"/> | <see cref="LanePlanStatus.Published"/>.</summary>
    [Required, MaxLength(10)]
    public string Status { get; set; } = LanePlanStatus.Draft;

    /// <summary>Кто завёл план. SetNull при удалении аккаунта — план группы остаётся.</summary>
    public int? CreatedByUserId { get; set; }

    [ForeignKey(nameof(CreatedByUserId))]
    public AppUser? CreatedBy { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<LanePlanLane> Lanes { get; set; } = new List<LanePlanLane>();

    public ICollection<LanePlanSwimmer> Swimmers { get; set; } = new List<LanePlanSwimmer>();

    /// <summary>Лента «Since publishing» (CF8): только у опубликованного плана.</summary>
    public ICollection<LanePlanEvent> Events { get; set; } = new List<LanePlanEvent>();
}

/// <summary>Дорожка плана: уровень (для «Distribute» и подписи) и задание текстом.</summary>
public class LanePlanLane
{
    public int PlanId { get; set; }

    public LanePlan? Plan { get; set; }

    /// <summary>Номер дорожки, 1..LaneCount плана.</summary>
    public int LaneNo { get; set; }

    /// <summary>Уровень этой же группы (проверяет сервис); удалили уровень — SET NULL, подпись пропадает.</summary>
    public int? LevelId { get; set; }

    public HubGroupLevel? Level { get; set; }

    /// <summary>
    /// Задание на дорожку обычным текстом — СТАРОЕ поле: с CF6 workout один на занятие
    /// (<see cref="LanePlan.Workout"/>); новый редактор его не правит, прошлые планы показывают как раньше.
    /// </summary>
    [MaxLength(4000)]
    public string? Workout { get; set; }
}

/// <summary>
/// Пловец в плане. <see cref="LaneNo"/> задан — на дорожке; null — «Unassigned» (пришёл, не
/// разложен). Строки нет вовсе — «Not today» (снят тренером). Флагов для корзин не нужно.
/// </summary>
public class LanePlanSwimmer
{
    public int PlanId { get; set; }

    public LanePlan? Plan { get; set; }

    public int SwimmerId { get; set; }

    public Swimmer? Swimmer { get; set; }

    public int? LaneNo { get; set; }

    /// <summary>Порядок внутри дорожки (кто ведёт) — как прислал редактор.</summary>
    public int OrderNo { get; set; }

    /// <summary>
    /// С какой дорожки тренер перенёс пловца в ОПУБЛИКОВАННОМ плане (Т1б, золотая метка «тебя
    /// перенесли»). Пишется при сохранении, если дорожка сменилась; правки черновика не считаются.
    /// null — не переносили (или переносили из Unassigned — это «поставили», а не «перенесли»).
    /// </summary>
    public int? MovedFromLaneNo { get; set; }

    /// <summary>Когда перенесли (UTC) — сравнивается с <c>HubGroupUserSeen.LanesSeenAt</c> зрителя.</summary>
    public DateTime? MovedAt { get; set; }

    /// <summary>
    /// Закреплён на своей дорожке (docs/plans/trainings-coach-flow-plan.md, CF2): тренер перенёс
    /// пловца руками — «Auto-arrange» его не двигает. Только у стоящего на дорожке; в Unassigned
    /// закрепления нет (сбрасывает <c>LanePlanRules.Normalize</c>).
    /// </summary>
    public bool Pinned { get; set; }

    /// <summary>
    /// Заплыв пловца на его дорожке (потоки занятия, этап 3 — §5.5 плана trainings-coach-flow): клетка
    /// сетки «заплыв × дорожка» у дорожки потока вида «заплывы». 1 — первый заплыв; быстрые плывут в
    /// последнем. null — пловец стоит на дорожке списком (обычный поток и планы до этапа 3).
    /// Клетка одна на пловца: (план, дорожка, заплыв) уникальны — отложенное ограничение
    /// <c>UQ_LanePlanSwimmers_Cell</c> в миграции (обмен клетками идёт несколькими UPDATE).
    /// Что дорожка — потока «заплывы» и номер не больше числа заплывов, решается при ЧТЕНИИ
    /// (<c>WorkoutRules.EffectiveHeat</c>): workout и план сохраняются разными запросами.
    /// </summary>
    public int? HeatNo { get; set; }
}
