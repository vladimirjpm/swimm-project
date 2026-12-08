using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// П6 (docs/plans/prod-auto-pull-plan.md §4.4): автоимпорт строки results-auto ТЕМ ЖЕ сервисом, что
/// «Затянуть» (<see cref="IImportService"/>: транзакция, штамп OrgCompId, <c>Sys_ImportHistory</c>,
/// сверка с файлом, сшивка старт-листа, прогон проверок), и те же шаги, что фон импорта админки делает
/// после него. Без очереди в памяти: на проде её нет (админки нет), а очередь теряет задания при
/// деплое — импорт идёт прямо внутри тика, упал посередине — транзакция откатилась, строка осталась
/// new, следующий тик повторит.
/// </summary>
public interface IResultsAutoImporter
{
    /// <summary>Импорт и число открытых ошибок проверок до него (для «новых ошибок нет»). Исключение не бросает.</summary>
    Task<ResultsAutoImportRun> ImportAsync(ResultsAutoImportRequest request, CancellationToken ct = default);

    /// <summary>
    /// Шаги после записавшего импорта — как у <c>ImportBackgroundService</c>: статус «imported» строке
    /// «Входящих», аудит, проба клубного зачёта, промежуточные; плюс игроки по строкам (с привязкой
    /// карточек Р132) и пол с карточек — импорт из админки с 08.12.2026 оставляет их ночи, а здесь
    /// запросы идут с прода (каждый шаг под своим тумблером Admin/Settings). Сбой шага итог импорта не меняет.
    /// </summary>
    /// <returns>По строке на шаг — в журнал тика.</returns>
    Task<IReadOnlyList<string>> AftercareAsync(ResultsAutoImportRequest request, int? competitionId, CancellationToken ct = default);
}
