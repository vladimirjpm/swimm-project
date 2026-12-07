using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Забор стартового протокола соревнования (docs/plans/start-list-plan.md, шаг С4):
/// программа дня + все заплывы → заявки в <c>CompetitionEntries</c>.
/// </summary>
public interface IStartListPullService
{
    /// <summary>
    /// Затянуть стартовый протокол соревнования по его <paramref name="orgCompId"/>
    /// (compID на isr.org.il — идентичность по И7).
    ///
    /// Не бросает на ожидаемых состояниях источника: «посев ещё не сделан» и «у соревнования
    /// нет loglig-id» возвращаются статусом <c>empty</c>, а не исключением — до старта это
    /// нормальная жизнь, а не сбой, и админка должна показывать её спокойно.
    /// </summary>
    Task<StartListPullReport> PullAsync(int orgCompId, CancellationToken ct = default);

    /// <summary>
    /// То же, но с ранней остановкой (07.12.2026): при <paramref name="stopEarlyIfNoSeed"/> первыми
    /// спрашиваются <c>StartListSweepRules.ProbeDisciplines</c> личных заплыва; все пусты —
    /// остальные не запрашиваются, итог «посев ещё не сделан». Так ходит фоновый обход у дальних
    /// стартов (<c>StartListSweepRules.StopEarlyIfNoSeed</c>): посев выкладывают за 12–36 ч до
    /// старта, а спрашивать каждую ночь все заплывы каждого старта окна — сотни запросов к loglig
    /// впустую. Кнопка и CLI ходят полным обходом (перегрузка выше).
    /// </summary>
    Task<StartListPullReport> PullAsync(int orgCompId, bool stopEarlyIfNoSeed, CancellationToken ct);
}
