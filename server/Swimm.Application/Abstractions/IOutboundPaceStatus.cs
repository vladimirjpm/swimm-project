namespace Swimm.Application.Abstractions;

/// <summary>
/// Состояние очереди запросов к loglig / isr.org.il в ЭТОМ процессе (правила —
/// <c>OutboundPaceRules</c>). Нужна странице /Admin/Jobs: показать, какие адреса остановлены
/// после ответа 429. У прода и ProdAdmin состояние своё — оно в памяти процесса.
/// </summary>
public interface IOutboundPaceStatus
{
    /// <summary>
    /// Остановленные сейчас адреса: «loglig.com:2053» → до какого времени (UTC). Пусто — ходим везде.
    /// Остановка — на тот адрес, что ответил 429, а не на все (09.12.2026: закрыли только :2053,
    /// а PDF протокола на loglig.com и isr.org.il отвечали 200).
    /// </summary>
    IReadOnlyDictionary<string, DateTime> BlockedHosts { get; }

    /// <summary>
    /// Что прислал в заголовке <c>Retry-After</c> последний ответ 429 каждого адреса — строкой
    /// (<c>OutboundPaceRules.DescribeRetryAfter</c>: «300 с», «до …Z», «нет»). Пусто — 429 этот процесс не получал.
    /// </summary>
    IReadOnlyDictionary<string, string> LastRetryAfter { get; }
}
