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
    /// Плюс помеченные «затянуто без :2053» (<c>Competitions.Loglig2053SkippedAt</c>) с теми же условиями — вне
    /// окна, одна попытка ночью после пометки (10.12.2026).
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

    /// <summary>
    /// Без запросов: дни, которых ждёт обход, пометить «затянуто без :2053» — уровень 1 обход не пускает, а за
    /// 3 дня они выпали бы из окна. Возвращает, сколько помечено впервые.
    /// </summary>
    Task<int> MarkPendingAsync(CancellationToken ct = default);
}
