using Microsoft.Extensions.Hosting;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// При старте процесса — прочитать «:2053 закрыт до» из базы (П1), чтобы /Admin/Jobs и красная полоса ProdAdmin
/// показали срок сразу, а не после первого запроса. Служба без флагов: наружу не ходит, только чтение своей строки.
/// Старт не ждёт базы (чтение в фоне); запрос к :2053, пришедший раньше, дождётся того же чтения у
/// <see cref="Loglig2053BlockKeeper"/>. Сбой базы — повтор при первом запросе к :2053.
/// </summary>
public sealed class Loglig2053BlockLoader(Loglig2053BlockKeeper keeper) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = keeper.EnsureRestoredAsync(CancellationToken.None);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
