using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.API.Cli;

/// <summary>Консольные команды — склейки и чистка клубов и пловцов. Перенесены из <c>Program.cs</c> как есть; вызов — <see cref="CliCommands"/>.</summary>
internal static class MergeCli
{
    // Склейка клубов с ОДИНАКОВЫМ именем из консоли (эвристика same-name — «уверенная»):
    //   dotnet run -- --merge-same-name-clubs [--apply]
    // Без --apply это dry-run. Нужен после ивритских переимпортов: пока матчинг клуба шёл по
    // паре Name|NameEn, каждый HE-протокол плодил двойника канонического клуба (инцидент И-9).
    internal static async Task MergeSameNameClubsAsync(WebApplication app, string[] args)
    {
        using var scope = app.Services.CreateScope();
        var dedup = scope.ServiceProvider.GetRequiredService<IClubDedupService>();
        var merge = scope.ServiceProvider.GetRequiredService<IClubMergeService>();

        var report = await dedup.FindCandidatesAsync();
        // --spelling — вместо одинаковых имён взять «то же имя в другом оформлении» (кириллица, Р143).
        var heuristic = args.Contains("--spelling") ? "spelling" : "same-name";
        var pairs = report.Candidates
            .Where(c => c.Heuristic == heuristic)
            .Select(c => new ClubMergePair(c.CanonicalId, c.DuplicateId))
            .ToList();

        Console.WriteLine($"Пар ({heuristic}): {pairs.Count}");
        foreach (var c in report.Candidates.Where(c => c.Heuristic == heuristic))
            Console.WriteLine($"  #{c.CanonicalId} «{c.CanonicalName}» ({c.CanonicalResults}) ← #{c.DuplicateId} «{c.DuplicateName}» ({c.DuplicateResults})");

        if (pairs.Count == 0) return;

        var apply = args.Contains("--apply");
        var result = await merge.MergeAsync(pairs, dryRun: !apply);
        var bad = result.Pairs.Where(p => p.Status is not ("merged" or "dry-run")).ToList();
        Console.WriteLine($"\n{(apply ? "Применено" : "Dry-run")}: пар {result.Pairs.Count}, проблемных {bad.Count}");
        foreach (var p in bad)
            Console.WriteLine($"  #{p.CanonicalId}←#{p.DuplicateId}: {p.Status} {string.Join("; ", p.Conflicts)}");
        if (!apply) Console.WriteLine("Повтори с --apply, чтобы применить.");
        return;
    }

    // Склейка клубов по списку, который выбрал человек (эвристики такие пары не находят):
    //   dotnet run -- --merge-clubs <pairs.csv> [--apply]
    // CSV: строки "canonicalId,duplicateId" (пустые и # -комментарии пропускаются). Без --apply — dry-run.
    internal static async Task MergeClubsAsync(WebApplication app, string[] args)
    {
        var pairs = ReadPairs(args, "--merge-clubs")?.Select(p => new ClubMergePair(p.Canonical, p.Duplicate)).ToList();
        if (pairs is null) return;

        using var scope = app.Services.CreateScope();
        var merge = scope.ServiceProvider.GetRequiredService<IClubMergeService>();
        var apply = args.Contains("--apply");
        var report = await merge.MergeAsync(pairs, dryRun: !apply);
        Console.WriteLine(apply
            ? "=== ПРИМЕНЕНО ==="
            : "=== DRY-RUN: план склейки, БД не изменена (добавь --apply для применения) ===");
        foreach (var p in report.Pairs)
        {
            Console.WriteLine($"[{p.Status}] canonical {p.CanonicalId} ← duplicate {p.DuplicateId}");
            foreach (var a in p.Actions) Console.WriteLine($"    {a}");
            foreach (var c in p.Conflicts) Console.WriteLine($"    !! {c}");
        }
    }

