using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Забор данных о соревнованиях с сайта федерации (isr.org.il, фаза 6).
/// Реализация ходит в сеть вежливо (интервалы, User-Agent) и падает ЯВНОЙ ошибкой,
/// если вёрстка сайта изменилась (0 распознанных строк ≠ успех — урок HeaderRxENinHE).
/// </summary>
public interface ICompetitionDiscoveryProvider
{
    /// <summary>
    /// Список соревнований (competitions.asp). finished=true — завершённые, false — предстоящие.
    /// year — сезон сайта (cYear); null = текущий.
    /// </summary>
    Task<IReadOnlyList<DiscoveredListItem>> FetchListAsync(
        bool finished, int? year = null, CancellationToken ct = default);

    /// <summary>Детальная страница (comp.asp?compID=): площадка, loglig-id результатов.</summary>
    Task<DiscoveredDetails> FetchDetailsAsync(int orgCompId, CancellationToken ct = default);

    /// <summary>Скачать PDF-протокол результатов (loglig ExportSwimmingCompetitionResults).</summary>
    Task<byte[]> FetchResultsPdfAsync(int logligId, string culture = "he-IL", CancellationToken ct = default);

    /// <summary>
    /// PDF промежуточных времён ОДНОЙ дисциплины (кнопка «זמני ביניים» на странице
    /// результатов события). Нужен для эстафет: общий протокол промежуточных не печатает, а
    /// его вариант с промежуточными другой вёрстки (docs/relays.md, «Промежуточные эстафет»).
    /// Не PDF в ответе — <see cref="InvalidOperationException"/>.
    /// </summary>
    Task<byte[]> FetchDisciplineSplitPdfAsync(int logligId, int disciplineId, CancellationToken ct = default);

    /// <summary>
    /// Идентификаторы ПОСОБЫТИЙНЫХ результатов соревнования (страница AthleticsDisciplines):
    /// по одному на дисциплину-категорию, в порядке программы. Нужны там, где PDF-экспорт
    /// беднее сайта: он склеивает утреннюю и вечернюю сессии в один список, а сайт держит
    /// их разными событиями (И13, docs/data-integrity.md §10).
    /// </summary>
    Task<IReadOnlyList<int>> FetchEventIdsAsync(int logligId, CancellationToken ct = default);

    /// <summary>Результаты одного события: секции с раундом, места, времена и официальные очки.</summary>
    Task<LogligEventResultsDto> FetchEventResultsAsync(int eventId, CancellationToken ct = default);

    /// <summary>
    /// То же событие с полной (не печатной) страницы — запасной источник id игроков по строкам
    /// (Р122), когда печатная версия напечатала имена без ссылок. По умолчанию — печатная.
    /// </summary>
    Task<LogligEventResultsDto> FetchEventResultsFullPageAsync(int eventId, CancellationToken ct = default) =>
        FetchEventResultsAsync(eventId, ct);

    /// <summary>
    /// Разбор уже скачанной страницы результатов события — тот же, что у <see cref="FetchEventResultsAsync(int, CancellationToken)"/>,
    /// без сети: страницу принёс кто-то другой (папка «Входящих», <c>InboxPageRules</c>).
    /// </summary>
    LogligEventResultsDto ParseEventResults(string html) =>
        throw new NotSupportedException("Разбор страницы результатов этим провайдером не поддерживается.");

    /// <summary>Разбор уже скачанной страницы программы — тот же, что у <see cref="FetchDisciplineGridAsync"/>, без сети. Пусто — не она.</summary>
    IReadOnlyList<LogligDisciplineGridRowDto> ParseDisciplineGrid(string html) =>
        throw new NotSupportedException("Разбор программы соревнования этим провайдером не поддерживается.");

    /// <summary>
    /// Сетка заплывов дня (та же страница AthleticsDisciplines, что у <see cref="FetchEventIdsAsync"/>,
    /// но разобранная целиком): программа, категории, ВРЕМЯ СТАРТА каждого заплыва и счётчики
    /// «записалось / участвует».
    ///
    /// Зачем отдельно от <see cref="FetchEventIdsAsync"/>: тот берёт id только из кнопок
    /// результатов, а у предстоящего соревнования их ещё нет — то есть ровно там, где нужен
    /// стартовый протокол, он вернул бы ноль. Здесь id берётся из любой кнопки строки.
    /// </summary>
    Task<IReadOnlyList<LogligDisciplineGridRowDto>> FetchDisciplineGridAsync(
        int logligId, CancellationToken ct = default);

    /// <summary>
    /// Заголовок и даты дисциплин соревнования loglig — один запрос полной страницы
    /// <c>AthleticsDisciplines/{id}</c> (Р123: поиск соседнего соревнования-дня). null — страницы
    /// нет или заголовка на ней нет (номер пустой).
    /// </summary>
    Task<LogligCompetitionSummaryDto?> FetchCompetitionSummaryAsync(int logligId, CancellationToken ct = default) =>
        throw new NotSupportedException("Сводка соревнования loglig этим провайдером не поддерживается.");

    /// <summary>
    /// Стартовый протокол одного заплыва: кто, в каком заплыве, на какой дорожке и во сколько.
    /// Пустой список строк — законный ответ (в заплыв никто не записался), в отличие от
    /// <see cref="FetchEventIdsAsync"/>, где ноль означает сломанную вёрстку.
    /// </summary>
    Task<LogligStartListDto> FetchStartListAsync(int disciplineId, CancellationToken ct = default);

    /// <summary>
    /// Общий стартовый лист дня — кнопка «SL» (<c>GenerateSwimmingAllStartList</c>): ОДИН запрос
    /// вместо страницы на каждый заплыв. Пустой ответ — посева нет; PDF — отпечаток его текста.
    /// Не PDF и не пусто — исключение (экспорт изменился).
    /// </summary>
    Task<LogligStartListSheetDto> FetchStartListSheetAsync(int logligId, DateOnly day, CancellationToken ct = default) =>
        throw new NotSupportedException("Общий стартовый лист loglig этим провайдером не поддерживается.");

    /// <summary>
    /// Общий стартовый лист ВСЕХ дней одним файлом — та же кнопка «SL» с датой «הכל» (решение Влада 18.12.2026:
    /// у многодневки отдельного листа на день нет — либо по заплывам, либо общий). ОДИН запрос на соревнование.
    /// <paramref name="firstDay"/> — только подпись листа (первый день старта): день каждого события — в самом PDF.
    /// </summary>
    Task<LogligStartListSheetDto> FetchStartListSheetAllAsync(int logligId, DateOnly firstDay, CancellationToken ct = default) =>
        throw new NotSupportedException("Общий стартовый лист loglig этим провайдером не поддерживается.");
}
