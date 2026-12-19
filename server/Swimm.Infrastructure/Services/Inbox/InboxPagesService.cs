using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.Inbox;

/// <summary>
/// Задания «страницы loglig для id пловцов» (<see cref="InboxPageRules"/>, Влад 19.12.2026). Кого ищем — как ночной шаг
/// страниц (П2): личные строки свежих результатов без игрока loglig у пловцов без подтверждённого loglig-id.
/// Сначала просим программу соревнования; по ней — только страницы дисциплин, где такой пловец плыл.
/// Лежащие в папке страницы разбираем парсером забора и отдаём штатному шагу
/// (<see cref="ILogligRowPlayerService.StampSuppliedPagesAsync"/>): id строк, привязка карточек (Р132), склейка дублей (Р137).
/// </summary>
public sealed class InboxPagesService(
    SwimmDbContext db,
    ICompetitionDiscoveryProvider provider,
    ILogligRowPlayerService players,
    IInboxBlobStore store,
    ILogger<InboxPagesService> log) : IInboxPagesService
{
    public const string Trigger = "inbox";

    /// <summary>Версии файлов (путь → ETag), которые уже разобраны: второй раз не читаем.</summary>
    private static readonly ConcurrentDictionary<string, string> Done = new();

    /// <summary>Разобранные программы (путь|ETag → дисциплины): статус открывают часто, файл большой.</summary>
    private static readonly ConcurrentDictionary<string, IReadOnlyList<LogligDisciplineGridRowDto>> Grids = new();

    private sealed record Target(int OrgCompId, int LogligId, string Name, DateTime LastDate, List<LogligPageWanted> Wanted);

    public async Task<IReadOnlyList<InboxTaskDto>> GetTasksAsync(
        IReadOnlyList<InboxBlob>? blobs, DateOnly today, DateTime nowUtc, CancellationToken ct = default)
    {
        if (blobs is null) return [];
        var targets = await LoadAsync(today, ct);
        if (targets.Count == 0) return [];

        var grids = new Dictionary<int, InboxBlob>();
        var events = new Dictionary<int, InboxBlob>();
        foreach (var blob in blobs)
        {
            if (blob.Size is <= 0 or > InboxPageRules.MaxSizeBytes) continue;
            if (InboxPageRules.GridIdOf(blob.Path) is int g) grids[g] = blob;
            else if (InboxPageRules.EventIdOf(blob.Path) is int e) events[e] = blob;
        }

        var journalFrom = nowUtc.AddDays(-2);
        var journal = (await db.InboxAttempts.AsNoTracking()
                .Where(a => a.AttemptedAt >= journalFrom && (a.TaskId.StartsWith("grid") || a.TaskId.StartsWith("page")))
                .Select(a => new { a.TaskId, a.AttemptedAt })
                .ToListAsync(ct))
            .ToLookup(a => a.TaskId, a => a.AttemptedAt);

        var tasks = new List<InboxTaskDto>();
        var parsed = 0;
        foreach (var t in targets)
        {
            if (!grids.TryGetValue(t.LogligId, out var gridBlob))
            {
                Add(tasks, InboxTaskRules.GridId(t.LogligId), InboxTaskRules.Kinds.HeatGrid, t,
                    "Программа соревнования (список дисциплин) — сохранить страницу как есть",
                    InboxPageRules.GridUrl(t.LogligId), InboxPageRules.GridFile(t.LogligId), false);
                continue;
            }

            var grid = await GridAsync(gridBlob, ct);
            if (grid is null || grid.Count == 0)
            {
                // Файл лежит, но это не программа — нужен заново.
                Add(tasks, InboxTaskRules.GridId(t.LogligId), InboxTaskRules.Kinds.HeatGrid, t,
                    "Программа соревнования — прежний файл не подошёл, нужен свежий",
                    InboxPageRules.GridUrl(t.LogligId), InboxPageRules.GridFile(t.LogligId), true);
                continue;
            }

            var supplied = new List<(LogligSuppliedPage Page, InboxBlob Blob)>();
            foreach (var eventId in LogligRowPlayerPagePlanRules.Plan(grid, t.Wanted))
            {
                if (!events.TryGetValue(eventId, out var blob))
                {
                    Add(tasks, InboxTaskRules.PageId(eventId), InboxTaskRules.Kinds.HeatPage, t,
                        "Страница результатов дисциплины — сохранить как есть (нужны id пловцов)",
                        InboxPageRules.EventUrl(eventId), InboxPageRules.EventFile(eventId), false);
                    continue;
                }
                // Разобрана, а пловец всё ещё без id — страница не помогла (нет пары по заплыву/дорожке/времени): не просим снова.
                if (Done.TryGetValue(blob.Path, out var etag) && etag == blob.ETag) continue;
                if (parsed >= InboxPageRules.MaxParsePerRequest) continue;
                parsed++;
                if (await ReadEventAsync(blob, ct) is { } page) supplied.Add((new LogligSuppliedPage(eventId, page), blob));
                else Done[blob.Path] = blob.ETag;
            }

            if (supplied.Count > 0)
            {
                var report = await players.StampSuppliedPagesAsync(
                    new LogligRowsNightTarget(t.OrgCompId, null, t.LogligId), supplied.Select(s => s.Page).ToList(), Trigger, ct);
                log.LogInformation("«Что качать»: страницы compID {OrgCompId} ({Count} шт.) → {Message}",
                    t.OrgCompId, supplied.Count, report.Message);
                // Не состоялось (сбой записи) — оставляем на следующий запрос.
                if (report.Ok)
                    foreach (var (_, blob) in supplied) Done[blob.Path] = blob.ETag;
            }
        }
        return tasks.Take(InboxPageRules.MaxTasks).ToList();

        void Add(List<InboxTaskDto> list, string id, string kind, Target t, string what, string url, string file, bool again)
        {
            var check = InboxAttemptRules.Build(InboxPageRules.ChecksPerDay, InboxTaskRules.Attempts(journal[id]), today);
            if (!InboxAttemptRules.Due(check, nowUtc)) return;
            list.Add(new InboxTaskDto(id, kind, 0, t.Name, what, url,
                InboxStatusRules.Container + "/" + InboxPageRules.Folder, file,
                again ? InboxDownloadRules.Statuses.Redownload : InboxDownloadRules.Statuses.ToDownload,
                t.OrgCompId, t.LogligId, check));
        }
    }

    /// <summary>Соревнования со строками без игрока у пловцов без loglig-id, свежее первым; только с loglig-id соревнования.</summary>
    private async Task<List<Target>> LoadAsync(DateOnly today, CancellationToken ct)
    {
        // Results.CompetitionDate — timestamp БЕЗ пояса: параметр с Kind=Utc Npgsql туда не пишет.
        var since = today.AddDays(-InboxPageRules.LookbackDays).ToDateTime(TimeOnly.MinValue);
        var verified = SwimmerClubRefreshService.VerifiedLogligIds(db.Swimmers).Select(s => s.Id);
        var rows = await db.Results.AsNoTracking()
            .Where(r => r.CompetitionDate >= since && r.RelayId == null && r.LogligPlayerId == null
                        && !verified.Contains(r.SwimmerId))
            .Select(r => new
            {
                Org = r.Competition.OrgCompId ?? (r.Competition.Event != null ? r.Competition.Event.OrgCompId : null),
                r.CompetitionDate, Style = r.Style!.Name, r.Distance, r.Gender,
            })
            .ToListAsync(ct);
        var byOrg = rows.Where(r => r.Org is not null).GroupBy(r => r.Org!.Value).ToList();
        if (byOrg.Count == 0) return [];

        var orgs = byOrg.Select(g => g.Key).ToList();
        var discovered = await db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => orgs.Contains(d.OrgCompId) && d.LogligId != null)
            .Select(d => new { d.OrgCompId, LogligId = d.LogligId!.Value, d.Name })
            .ToListAsync(ct);
        var info = discovered.GroupBy(d => d.OrgCompId).ToDictionary(g => g.Key, g => g.First());

        return byOrg.Where(g => info.ContainsKey(g.Key))
            .Select(g => new Target(g.Key, info[g.Key].LogligId, info[g.Key].Name, g.Max(r => r.CompetitionDate),
                g.Select(r => new LogligPageWanted(r.Style, r.Distance, r.Gender)).Distinct().ToList()))
            .OrderByDescending(t => t.LastDate).ThenBy(t => t.OrgCompId)
            .Take(InboxPageRules.MaxCompetitions)
            .ToList();
    }

    private async Task<IReadOnlyList<LogligDisciplineGridRowDto>?> GridAsync(InboxBlob blob, CancellationToken ct)
    {
        var key = blob.Path + "|" + blob.ETag;
        if (Grids.TryGetValue(key, out var cached)) return cached;
        try
        {
            var grid = provider.ParseDisciplineGrid(await ReadAsync(blob, ct));
            if (grid.Count == 0) log.LogWarning("«Что качать»: {Path} — не программа соревнования loglig", blob.Path);
            return Grids[key] = grid;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "«Что качать»: программу {Path} разобрать не удалось", blob.Path);
            return Grids[key] = [];
        }
    }

    private async Task<LogligEventResultsDto?> ReadEventAsync(InboxBlob blob, CancellationToken ct)
    {
        try
        {
            return provider.ParseEventResults(await ReadAsync(blob, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "«Что качать»: страницу {Path} разобрать не удалось", blob.Path);
            return null;
        }
    }

    private async Task<string> ReadAsync(InboxBlob blob, CancellationToken ct)
    {
        await using var stream = await store.OpenReadAsync(blob.Path, ct);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(ct);
    }
}