    /// <summary>Пары "canonicalId,duplicateId" из CSV после флага; null — файл не указан или строка кривая (код выхода 1).</summary>
    private static List<(int Canonical, int Duplicate)>? ReadPairs(string[] args, string flag)
    {
        var csvIndex = Array.IndexOf(args, flag) + 1;
        if (csvIndex >= args.Length || args[csvIndex].StartsWith("--"))
        {
            Console.Error.WriteLine($"Usage: dotnet run -- {flag} <pairs.csv> [--apply]");
            Environment.Exit(1);
            return null;
        }

        var pairs = new List<(int, int)>();
        foreach (var line in File.ReadLines(args[csvIndex]))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
            var parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !int.TryParse(parts[0], out var canon) || !int.TryParse(parts[1], out var dup))
            {
                Console.Error.WriteLine($"Некорректная строка CSV: «{line}» (ожидается canonicalId,duplicateId)");
                Environment.Exit(1);
                return null;
            }
            pairs.Add((canon, dup));
        }
        return pairs;
    }

    // Разовый догон цепочек склеек клубов (план swimmer-club-change §5, Н4):
    //   dotnet run -- --flatten-club-merges --dry-run   план: какое надгробие куда перевесить
    //   dotnet run -- --flatten-club-merges             записать
    // До 18.11.2026 склейка не трогала клубы, склеенные в дубль раньше, и на проде остались
    // цепочки 1329 → 605 → 1372, 1361/1408 → 447 → 1372. Новые склейки цепочек не дают.
    internal static async Task FlattenClubMergesAsync(WebApplication app, string[] args)
    {
        using var scope = app.Services.CreateScope();
        var merge = scope.ServiceProvider.GetRequiredService<IClubMergeService>();
        var dryRun = args.Contains("--dry-run");
        var report = await merge.FlattenChainsAsync(dryRun);

        Console.WriteLine(dryRun ? "=== DRY-RUN: БД не изменена ===" : "=== ПРИМЕНЕНО ===");
        Console.WriteLine($"Надгробий перевешено: {report.Moves.Count}");
        foreach (var m in report.Moves) Console.WriteLine($"  {m}");
        Console.WriteLine($"Прежних названий перевешено: {report.NameMoves.Count}");
        foreach (var m in report.NameMoves) Console.WriteLine($"  {m}");
        if (report.Broken.Count > 0)
            Console.WriteLine($"!! Без живого конца (петля/обрыв), чинить руками: {string.Join(", ", report.Broken)}");
        if (dryRun && report.Moves.Count + report.NameMoves.Count > 0)
            Console.WriteLine("Повтори без --dry-run, чтобы применить.");
    }

    // Чистка пустых клубов из консоли (то же, что кнопка «Удалить все пустые» на /Admin/Clubs):
    //   dotnet run -- --delete-empty-clubs
    // Зовёт тот же сервис, что и кнопка, — предикат «пустого клуба» живёт в одном месте
    // (правило 1 в docs/data-integrity.md). Непрошедшие проверку печатаются с причиной.
    internal static async Task DeleteEmptyClubsAsync(WebApplication app, string[] args)
    {
        using var scope = app.Services.CreateScope();
        var clubs = scope.ServiceProvider.GetRequiredService<IClubAdminRepository>();
        var report = await clubs.DeleteAllEmptyAsync();

        foreach (var c in report.Deleted)
            Console.WriteLine($"удалён #{c.Id} «{c.Name}»");
        foreach (var reason in report.Skipped)
            Console.WriteLine($"пропущен: {reason}");
        Console.WriteLine($"\nИтог: удалено {report.Deleted.Count}, пропущено {report.Skipped.Count}");
        return;
    }

    // Склейка пловцов-дублей (см. docs/tasks/dedup-report.md):
    //   dotnet run -- --merge-swimmers <pairs.csv> [--apply]
    // CSV: строки "canonicalId,duplicateId" (пустые и # -комментарии пропускаются).
    // Без --apply — dry-run: печатает план, БД не меняется.
    internal static async Task MergeSwimmersAsync(WebApplication app, string[] args)
    {
        var mergePairs = ReadPairs(args, "--merge-swimmers")?.Select(p => new SwimmerMergePair(p.Canonical, p.Duplicate)).ToList();
        if (mergePairs is null) return;

        using var scope = app.Services.CreateScope();
        var merge = scope.ServiceProvider.GetRequiredService<ISwimmerMergeService>();
        var mergeReport = await merge.MergeAsync(mergePairs, dryRun: !args.Contains("--apply"));
        Console.WriteLine(mergeReport.DryRun
            ? "=== DRY-RUN: план склейки, БД не изменена (добавь --apply для применения) ==="
            : "=== ПРИМЕНЕНО ===");
        foreach (var p in mergeReport.Pairs)
        {
            Console.WriteLine($"[{p.Status}] canonical {p.CanonicalId} ← duplicate {p.DuplicateId}");
            foreach (var a in p.Actions) Console.WriteLine($"    {a}");
            foreach (var c in p.Conflicts) Console.WriteLine($"    !! {c}");
        }
        return;
    }
}
