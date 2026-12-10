using Microsoft.Extensions.Logging;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Services.OutboundPace;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// П1 (docs/plans/loglig-week-budget-plan.md §5): «:2053 закрыт до» переживает перезапуск. При 429 от
/// <c>loglig.com:2053</c> обработчик ставит остановку в <see cref="OutboundPaceGate"/> и зовёт <see cref="RememberAsync"/> —
/// срок уходит в <c>Sys_Loglig2053Blocks</c> по процессу. При старте (<see cref="Loglig2053BlockLoader"/>) и перед первым
/// запросом к :2053 (CLI хостовых служб не запускает) <see cref="EnsureRestoredAsync"/> читает строку процесса и, если срок
/// не вышел, возвращает остановку в очередь. Сбой базы запрос не роняет: Warning, повтор через минуту.
/// </summary>
public sealed class Loglig2053BlockKeeper(
    OutboundPaceGate gate,
    ILoglig2053BlockStore store,
    Loglig2053Process process,
    ILogger<Loglig2053BlockKeeper> logger,
    TimeProvider? time = null)
{
    /// <summary>Ключ остановки в очереди (<c>OutboundPaceRules.BlockKey</c>) — П1 только для этого адреса.</summary>
    public const string Host = "loglig.com:2053";

    private static readonly TimeSpan RetryLoad = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _load = new(1, 1);
    private volatile bool _restored;
    private DateTimeOffset _retryAt;

    /// <summary>Прочитать «закрыто до» процесса из базы один раз; срок не вышел — остановка в очереди.</summary>
    public async Task EnsureRestoredAsync(CancellationToken ct)
    {
        if (_restored || _time.GetUtcNow() < _retryAt) return;
        await _load.WaitAsync(ct);
        try
        {
            if (_restored) return;
            var row = await store.LoadAsync(process.Name, ct);
            if (row is not null && row.Until > _time.GetUtcNow().UtcDateTime)
            {
                gate.Restore(Host, row.Until, $"{row.RetryAfterRaw ?? "нет"} — срок из базы (ответ 429 {row.SetAt:dd.MM HH:mm} UTC)");
                logger.LogWarning("{Host}: по записи в базе закрыт до {Until:u} (Retry-After: {Raw}) — до срока запросы не идут",
                    Host, row.Until, row.RetryAfterRaw ?? "нет");
            }
            _restored = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _retryAt = _time.GetUtcNow() + RetryLoad;
            logger.LogWarning(ex, "{Host}: «закрыто до» из базы не прочитано, повтор через минуту", Host);
        }
        finally
        {
            _load.Release();
        }
    }

    /// <summary>Записать срок остановки после 429 (не бросает).</summary>
    public async Task RememberAsync(DateTime untilUtc, string? retryAfterRaw, CancellationToken ct)
    {
        try
        {
            await store.SaveAsync(new Loglig2053Block
            {
                Process = process.Name,
                Until = DateTime.SpecifyKind(untilUtc, DateTimeKind.Utc),
                RetryAfterRaw = retryAfterRaw is { Length: > 200 } tooLong ? tooLong[..200] : retryAfterRaw,
                SetAt = _time.GetUtcNow().UtcDateTime,
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "{Host}: «закрыто до {Until:u}» не записано в базу — переживёт только этот процесс", Host, untilUtc);
        }
    }
}
