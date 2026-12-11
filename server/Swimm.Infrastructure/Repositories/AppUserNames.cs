using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Repositories;

/// <summary><see cref="IAppUserNames"/>: имена из <c>Sys_AppUsers</c> одним запросом.</summary>
public sealed class AppUserNames(SwimmDbContext db) : IAppUserNames
{
    public async Task<IReadOnlyDictionary<int, string>> GetAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return new Dictionary<int, string>();
        return await db.AppUsers.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }
}
