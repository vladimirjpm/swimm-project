using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Swimm.Application.Abstractions;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Счёт лимитов по адресам в <c>Sys_ReadApiIpQuotaCounts</c> (З3г). Синглтон: контекст — из своего scope на вызов.
/// На Postgres прибавка — сырой <c>INSERT … ON CONFLICT DO UPDATE</c>: атомарно (сайт и админка не затирают друг
/// друга) и мимо перехватчика кэша — таблицу не читает ни одна запись кэша, сбрасывать нечего. InMemory (тесты) —
/// обычным путём.
/// </summary>
public sealed class ReadApiIpQuotaStore(IServiceScopeFactory scopes) : IReadApiIpQuotaStore
{
    public async Task<IReadOnlyList<ReadApiIpQuotaCount>> LoadDayAsync(DateOnly day, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        return await db.ReadApiIpQuotaCounts.AsNoTracking()
            .Where(c => c.Day == day)
            .OrderBy(c => c.Rule)
            .Select(c => new ReadApiIpQuotaCount(c.Rule, c.Used, c.Rejected))
            .ToListAsync(ct);
    }

    public async Task AddAsync(IReadOnlyCollection<ReadApiIpQuotaDelta> deltas, CancellationToken ct = default)
    {
        if (deltas.Count == 0) return;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        var now = DateTime.UtcNow;

        if (db.Database.IsNpgsql())
        {
            foreach (var d in deltas)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "Sys_ReadApiIpQuotaCounts" ("Rule", "Day", "Used", "Rejected", "UpdatedAt")
                    VALUES ({d.Rule}, {d.Day}, {d.Used}, {d.Rejected}, {now})
                    ON CONFLICT ("Rule", "Day") DO UPDATE
                        SET "Used" = "Sys_ReadApiIpQuotaCounts"."Used" + EXCLUDED."Used",
                            "Rejected" = "Sys_ReadApiIpQuotaCounts"."Rejected" + EXCLUDED."Rejected",
                            "UpdatedAt" = EXCLUDED."UpdatedAt"
                    """, ct);
            return;
        }

        foreach (var d in deltas)
        {
            var row = await db.ReadApiIpQuotaCounts.FindAsync([d.Rule, d.Day], ct);
            if (row is null)
                db.ReadApiIpQuotaCounts.Add(row = new Domain.Entities.ReadApiIpQuotaCount { Rule = d.Rule, Day = d.Day });
            row.Used += d.Used;
            row.Rejected += d.Rejected;
            row.UpdatedAt = now;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task PruneAsync(DateOnly before, CancellationToken ct = default)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SwimmDbContext>();
        if (db.Database.IsNpgsql())
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""DELETE FROM "Sys_ReadApiIpQuotaCounts" WHERE "Day" < {before}""", ct);
            return;
        }
        db.ReadApiIpQuotaCounts.RemoveRange(db.ReadApiIpQuotaCounts.Where(c => c.Day < before));
        await db.SaveChangesAsync(ct);
    }
}
