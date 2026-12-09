namespace Swimm.Application.Dtos;

/// <summary>
/// Общий стартовый лист дня loglig («SL», <c>GenerateSwimmingAllStartList</c>), разобранный из PDF,
/// который админ скачал в браузере и загрузил руками (09.12.2026: страницы <c>loglig.com:2053</c>
/// отвечают нашему клиенту 429 — docs/plans/start-list-plan.md, «SL из PDF»).
/// </summary>
/// <param name="Day">Дата из шапки «Start list: dd/MM/yyyy»; null — шапка не нашлась.</param>
/// <param name="CompetitionName">Название из строки «… - dd/MM/yyyy» под шапкой; пусто — не нашлось.</param>
public sealed record LogligStartListPdfDto(
    DateOnly? Day,
    string CompetitionName,
    IReadOnlyList<LogligStartListPdfEventDto> Events);

/// <summary>
/// Одно событие листа: «משחה 1 - 50 חופשי - בנות 8-13». Номер события — тот же, что графа «#» в
/// программе дня (<see cref="LogligDisciplineGridRowDto.EventNumber"/>): по нему заявки сверяются с
/// прошлым забором. id дисциплины loglig в PDF не печатается.
/// </summary>
/// <param name="Rows">Строки заявок; <c>LogligId</c> у них всегда null — ссылок на карточки в PDF нет.</param>
public sealed record LogligStartListPdfEventDto(
    int EventNumber,
    string DisciplineRaw,
    string Category,
    string StyleName,
    string Distance,
    string Gender,
    string AgeBand,
    bool IsRelay,
    IReadOnlyList<LogligStartListRowDto> Rows);
