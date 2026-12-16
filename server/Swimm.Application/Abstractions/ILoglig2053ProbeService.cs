using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Проба темпа loglig.com:2053 (задача <c>loglig-2053-probe</c>, <see cref="Loglig2053ProbeRules"/>): один GET корня :2053
/// мимо выключателей и потолка, но не в «закрыт до». Возвращает исход — фон кладёт его в журнал прогона. Сбой сети не
/// бросает: это исход <see cref="Loglig2053ProbeRules.Error"/>.
/// </summary>
public interface ILoglig2053ProbeService
{
    Task<Loglig2053ProbeOutcome> RunAsync(CancellationToken ct = default);
}
