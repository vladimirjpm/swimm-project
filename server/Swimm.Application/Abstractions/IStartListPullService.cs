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
    /// То же, но экономным режимом фонового обхода (<see cref="StartListPullOptions"/>): ранняя остановка
    /// у дальних стартов (07.12.2026) и «сначала SL» — общий стартовый лист дня одним запросом, по
    /// заплывам только если он изменился (08.12.2026). Посев выкладывают за 12–36 ч до старта, а
    /// спрашивать каждый тик все заплывы каждого старта окна — сотни запросов к loglig впустую (429).
    /// Кнопка и CLI ходят полным обходом (перегрузка выше).
    /// </summary>
    Task<StartListPullReport> PullAsync(int orgCompId, StartListPullOptions options, CancellationToken ct);

    /// <summary>
    /// Загрузить стартовый протокол из PDF общего листа дня («SL»), который админ скачал в браузере
    /// (09.12.2026: страницы loglig.com:2053 отвечают нашему клиенту 429). Сеть не трогает: сверка
    /// и применение — те же, что у забора со страниц; скоуп — события из файла. Номер заплыва loglig
    /// берётся из прошлого забора по номеру события; не было его — временный отрицательный, который
    /// следующий удачный забор со страниц заменит настоящим. Пишет строку журнала, как забор.
    /// </summary>
    Task<StartListPullReport> ImportSheetPdfAsync(int orgCompId, LogligStartListPdfDto sheet, CancellationToken ct = default);
}
