using System.Globalization;
using Swimm.API.Hosting;
using Swimm.Application.Abstractions;

namespace Swimm.API.Cli;

/// <summary>
/// Ключи API «что качать» (docs/plans/azure-inbox-plan.md §7-бис); вызов — <see cref="CliCommands"/>.
/// Ключ живёт в той базе, куда записан: для прода команду запускают из ProdAdmin
/// (<c>dotnet run --project server/Swimm.API --launch-profile ProdAdmin -- --inbox-key-create …</c>).
/// </summary>
internal static class InboxCli
{
    private const int DefaultDays = 365;

    // Выдать ключ. Сам ключ печатается ОДИН раз — в базе только его SHA-256.
    //   dotnet run -- --inbox-key-create "друг Влада" [--days 365]
    internal static async Task CreateKeyAsync(WebApplication app, string[] args)
    {
        var name = ArgAfter(args, "--inbox-key-create");
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100)
        {
            Console.Error.WriteLine("Usage: dotnet run -- --inbox-key-create \"<имя, до 100 знаков>\" [--days 365]");
            Environment.ExitCode = 2;
            return;
        }

        var days = DefaultDays;
        if (ArgAfter(args, "--days") is { } d && (!int.TryParse(d, out days) || days is < 1 or > 3650))
        {
            Console.Error.WriteLine("--days: целое от 1 до 3650.");
            Environment.ExitCode = 2;
            return;
        }

        using var scope = app.Services.CreateScope();
        var inbox = scope.ServiceProvider.GetRequiredService<IInboxService>();
        var created = await inbox.CreateKeyAsync(name, DateTime.UtcNow.AddDays(days));

        var baseUrl = (app.Configuration[SeoPages.BaseUrlKey] ?? SeoPages.DefaultBaseUrl).TrimEnd('/');
        Console.WriteLine($"Ключ #{created.Id} «{created.Name}» до {created.ExpiresAt:yyyy-MM-dd} (UTC). Показывается один раз:");
        Console.WriteLine();
        Console.WriteLine($"  {created.Key}");
        Console.WriteLine();
        Console.WriteLine($"  {baseUrl}/api/inbox/status?user={created.Key}");
        Console.WriteLine();
        Console.WriteLine("Ключ действует только в базе, куда записан. Отозвать: --inbox-key-revoke " + created.Id);
    }

    // Обход папки Azure (И1): журнал Sys_InboxFiles. Работает и при AzureInboxScanEnabled=false (ручной запуск — явная воля).
    //   dotnet run -- --inbox-scan [--dry-run]
    internal static async Task ScanAsync(WebApplication app, string[] args)
    {
        var dryRun = args.Contains("--dry-run");
        using var scope = app.Services.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<IInboxScanService>().ScanAsync(dryRun, CancellationToken.None);
        foreach (var line in report.Lines) Console.WriteLine(line);
        Console.WriteLine(report.Configured
            ? $"Папка{(dryRun ? " (пробный прогон, журнал не пишем)" : "")}: файлов {report.Listed}, новых {report.New}, дублей {report.Duplicates}, отказов {report.Failed}, ещё ждут {report.Deferred}."
            : "Папка не настроена: Inbox:BlobAccountUrl пуст, в Azure не ходили.");
    }

    //   dotnet run -- --inbox-key-list
    internal static async Task ListKeysAsync(WebApplication app, string[] args)
    {
        using var scope = app.Services.CreateScope();
        var keys = await scope.ServiceProvider.GetRequiredService<IInboxService>().ListKeysAsync();
        if (keys.Count == 0) { Console.WriteLine("Ключей нет."); return; }
        var now = DateTime.UtcNow;
        foreach (var k in keys)
        {
            var state = k.RevokedAt is not null ? $"отозван {k.RevokedAt:yyyy-MM-dd}"
                : k.ExpiresAt <= now ? "истёк"
                : "действует";
            var last = k.LastUsedAt is DateTime u ? u.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC" : "ни разу";
            Console.WriteLine($"#{k.Id} «{k.Name}» — {state}; до {k.ExpiresAt:yyyy-MM-dd}; последний вход: {last}");
        }
    }

    //   dotnet run -- --inbox-key-revoke <id>
    internal static async Task RevokeKeyAsync(WebApplication app, string[] args)
    {
        if (!int.TryParse(ArgAfter(args, "--inbox-key-revoke"), out var id))
        {
            Console.Error.WriteLine("Usage: dotnet run -- --inbox-key-revoke <id>  (id — из --inbox-key-list)");
            Environment.ExitCode = 2;
            return;
        }

        using var scope = app.Services.CreateScope();
        var ok = await scope.ServiceProvider.GetRequiredService<IInboxService>().RevokeKeyAsync(id, DateTime.UtcNow);
        if (ok) Console.WriteLine($"Ключ #{id} отозван — адрес с ним теперь отвечает 404.");
        else
        {
            Console.Error.WriteLine($"Ключа #{id} нет или он уже отозван.");
            Environment.ExitCode = 1;
        }
    }

    private static string? ArgAfter(string[] args, string flag)
    {
        var i = Array.IndexOf(args, flag) + 1;
        return i > 0 && i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal) ? args[i] : null;
    }
}
