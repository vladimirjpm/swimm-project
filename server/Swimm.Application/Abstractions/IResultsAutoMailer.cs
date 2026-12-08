using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Письма results-auto Владу (П6; Р-5 — «письмо раз в сутки + дашборд»; §4.4 — расхождение после
/// импорта — письмом сразу). Адресаты — настройка <c>ResultsAutoMailTo</c>, пусто — все активные
/// администраторы. Отправка через <see cref="IEmailSender"/>.
/// </summary>
public interface IResultsAutoMailer
{
    /// <summary>
    /// Письмо сразу: автоимпорт не сошёлся или не удался. Дедуп — в самом вердикте: такой вердикт
    /// строка получает один раз (import-failed липкий, затянутая из окна выходит). Сбой отправки не
    /// бросает — строка попадёт и в сводку.
    /// </summary>
    /// <returns>Письмо ушло.</returns>
    Task<bool> SendImportAlertAsync(ResultsAutoRowOutcome row, CancellationToken ct = default);

    /// <summary>
    /// Сводка за период с <paramref name="sinceUtc"/>: что затянуто само, что не сошлось, что ждёт Влада
    /// и почему. Нечего сообщать — не шлёт. Дедуп — журнал задачи <c>results-auto-mail</c>
    /// (раз в сутки, замок прогона П1).
    /// </summary>
    Task<ResultsAutoDigestReport> SendDigestAsync(DateTime sinceUtc, DateTime nowUtc, CancellationToken ct = default);
}
