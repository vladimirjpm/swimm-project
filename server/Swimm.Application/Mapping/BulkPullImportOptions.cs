using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Опции импорта строки, затянутой БЕЗ человека: пакетная кнопка (<c>BulkPullService.ImportAsync</c>)
/// и автоимпорт results-auto (П6, docs/plans/prod-auto-pull-plan.md §4.4). Одно место, чтобы
/// автоимпорт не разошёлся с пачкой: флаги соревнования из регламента, правило клубных очков из
/// пробы зачёта, длина бассейна, и НИКОГДА — перезапись и удаление лишнего.
/// </summary>
public static class BulkPullImportOptions
{
    /// <summary>Категория, с которой импортирует пачка и results-auto.</summary>
    public const string CategoryKey = "results-8-99";

    /// <param name="row">Строка классификатора (<see cref="BulkPullRowDto"/>).</param>
    /// <param name="poolType">Длина бассейна, решённая для импорта (у пачки — <c>row.PoolType</c>,
    /// у results-auto — строже, из <c>ResultsAutoRules.Decide</c>).</param>
    public static ImportEventOptions For(BulkPullRowDto row, string poolType) => new(
        EventId: null,
        NewEventName: row.DayCount > 1 ? row.Name : null,
        OverwriteExisting: false,
        DeleteMissing: false,
        PointRuleClubsId: row.PointRuleClubsId,
        IsAward: row.HasMedals,
        IsChampionship: row.IsChampionship,
        PoolType: poolType);
}
