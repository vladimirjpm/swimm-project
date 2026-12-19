using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Секция <c>cards</c> ответа «что качать» (<c>InboxCardRules</c>): какие карточки пловцов loglig нужны,
/// и разбор тех, что уже лежат в папке.
/// </summary>
public interface IInboxCardService
{
    /// <summary>
    /// Список нужных карточек. Попутно разбирает карточки, уже лежащие в папке (<paramref name="blobs"/> —
    /// список файлов хранилища; null — папку не читали, тогда только список).
    /// </summary>
    Task<IReadOnlyList<InboxCardDto>> GetCardsAsync(IReadOnlyList<InboxBlob>? blobs, DateOnly today, DateTime nowUtc, CancellationToken ct = default);

    /// <summary>
    /// Ответ с карточки, присланный в отчёте вместо файла: клуб (и пол) игрока <paramref name="logligId"/>.
    /// Отдаёт его штатной сверке клуба. Возвращает вердикт; null — такой карточки мы не ждём.
    /// </summary>
    Task<string?> ApplyReportAsync(int logligId, string club, string? gender, CancellationToken ct = default);
}

/// <summary>
/// Задания «страницы loglig для id пловцов» (<c>InboxPageRules</c>): какие страницы нужны, и разбор тех, что уже
/// лежат в папке.
/// </summary>
public interface IInboxPagesService
{
    /// <summary>
    /// Задания «делать сейчас» (без номера по порядку — его ставит <c>InboxTaskRules.Build</c>). Попутно разбирает
    /// страницы, уже лежащие в папке (<paramref name="blobs"/> — её содержимое; null — папка не прочитана, заданий нет).
    /// </summary>
    Task<IReadOnlyList<InboxTaskDto>> GetTasksAsync(
        IReadOnlyList<InboxBlob>? blobs, DateOnly today, DateTime nowUtc, CancellationToken ct = default);
}
