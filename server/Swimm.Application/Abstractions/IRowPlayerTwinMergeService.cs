namespace Swimm.Application.Abstractions;

/// <summary>
/// Склейка дублей пловца по игроку loglig (Р137, <see cref="Mapping.RowPlayerTwinRule"/>): свежая карточка,
/// у строк которой игрок loglig тот же, что подтверждённый loglig-id старой, вливается в старую штатной
/// <see cref="ISwimmerMergeService"/>. Сеть не нужна — только <c>Results.LogligPlayerId</c> (Р122) и карточки.
/// </summary>
public interface IRowPlayerTwinMergeService
{
    /// <param name="playerIds">Игроки loglig, по которым искать дубли (строки шага игроков); <c>null</c> — все.</param>
    /// <param name="apply"><c>false</c> — только план (пары и причины), база не меняется.</param>
    /// <remarks>В режиме записи уважает тумблер <see cref="Mapping.RowPlayerTwinRule.SettingKey"/>; сухой прогон — нет.</remarks>
    Task<RowPlayerTwinMergeReport> MergeAsync(IReadOnlyCollection<int>? playerIds, bool apply, CancellationToken ct = default);
}

/// <param name="Merged">«#остался ← #ушёл имя (игрок N)» на каждую склеенную (или, в сухом прогоне, готовую) пару.</param>
/// <param name="Skipped">Пара с общим игроком, которую правило или склейка отвергли, — с причиной.</param>
public sealed record RowPlayerTwinMergeReport(IReadOnlyList<string> Merged, IReadOnlyList<string> Skipped)
{
    public static RowPlayerTwinMergeReport Empty { get; } = new([], []);
}
