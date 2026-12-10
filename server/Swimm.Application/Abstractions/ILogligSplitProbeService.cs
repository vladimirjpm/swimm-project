namespace Swimm.Application.Abstractions;

/// <summary>Итог пробы одного соревнования.</summary>
/// <param name="OrgCompId">compID федерации.</param>
/// <param name="Answer">Ответ: true — промежуточные есть, false — нет, null — ответа нет (повтор в следующий заход).</param>
/// <param name="Requests">Запросов вида «проба» (PDF), потраченных на соревнование.</param>
/// <param name="Line">Строка отчёта: «проба промежуточных: compID 1505 — есть».</param>
public sealed record LogligSplitProbeResult(int OrgCompId, bool? Answer, int Requests, string Line);

/// <summary>Итог прохода пробы.</summary>
/// <param name="Results">Соревнования, до которых дошла очередь.</param>
/// <param name="NotReached">Не дошли: запросов не хватило или проход остановлен отказом потолка / 429.</param>
/// <param name="StopReason">Почему проход остановлен целиком; null — дошёл до конца.</param>
public sealed record LogligSplitProbeReport(
    IReadOnlyList<LogligSplitProbeResult> Results, int NotReached, string? StopReason)
{
    public static readonly LogligSplitProbeReport Empty = new([], 0, null);

    public int Yes => Results.Count(r => r.Answer == true);
    public int No => Results.Count(r => r.Answer == false);
    public int Unanswered => Results.Count(r => r.Answer == null);
    public int Requests => Results.Sum(r => r.Requests);
}

/// <summary>
/// Проба «есть ли на loglig промежуточные» (этап 2а, docs/plans/loglig-2a-probe-spec.md). Сервис не бросает (кроме
/// отмены): сбой одного соревнования — строка отчёта; отказ потолка и 429 останавливают проход целиком.
/// </summary>
public interface ILogligSplitProbeService
{
    /// <summary>
    /// Проход службы: кандидаты по свежести, не больше <paramref name="maxRequests"/> запросов вида «проба»
    /// (соревнование не начинаем, если на все его дисциплины запросов не хватает).
    /// </summary>
    Task<LogligSplitProbeReport> ProbePendingAsync(int maxRequests, CancellationToken ct = default);

    /// <summary>Одно соревнование (CLI): окно и «уже отвечено» не смотрит, потолок дня держит сам обработчик запросов.</summary>
    Task<LogligSplitProbeResult> ProbeAsync(int orgCompId, CancellationToken ct = default);

    /// <summary>Кто ждёт пробы сейчас, свежие первыми (без сети) — сухой прогон CLI и прогноз.</summary>
    Task<IReadOnlyList<int>> ListPendingAsync(CancellationToken ct = default);

    /// <summary>Сколько соревнований ждёт пробы (без сети).</summary>
    Task<int> PendingCountAsync(DateTime nowUtc, CancellationToken ct = default);
}
