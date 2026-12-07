using System.Net;
using Swimm.Application.Abstractions;

namespace Swimm.Infrastructure.Services;

/// <summary><see cref="ISearchBotDns"/> через системный резолвер (<see cref="Dns"/>).</summary>
internal sealed class SystemSearchBotDns : ISearchBotDns
{
    public async Task<string?> ReverseAsync(IPAddress address, CancellationToken ct)
    {
        // У перегрузки с IPAddress нет токена — обрываем ожидание сами; запрос резолвера доживёт своё.
        var entry = await Dns.GetHostEntryAsync(address).WaitAsync(ct);
        return string.IsNullOrWhiteSpace(entry.HostName) ? null : entry.HostName;
    }

    public async Task<IReadOnlyList<IPAddress>> ForwardAsync(string host, CancellationToken ct) =>
        await Dns.GetHostAddressesAsync(host, ct);
}
