using System.Net;

namespace Swimm.Application.Abstractions;

/// <summary>
/// DNS для проверки поискового робота (этап З3а защиты от выкачки): обратный запрос адреса и прямой — имени.
/// Интерфейс — чтобы тесты шли без сети; реализация — <c>Swimm.Infrastructure/Services/SystemSearchBotDns</c>.
/// Таймаут и кэш — у вызывающего (<c>SearchBotVerifier</c>).
/// </summary>
public interface ISearchBotDns
{
    /// <summary>Имя по адресу (PTR); <c>null</c> — имени нет.</summary>
    Task<string?> ReverseAsync(IPAddress address, CancellationToken ct);

    /// <summary>Адреса имени (A/AAAA).</summary>
    Task<IReadOnlyList<IPAddress>> ForwardAsync(string host, CancellationToken ct);
}
