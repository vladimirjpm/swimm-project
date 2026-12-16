namespace Swimm.Application.Mapping;

/// <summary>
/// Пометка «запрос пробы мимо своего "закрыт до"» (замер блока, решение Влада 16.12.2026; <see cref="AsyncLocal{T}"/>,
/// как <see cref="Loglig2053Purpose"/>). Ставит только служба пробы вокруг СВОЕГО запроса, когда замер включён
/// (<see cref="Loglig2053ProbeSettings.BlockCheckMinutesKey"/> &gt; 0). Обработчик очереди пропускает запрос мимо стопа
/// после 429, только если стоят ОБЕ пометки — эта и цель <see cref="Loglig2053Rows.RateProbe"/> (<see cref="MayPass"/>);
/// все остальные вызывающие остаются закрытыми, как были. Срок «закрыт до» проба не снимает и не сокращает.
/// </summary>
public static class Loglig2053ProbeBlockPass
{
    private static readonly AsyncLocal<bool> Flag = new();

    public static bool Active => Flag.Value;

    public static IDisposable Begin()
    {
        var previous = Flag.Value;
        Flag.Value = true;
        return new Scope(previous);
    }

    /// <summary>Пропустить запрос мимо «закрыт до»: стоит пометка и цель — проба темпа. Иначе — нет.</summary>
    public static bool MayPass(string? purpose) => Active && Loglig2053Rows.IsRateProbe(purpose);

    private sealed class Scope(bool previous) : IDisposable
    {
        public void Dispose() => Flag.Value = previous;
    }
}
