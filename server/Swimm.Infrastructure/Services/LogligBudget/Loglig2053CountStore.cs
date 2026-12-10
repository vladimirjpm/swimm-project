using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// <c>Sys_Loglig2053Counts</c> в базе. Синглтон: контекст — из своего scope на вызов. На Postgres прибавка — сырой
/// <c>INSERT … ON CONFLICT DO UPDATE</c>: атомарно (прод и ProdAdmin пишут в одну базу) и мимо перехватчика кэша —
/// таблицу не читает ни одна запись кэша. InMemory (тесты) — обычным путём. Образец — <c>ReadApiIpQuotaStore</c>.
/// </summary>
public sealed class Loglig2053CountStore(IServiceScopeFactory scopes) : ILoglig2053CountStore
{
    public async Task AddAsync(IReadOnlyCollection<Loglig2053CountDelta> deltas, CancellationToken ct = default)
    {
        if (deltas.Count == 0) return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        var now = DateTime.UtcNow;

        if (db.Database.IsNpgsql())
        {
            foreach (var d in deltas)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "Sys_Loglig2053Counts"
                        ("Day", "Process", "Job", "Kind", "Level", "Requests", "Refused429", "CapRefused", "Cap", "UpdatedAt")
                    VALUES ({d.Day}, {d.Process}, {d.Job}, {d.Kind}, {d.Level},
                        {d.Requests}, {d.Refused429}, {d.CapRefused}, {d.Cap}, {now})
                    ON CONFLICT ("Day", "Process", "Job", "Kind", "Level") DO UPDATE
                        SET "Requests" = "Sys_Loglig2053Counts"."Requests" + EXCLUDED."Requests",
                            "Refused429" = "Sys_Loglig2053Counts"."Refused429" + EXCLUDED."Refused429",
                            "CapRefused" = "Sys_Loglig2053Counts"."CapRefused" + EXCLUDED."CapRefused",
                            "Cap" = EXCLUDED."Cap",
                            "UpdatedAt" = EXCLUDED."UpdatedAt"
                    """, ct);
            return;
        }

        foreach (var d in deltas)
        {
            var row = await db.Loglig2053Counts.FindAsync([d.Day, d.Process, d.Job, d.Kind, d.Level], ct);
            if (row is null)
                db.Loglig2053Counts.Add(row = new Loglig2053Count
                    { Day = d.Day, Process = d.Process, Job = d.Job, Kind = d.Kind, Level = d.Level });
            row.Requests += d.Requests;
            row.Refused429 += d.Refused429;
            row.CapRefused += d.CapRefused;
            row.Cap = d.Cap;
            row.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> SumRequestsAsync(DateOnly day, string process, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        return await db.Loglig2053Counts.AsNoTracking()
            .Where(c => c.Day == day && c.Process == process)
            .SumAsync(c => c.Requests, ct);
    }

    public async Task<IReadOnlyDictionary<string, int>> SumByKindAsync(DateOnly day, string process, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        var rows = await db.Loglig2053Counts.AsNoTracking()
            .Where(c => c.Day == day && c.Process == process)
            .Select(c => new { c.Kind, c.Requests })
            .ToListAsync(ct);
        return rows.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Sum(r => r.Requests));
    }

    public async Task PruneAsync(DateOnly before, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""DELETE FROM "Sys_Loglig2053Counts" WHERE "Day" < {before}""", ct);
            return;
        }
        db.Loglig2053Counts.RemoveRange(db.Loglig2053Counts.Where(c => c.Day < before));
        await db.SaveChangesAsync(ct);
    }
}
