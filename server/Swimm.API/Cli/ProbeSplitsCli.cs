using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Cli;

/// <summary>
/// Проба «есть ли на loglig промежуточные» из консоли (этап 2а, docs/plans/loglig-2a-probe-spec.md §6):
///   dotnet run -- --probe-splits &lt;compID&gt;     — проба одного соревнования (боевая: ходит на loglig, пишет ответ)
///   dotnet run -- --probe-splits --dry-run      — кто ждёт пробы, без единого запроса в сеть
/// Числа таблицы «вид × уровень» не держат, потолок дня держит обработчик запросов. Аудит — актором «cli».
/// </summary>
internal static class ProbeSplitsCli
{
    internal static async Task ProbeSplitsAsync(WebApplication app, string[] args)
    {
        using var scope = app.Services.CreateScope();
        var probe = scope.ServiceProvider.GetRequiredService<ILogligSplitProbeService>();

        var index = Array.IndexOf(args, "--probe-splits") + 1;
        if (args.Contains("--dry-run"))
        {
            var pending = await probe.ListPendingAsync();
            Console.WriteLine("Проба промежуточных — СУХОЙ ПРОГОН (в сеть не ходим).");
            Console.WriteLine(pending.Count == 0
                ? $"Ждёт пробы: {LogligSplitProbeRules.Text.NobodyWaits}"
                : $"Ждёт пробы: {pending.Count} (свежие первыми): {string.Join(", ", pending)}");
            return;
        }

        if (index >= args.Length || !int.TryParse(args[index], out var orgCompId))
        {
            Console.Error.WriteLine("Usage: dotnet run -- --probe-splits <compID>   |   dotnet run -- --probe-splits --dry-run");
            Environment.Exit(1);
            return;
        }

        Console.WriteLine($"Проба промежуточных: compID {orgCompId}…");
        var result = await probe.ProbeAsync(orgCompId);
        Console.WriteLine(result.Line);
        Console.WriteLine($"Запросов вида «проба»: {result.Requests}");
        if (result.Answer is null) Environment.ExitCode = 1;
    }
}
