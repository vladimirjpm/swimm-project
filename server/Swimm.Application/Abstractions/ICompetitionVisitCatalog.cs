namespace Swimm.Application.Abstractions;

/// <summary>
/// Справочник для счёта людей по соревнованиям (решение Влада 24.12.2026, блок «Посетители» на
/// /Admin/AppInsights). Одно соревнование приходит в запросах под тремя номерами — событие, день, номер
/// isr.org.il у стартового листа; ключ у него один, иначе человек посчитался бы трижды.
/// </summary>
public interface ICompetitionVisitCatalog
{
    /// <summary>Номер дня и номер isr.org.il → ключ соревнования.</summary>
    Task<CompetitionVisitKeys> LoadKeysAsync(CancellationToken ct = default);

    /// <summary>Ключ → название; неизвестного ключа в ответе нет.</summary>
    Task<IReadOnlyDictionary<string, string>> LoadNamesAsync(IReadOnlyCollection<string> keys, CancellationToken ct = default);
}

/// <summary>
/// Ключи соревнований: <c>e87</c> — событие (несколько дней), <c>c1979</c> — день без события,
/// <c>s16923</c> — стартовый лист, протокола которого в базе ещё нет.
/// </summary>
public sealed record CompetitionVisitKeys(
    IReadOnlySet<int> Events, IReadOnlyDictionary<int, string> ByCompetition, IReadOnlyDictionary<int, string> ByOrgCompId)
{
    public static string EventKey(int id) => $"e{id}";
    public static string CompetitionKey(int id) => $"c{id}";
    public static string StartListKey(int orgCompId) => $"s{orgCompId}";

    /// <summary>Номер из ключа с этой буквой; ключ другого вида или кривой — null.</summary>
    public static int? Id(string key, char kind) =>
        key.Length > 1 && key[0] == kind && int.TryParse(key.AsSpan(1), out var id) ? id : null;
}
