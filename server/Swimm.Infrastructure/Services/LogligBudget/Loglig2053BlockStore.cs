using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>«:2053 закрыт до» процесса в базе (П1, docs/plans/loglig-week-budget-plan.md §5). Тесты подставляют фейк.</summary>
public interface ILoglig2053BlockStore
{
    /// <summary>Строка процесса; null — 429 этот процесс ещё не получал.</summary>
    Task<Loglig2053Block?> LoadAsync(string process, CancellationToken ct = default);

    /// <summary>Записать (перезаписать) строку процесса.</summary>
    Task SaveAsync(Loglig2053Block block, CancellationToken ct = default);
}

/// <summary>
/// <c>Sys_Loglig2053Blocks</c>. Синглтон: контекст — из своего scope на вызов. Запись на Postgres — сырой upsert
/// (мимо перехватчика кэша, таблицу не читает ни одна запись кэша); InMemory (тесты) — обычным путём.
/// </summary>
public sealed class Loglig2053BlockStore(IServiceScopeFactory scopes) : ILoglig2053BlockStore
{
    public async Task<Loglig2053Block?> LoadAsync(string process, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        return await db.Loglig2053Blocks.AsNoTracking().SingleOrDefaultAsync(b => b.Process == process, ct);
    }

    public async Task SaveAsync(Loglig2053Block block, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "Sys_Loglig2053Blocks" ("Process", "Until", "RetryAfterRaw", "SetAt")
                VALUES ({block.Process}, {block.Until}, {block.RetryAfterRaw}, {block.SetAt})
                ON CONFLICT ("Process") DO UPDATE
                    SET "Until" = EXCLUDED."Until",
                        "RetryAfterRaw" = EXCLUDED."RetryAfterRaw",
                        "SetAt" = EXCLUDED."SetAt"
                """, ct);
            return;
        }

        var row = await db.Loglig2053Blocks.FindAsync([block.Process], ct);
        if (row is null) db.Loglig2053Blocks.Add(row = new Loglig2053Block { Process = block.Process });
        row.Until = block.Until;
        row.RetryAfterRaw = block.RetryAfterRaw;
        row.SetAt = block.SetAt;
        await db.SaveChangesAsync(ct);
    }
}
