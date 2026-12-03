using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Результаты заплывов занятия (потоки занятия, этап 4; docs/plans/trainings-coach-flow-plan.md,
/// §5.5): тренер вводит времена в сетке «заплыв × дорожка», они ложатся во времена тренировки
/// (<c>Sys_TrainingResults</c>) — в ту же строку, куда попала бы ручная заливка. Старты — <c>RaceStarts</c>,
/// правила ввода — <c>RaceTimesRules</c>.
///
/// Права здесь НЕ проверяются: контроллер уже решил, управляющий ли зритель или активный участник
/// (та же аудитория, что у времён тренировок, И16). Данные приватные (Sys_), без кэша.
/// </summary>
public interface IRaceTimesService
{
    /// <summary>
    /// Старты и времена заплывов занятия. null — плана нет (или он черновик, а зритель не управляющий).
    /// Стартов нет (ни один сет потока «заплывы» не отмечен «Timed») — пустые списки.
    /// </summary>
    Task<RaceTimesDto?> GetAsync(int hubGroupId, LanePlanKey key, bool isManager, DateOnly? todayLocal = null);

    /// <summary>
    /// Записать времена пловца на стартах его потока: названные старты — вставить, обновить или
    /// (пустое время) стереть; остальные не трогаются. Сессии времён у занятия ещё нет — заводится.
    /// Отказы: 404 — плана нет; 400 — занятие в будущем, пловец не стоит на дорожке потока «заплывы»,
    /// нет такого старта, время или стиль не разобраны.
    /// </summary>
    Task<RaceTimesSaveResult> SaveAsync(int hubGroupId, LanePlanKey key, int swimmerId, RaceTimesInputDto input,
        int actorUserId, DateOnly? todayLocal = null);
}
