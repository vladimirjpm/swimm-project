namespace Swimm.Application.Abstractions;

/// <summary>
/// Состояние очереди запросов к loglig / isr.org.il в ЭТОМ процессе (правила —
/// <c>OutboundPaceRules</c>). Нужна странице /Admin/Jobs: показать, не остановлены ли запросы
/// после ответа 429. У прода и ProdAdmin состояние своё — оно в памяти процесса.
/// </summary>
public interface IOutboundPaceStatus
{
    /// <summary>До какого времени процесс не ходит на loglig после 429; null — ходит.</summary>
    DateTime? BlockedUntilUtc { get; }
}
