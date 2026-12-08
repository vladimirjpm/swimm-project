using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Ночная служба <see cref="JobNames.LogligRowsNight"/>: кого обойти. Только база, без сети.
/// </summary>
public interface ILogligRowsNightService
{
    /// <summary>
    /// Дни, затянутые за последние <see cref="LogligRowsNightRules.LookbackDays"/> дня, у которых есть
    /// личные строки и ни у одной нет игрока loglig, — сырьё для <see cref="LogligRowsNightRules.Plan"/>.
    /// </summary>
    Task<IReadOnlyList<LogligRowsNightDay>> PendingDaysAsync(DateTime nowUtc, CancellationToken ct = default);
}

/// <summary>
/// Прогон ночной службы: план, затем по каждому старту шаг игроков по строкам (Р122 + привязка Р132)
/// и пол с карточек loglig (Р125) — те же сервисы, что у results-auto после импорта, каждый в своём
/// скоупе. Сбой одного старта не останавливает остальных; отмена — наружу.
/// </summary>
public interface ILogligRowsNightRunner
{
    Task<LogligRowsNightReport> RunAsync(CancellationToken ct = default);
}
