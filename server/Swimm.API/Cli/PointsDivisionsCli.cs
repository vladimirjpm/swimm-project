using Microsoft.EntityFrameworkCore;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;

namespace Swimm.API.Cli;

/// <summary>Консольный разбор двух клубных зачётов (юниоры / взрослые) одного события.</summary>
internal static class PointsDivisionsCli
{
    // Два зачёта чемпионата «לנוער ובוגרים» по клубам — сверять с таблицами федерации
    // «ניקוד נוער/בוגרים סופי» (docs/data-integrity.md, И-72):
    //   dotnet run -- --points-divisions <eventId> [--rule <id>] [--top <N>]
    // Шкала — из правила события (или --rule); схема «юниоры + взрослые» применяется всегда,
    // привязано такое правило или нет: прогон нужен как раз ДО привязки. Только читает.
    internal static async Task RunAsync(WebApplication app, string[] args)
    {
        var index = Array.IndexOf(args, "--points-divisions") + 1;
        if (index >= args.Length || !int.TryParse(args[index], out var eventId))
        {
            Console.Error.WriteLine("Usage: dotnet run -- --points-divisions <eventId> [--rule <id>] [--top <N>]");
            Environment.ExitCode = 1;
            return;
        }

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();

        var days = await db.Competitions.AsNoTracking()
            .Where(c => c.EventId == eventId)
            .OrderBy(c => c.DayNumber)
            .Select(c => new { c.Id, c.Name, c.PointRuleClubsId })
            .ToListAsync();
        if (days.Count == 0)
        {
            Console.Error.WriteLine($"У события #{eventId} нет дней");
            Environment.ExitCode = 1;
            return;
        }

        var ruleId = IntArg(args, "--rule") ?? days[0].PointRuleClubsId;
        var rule = ruleId is null ? null : await db.PointRulesClubs.AsNoTracking()
            .Include(r => r.Entries).FirstOrDefaultAsync(r => r.Id == ruleId);
        if (rule is null)
        {
            Console.Error.WriteLine("Правило клубных очков не привязано — укажите --rule <id>");
            Environment.ExitCode = 1;
            return;
        }

        var tables = await YouthAdultStandingsQuery.LoadAsync(db.Results, rule, days.Select(d => d.Id).ToList());
        var top = IntArg(args, "--top") ?? 15;

        Console.WriteLine($"«{days[0].Name}», событие #{eventId}, дней {days.Count}, шкала правила #{rule.Id} {rule.Version}");
        Print("Юниоры (утро по возрастам + юниорские эстафеты)", tables.Youth, top);
        Print("Взрослые (вечер по общему месту + взрослые эстафеты)", tables.Adult, top);
    }

    private static void Print(string title, IReadOnlyList<YouthAdultStandingsQuery.ClubLine> lines, int top)
    {
        Console.WriteLine();
        Console.WriteLine($"{title}: клубов {lines.Count}, очков {lines.Sum(l => l.Total)}");
        Console.WriteLine("   #   муж   жен  всего  клуб");
        var place = 0;
        foreach (var l in lines.Take(top))
            Console.WriteLine($"  {++place,2} {l.Male,5} {l.Female,5} {l.Total,6}  #{l.ClubId} {l.Club}");
    }

    private static int? IntArg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name) + 1;
        return i > 0 && i < args.Length && int.TryParse(args[i], out var value) ? value : null;
    }
}
