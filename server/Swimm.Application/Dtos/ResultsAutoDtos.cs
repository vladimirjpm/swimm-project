namespace Swimm.Application.Dtos;

/// <summary>
/// Что results-auto сделала со строкой «Входящих» за тик (П5, П6) — и итог прогона, и подробности
/// журнала (<c>Sys_JobRunLog.Details</c>), и то, что легло в поля строки.
/// </summary>
/// <param name="Verdict">Итоговый вердикт строки: у автоимпорта — imported / import-mismatch / import-failed.</param>
/// <param name="ClassifierVerdict">Вердикт <c>BulkPullClassifier</c>; null — до разбора не дошло (гейт без сети).</param>
/// <param name="ResultCount">Строк в разборе.</param>
/// <param name="DaysInFile">Дней (соревнований) в файле.</param>
/// <param name="Events">Событий протокола по <c>CompetitionProgress</c>.</param>
/// <param name="PendingEvents">Из них ещё не проплыто.</param>
/// <param name="Import">П6: что сделал автоимпорт; null — не импортировала (report или гейт не пройден).</param>
public sealed record ResultsAutoRowOutcome(
    int DiscoveredId,
    int OrgCompId,
    string Name,
    DateTime DateEnd,
    string? Venue,
    string Verdict,
    IReadOnlyList<string> Reasons,
    string? PoolType,
    string? PoolTypeSource,
    string? ClassifierVerdict,
    int ResultCount,
    int DaysInFile,
    int Events,
    int PendingEvents,
    long ElapsedMs,
    ResultsAutoImportSummary? Import = null);

/// <summary>П6: итог автоимпорта строки — для журнала, письма и сводки.</summary>
/// <param name="CompetitionId">Соревнование (день), куда легло; null — ничего не записано.</param>
/// <param name="Created">Строк записано.</param>
/// <param name="Reconciliation">Итог сверки с файлом (как в панели «Затянуть»).</param>
/// <param name="DataChecks">Итог прогона проверок данных.</param>
/// <param name="OpenErrorsBefore">Открытых ошибок проверок до импорта; null — не прочитали.</param>
/// <param name="OpenErrorsAfter">После импорта.</param>
/// <param name="Aftercare">Шаги после импорта (статус, зачёт, промежуточные, loglig-id…) — по строке на шаг.</param>
/// <param name="Alerted">Письмо «не сошлось / не удался» ушло.</param>
public sealed record ResultsAutoImportSummary(
    int? CompetitionId,
    int Created,
    string Reconciliation,
    string DataChecks,
    int? OpenErrorsBefore,
    int OpenErrorsAfter,
    IReadOnlyList<string> Aftercare,
    bool Alerted = false);

/// <summary>Переопределения тика (CLI). Пусто — как у расписания.</summary>
/// <param name="Mode">Режим вместо настройки <c>ResultsAutoMode</c>.</param>
/// <param name="DiscoveredId">Проверить эту строку, минуя окно и шаг повторной проверки.</param>
/// <param name="PickAhead">
/// Уровень 1 (loglig-request-levels-plan §5.2): выбирать строку так, будто сейчас на столько позже, — чтобы
/// перепроверка «через 2 ч» строки, проверенной в 20:03, попала в слот 22:00.
/// </param>
public sealed record ResultsAutoRunOptions(string? Mode = null, int? DiscoveredId = null, TimeSpan? PickAhead = null);

/// <summary>Итог одного тика results-auto.</summary>
/// <param name="Mode">Режим, с которым тик шёл (<c>ResultsAutoModes</c>).</param>
/// <param name="InWindow">Строк в окне задачи.</param>
/// <param name="Due">Из них пора проверять.</param>
/// <param name="Row">Проверенная строка; null — проверять было некого (или режим off).</param>
public sealed record ResultsAutoTickReport(
    string Mode,
    int InWindow,
    int Due,
    ResultsAutoRowOutcome? Row);

/// <summary>П6: запрос автоимпорта — разбор превью и опции, собранные как у пачки.</summary>
/// <param name="ResultsJson">Разбор протокола (<c>ParsedCompetition.ResultsJson</c> из кэша превью).</param>
/// <param name="FileName">Имя файла превью — оно ляжет в <c>Sys_ImportHistory</c> и сверку.</param>
public sealed record ResultsAutoImportRequest(
    int DiscoveredId,
    int OrgCompId,
    string Name,
    string ResultsJson,
    string FileName,
    IReadOnlyList<string> CategoryKeys,
    ImportEventOptions Options);

/// <summary>П6: что вернул импорт: итог сервиса и число открытых ошибок проверок ДО него.</summary>
/// <param name="Result">Итог <c>IImportService.ImportAsync</c>; null — импорт бросил исключение.</param>
/// <param name="Exception">Сообщение исключения; null — не бросал.</param>
public sealed record ResultsAutoImportRun(ImportResult? Result, int? OpenErrorsBefore, string? Exception = null);

/// <summary>П6: итог сводного письма results-auto.</summary>
/// <param name="Sent">Письмо ушло хоть одному адресату.</param>
/// <param name="Recipients">Скольким адресатам.</param>
/// <param name="Imported">Затянуто само за период (вместе с «не сошлось»).</param>
/// <param name="Problems">Из них «не сошлось» + «импорт не удался».</param>
/// <param name="Waiting">Ждут Влада сейчас.</param>
/// <param name="Skipped">Почему не отправлено (нечего сообщать, нет адресатов); null — отправлено.</param>
/// <param name="Failed">Сообщить было что, а не ушло никому — прогон считается неудачным (повтор через час).</param>
public sealed record ResultsAutoDigestReport(
    bool Sent, int Recipients, int Imported, int Problems, int Waiting, string? Skipped = null, bool Failed = false);
