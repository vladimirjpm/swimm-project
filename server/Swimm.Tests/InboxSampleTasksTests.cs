using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>Разовые образцы PDF в списке заданий Inbox (docs/plans/multiday-auto-import-plan.md §6).</summary>
public class InboxSampleTasksTests
{
    private const string ByHeat = "comp16923.SAMPLE_BYHEAT";
    private const string Folder = "ISR/20261222_comp16923_loglig16174_ארנה/";
    // 23.12.2026 21:30 по Израилю = 19:30 UTC.
    private static readonly DateTime Evening = new(2026, 12, 23, 19, 30, 0, DateTimeKind.Utc);
    private static readonly DateOnly Day = new(2026, 12, 23);

    private sealed class Store(string[] paths, bool fail) : IInboxBlobStore
    {
        public bool IsConfigured => true;
        public Task<IReadOnlyList<InboxBlob>> ListAsync(string prefix, CancellationToken ct) =>
            fail ? throw new InvalidOperationException("нет доступа")
                : Task.FromResult<IReadOnlyList<InboxBlob>>(paths.Select(p => new InboxBlob(p, "e", 10, Evening)).ToList());
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct) => throw new NotSupportedException();
    }

    private static async Task<SwimmDbContext> DbAsync()
    {
        var db = new SwimmDbContext(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase("inbox-samples-" + Guid.NewGuid()).Options);
        DateTime D(int day) => new(2026, 12, day, 0, 0, 0, DateTimeKind.Utc);
        db.DiscoveredCompetitions.AddRange(
            new DiscoveredCompetition { OrgCompId = 16923, Name = "ארנה", DateStart = D(22), DateEnd = D(26), LogligId = 16174 },
            new DiscoveredCompetition { OrgCompId = 500, Name = "Другое", DateStart = D(23), DateEnd = D(23), LogligId = 777 });
        await db.SaveChangesAsync();
        return db;
    }

    private static async Task<List<InboxTaskDto>> SamplesAsync(SwimmDbContext db, DateTime now, bool fail = false, params string[] files) =>
        (await new InboxService(db, new Store(files, fail)).GetStatusAsync(DateOnly.FromDateTime(now), now))
            .Tasks.Where(t => t.Kind == InboxTaskRules.Kinds.Sample).ToList();

    [Fact]
    public async Task Asked_after_evening_finals_with_url_folder_and_name()
    {
        await using var db = await DbAsync();
        Assert.Empty(await SamplesAsync(db, Evening.AddMinutes(-1)));

        var tasks = await SamplesAsync(db, Evening);
        Assert.Equal([ByHeat], tasks.Select(t => t.Id));
        Assert.Equal(["_sample-byheat.pdf"], tasks.Select(t => t.Filename));
        Assert.EndsWith("competitionId=16174&culture=he-IL&isSplitResults=false&isByHeat=true", tasks[0].Url);
        Assert.All(tasks, t => Assert.StartsWith("https://loglig.com/Leagues/", t.Url));
        Assert.All(tasks, t => Assert.Contains("comp16923", t.Folder));
    }

    [Fact]
    public async Task Gone_when_file_is_in_folder_and_not_asked_when_folder_is_unreadable()
    {
        await using var db = await DbAsync();
        Assert.Empty(await SamplesAsync(db, Evening, false, Folder + "_sample-byheat.pdf"));
        // Тот же файл в папке другого соревнования не считается.
        Assert.Single(await SamplesAsync(db, Evening, false, "ISR/20261223_comp500_x/_sample-byheat.pdf"));
        Assert.Empty(await SamplesAsync(db, Evening, fail: true));
    }

    [Fact]
    public async Task Report_is_accepted_and_postpones_the_task()
    {
        await using var db = await DbAsync();
        var svc = new InboxService(db, new Store([], false));
        Assert.True((await svc.ReportAsync(1, new InboxReportRequest(ByHeat, "not_found"), Day, Evening)).Accepted);

        Assert.Empty(await SamplesAsync(db, Evening.AddMinutes(1)));
        Assert.Single(await SamplesAsync(db, Evening.AddHours(12)));
    }
}
