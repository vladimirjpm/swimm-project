using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// API «что качать» для человека, который вручную скачивает файлы с loglig
/// (docs/plans/azure-inbox-plan.md §7-бис, И3-бис): ключи (<c>Sys_InboxKeys</c>) и таблица
/// соревнований ISR в окне дат. Правила — <c>Swimm.Application.Inbox</c>.
/// </summary>
public interface IInboxService
{
    /// <summary>
    /// Проверить предъявленный ключ (как пришёл в адресе/заголовке). Действующий — отмечает
    /// последний вход и возвращает id ключа; иначе null (контроллер отвечает 404).
    /// </summary>
    Task<int?> AuthenticateAsync(string? rawKey, DateTime nowUtc, CancellationToken ct = default);

    /// <summary>Соревнования ISR в окне [сегодня − 7; сегодня + 14] с состояниями.</summary>
    Task<InboxStatusDto> GetStatusAsync(DateOnly today, DateTime nowUtc, CancellationToken ct = default);

    /// <summary>
    /// Принять отчёт о попытке по заданию из <c>tasks</c>: записать в журнал, а сообщённый loglig-id — во «Входящие».
    /// <paramref name="keyId"/> — ключ, которым прислан отчёт.
    /// </summary>
    Task<InboxReportResultDto> ReportAsync(int keyId, InboxReportRequest report, DateOnly today, DateTime nowUtc, CancellationToken ct = default);

    /// <summary>Выдать ключ: в базу — только отпечаток, сам ключ — в ответ, один раз.</summary>
    Task<InboxKeyCreatedDto> CreateKeyAsync(string name, DateTime expiresAt, CancellationToken ct = default);

    /// <summary>Отозвать ключ. false — такого нет или уже отозван.</summary>
    Task<bool> RevokeKeyAsync(int id, DateTime nowUtc, CancellationToken ct = default);

    Task<IReadOnlyList<InboxKeyInfoDto>> ListKeysAsync(CancellationToken ct = default);
}
