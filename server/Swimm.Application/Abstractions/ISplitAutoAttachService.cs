using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Итог автодоклейки промежуточных после импорта (решение Влада 23.11.2026).
/// </summary>
/// <param name="Kind">Что вышло — по всему прогону (худший исход из событий compID).</param>
/// <param name="SwimWrites">Личных строк, получивших промежуточные.</param>
/// <param name="LegWrites">Ног эстафет, получивших этапы.</param>
/// <param name="Message">Отчёт доклейки целиком (та же строка, что у кнопки и CLI) — в журнал задачи.</param>
/// <param name="CompetitionIds">Дни, по которым прошла доклейка (все дни затронутых событий).</param>
public sealed record SplitAutoOutcome(
    SplitAutoKind Kind, int SwimWrites, int LegWrites, string Message, IReadOnlyList<int> CompetitionIds);

/// <summary>
/// Доклейка промежуточных САМА после импорта — тот же <see cref="ISplitAttachService"/>, что у
/// кнопки «Промежуточные» и CLI <c>--attach-splits</c>, только боевым прогоном и по всем дням,
/// у которых этот compID. Каждый день получает строку аудита <c>competition.attach-splits</c> с
/// актором <see cref="SplitAutoAttachRules.ActorName"/> — в том числе «нечего доклеивать» и «не
/// удалось»: по ней шаг 9 чек-листа показывает итог и после перезагрузки страницы.
/// Исключений наружу не бросает: сбой — это <see cref="SplitAutoKind.Failed"/>.
/// </summary>
public interface ISplitAutoAttachService
{
    /// <summary>
    /// Сама после импорта: только дни с этим compID (и LogligId — его), по прогону на событие.
    /// </summary>
    Task<SplitAutoOutcome> AttachAfterImportAsync(int orgCompId, Guid jobId, CancellationToken ct = default);

    /// <summary>
    /// Р124: сама после импорта дня-соседа — только день <paramref name="competitionId"/> и протокол
    /// соревнования loglig <paramref name="logligId"/> (у записи федерации номер другого дня).
    /// </summary>
    Task<SplitAutoOutcome> AttachDayAfterImportAsync(int competitionId, int logligId, Guid jobId, CancellationToken ct = default);

    /// <summary>
    /// Боевой прогон кнопки «Промежуточные»: как раньше — по всем дням события, но итог пишется в
    /// аудит ВСЕГДА и каждому дню (актор — админ), чтобы шаг 9 показывал последний исход, а не
    /// застрявшее «не удалось» автозапуска. Сухой прогон сюда не ходит.
    /// </summary>
    Task<SplitButtonRun> AttachByButtonAsync(int competitionId, int? logligId, CancellationToken ct = default);

    /// <summary>
    /// Боевой прогон консоли (<c>--attach-splits</c>): то же, что кнопка, — по всем дням события и с
    /// итогом в аудите каждому дню (актор «cli», <see cref="SplitAutoAttachRules.CliTrigger"/>).
    /// Без этого консольный повтор не гасил «не удалось» автозапуска у шага 9 (compID 1505, 04.12.2026).
    /// </summary>
    Task<SplitButtonRun> AttachByCliAsync(int competitionId, int? logligId, CancellationToken ct = default);
}

/// <summary>Итог боевого прогона кнопки.</summary>
/// <param name="Threw">Прогон сорвался исключением (сайт лёг, таймаут) — панели это <c>ok: false</c>.</param>
public sealed record SplitButtonRun(SplitAttachResult Result, SplitAutoKind Kind, bool Threw);

/// <summary>Последняя доклейка дня — для шага 9 чек-листа.</summary>
/// <param name="At">Когда (UTC).</param>
/// <param name="Auto">Сама после импорта (иначе — кнопка или CLI).</param>
public sealed record SplitAttachNote(
    DateTime At, bool Auto, SplitAutoKind Kind, int SwimWrites, int LegWrites, string Summary);

/// <summary>
/// Чтение итогов доклейки из аудита: последняя строка <c>competition.attach-splits</c> по дню.
/// </summary>
public interface ISplitAttachJournal
{
    Task<IReadOnlyDictionary<int, SplitAttachNote>> GetLatestAsync(
        IReadOnlyCollection<int> competitionIds, CancellationToken ct = default);
}
