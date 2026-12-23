using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;
using static Swimm.Application.Inbox.InboxDownloadRules;

namespace Swimm.Tests;

/// <summary>Результаты и промежуточные многодневки каждый вечер (docs/plans/multiday-auto-import-plan.md, М6).</summary>
public class InboxDailyRulesTests
{
    private const string ResultsId = "comp16923.RESULTS", SplitsId = "comp16923.RESULTS_SPLITS";
    private const string Folder = "ISR/20261222_comp16923_loglig16174_ארנה/";

    /// <summary>Декабрь 2026, время Израиля (UTC+2).</summary>
    private static DateTime Il(int day, int hour, int minute = 0) =>
        new DateTime(2026, 12, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-2);

    private sealed class Store(IReadOnlyList<InboxBlob> blobs, bool fail) : IInboxBlobStore
    {
        public bool IsConfigured => true;
        public Task<IReadOnlyList<InboxBlob>> ListAsync(string prefix, CancellationToken ct) =>
            fail ? throw new InvalidOperationException("нет доступа") : Task.FromResult(blobs);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct) => throw new NotSupportedException();
    }

    private static InboxBlob File(string name, DateTime at) => new(Folder + name, "e", 10, at);

    /// <summary>Чемпионат 22–26.12; занесены <paramref name="pulled"/> (штамп compID — только у первого дня, как на проде).</summary>
    private static async Task<SwimmDbContext> DbAsync(params int[] pulled)
    {
        var db = new SwimmDbContext(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase("inbox-daily-" + Guid.NewGuid()).Options);
        DateTime D(int day) => new(2026, 12, day, 0, 0, 0, DateTimeKind.Utc);
        db.DiscoveredCompetitions.AddRange(
            new DiscoveredCompetition { OrgCompId = 16923, Name = "ארנה", DateStart = D(22), DateEnd = D(26), LogligId = 16174 },
            new DiscoveredCompetition { OrgCompId = 500, Name = "Один день", DateStart = D(23), DateEnd = D(23), LogligId = 777 });
        var ev = new CompetitionEvent { Name = "ארנה" };
        db.Add(ev);
        await db.SaveChangesAsync();
        foreach (var day in pulled)
        {
            var c = new Competition
            {
                Name = "ארנה", Date = $"{day}/12/2026", PoolType = "25m", EventId = ev.Id, HasSplits = true,
                OrgCompId = day == pulled[0] ? 16923 : null,
            };
            db.Competitions.Add(c);
            await db.SaveChangesAsync();
            db.Results.Add(new ResultRecord
            {
                CompetitionId = c.Id, Distance = "50", Gender = "male", CompetitionDate = D(day),
                TimeOriginal = "30.00", AgeGroup = "Open", EventStyleAge = "50 freestyle Open", Position = 1,
            });
        }
        await db.SaveChangesAsync();
        return db;
    }

    private static Task<InboxStatusDto> StatusAsync(SwimmDbContext db, DateTime now, bool fail = false, params InboxBlob[] files) =>
        new InboxService(db, new Store(files, fail)).GetStatusAsync(DateOnly.FromDateTime(now.AddHours(2)), now);

    private static async Task<List<InboxTaskDto>> TasksAsync(SwimmDbContext db, DateTime now, params InboxBlob[] files) =>
        (await StatusAsync(db, now, false, files)).Tasks.Where(t => t.Id is ResultsId or SplitsId).ToList();

    [Fact]
    public async Task First_day_in_base_keeps_championship_listed_and_next_evening_asks_both_files()
    {
        await using var db = await DbAsync(22);
        var old = File("results.pdf", Il(22, 17, 53));

        var before = await StatusAsync(db, Il(23, 21, 29), false, old);
        Assert.Contains(before.Competitions, c => c.OrgCompId == 16923);
        Assert.DoesNotContain(before.Tasks, t => t.Id is ResultsId or SplitsId);

        var tasks = await TasksAsync(db, Il(23, 21, 30), old);
        Assert.Equal([ResultsId, SplitsId], tasks.Select(t => t.Id).Order());
        var results = tasks.Single(t => t.Id == ResultsId);
        var splits = tasks.Single(t => t.Id == SplitsId);
        Assert.Equal((InboxTaskRules.Kinds.Results, "results.pdf", Statuses.Redownload), (results.Kind, results.Filename, results.Status));
        Assert.Equal((InboxTaskRules.Kinds.Results, "results-splits.pdf", Statuses.ToDownload), (splits.Kind, splits.Filename, splits.Status));
        Assert.EndsWith("competitionId=16174&culture=he-IL&isSplitResults=true&isByHeat=false", splits.Url);
        Assert.All(tasks, t => Assert.Contains("после вечера 23.12", t.What));
        Assert.All(tasks, t => Assert.DoesNotContain("неполный", t.What));
    }

    [Fact]
    public async Task Fresh_file_closes_the_task_until_next_evening()
    {
        await using var db = await DbAsync(22);
        InboxBlob[] files = [File("results.pdf", Il(23, 21, 40)), File("results-splits.pdf", Il(23, 21, 45))];

        Assert.Empty(await TasksAsync(db, Il(23, 22), files));
        Assert.Empty(await TasksAsync(db, Il(24, 12), files));
        Assert.Equal(2, (await TasksAsync(db, Il(24, 21, 30), files)).Count);
        // Обновили только результаты — промежуточные всё ещё нужны.
        Assert.Equal([SplitsId], (await TasksAsync(db, Il(24, 22), File("results.pdf", Il(24, 21, 50)), files[1])).Select(t => t.Id));
    }

    [Fact]
    public async Task Missed_evening_is_asked_next_day_and_a_day_in_base_is_not()
    {
        await using (var db = await DbAsync(22))
            Assert.Equal(2, (await TasksAsync(db, Il(24, 9), File("results.pdf", Il(22, 22)))).Count);
        await using (var db = await DbAsync(22, 23))
            Assert.Empty(await TasksAsync(db, Il(24, 9)));
    }

    [Fact]
    public async Task All_days_in_base_or_accepted_as_is_leaves_nothing_to_ask()
    {
        await using (var db = await DbAsync(22, 23, 24, 25, 26))
            Assert.DoesNotContain((await StatusAsync(db, Il(27, 9))).Competitions, c => c.OrgCompId == 16923);
        await using (var db = await DbAsync(22))
        {
            db.Competitions.Single().PartialResultsAcceptedAt = Il(27, 8);
            await db.SaveChangesAsync();
            Assert.DoesNotContain((await StatusAsync(db, Il(27, 9))).Competitions, c => c.OrgCompId == 16923);
        }
    }

    [Fact]
    public async Task Nothing_in_base_yet_asks_from_first_evening()
    {
        await using var db = await DbAsync();
        Assert.Empty(await TasksAsync(db, Il(22, 18)));
        Assert.Equal(2, (await TasksAsync(db, Il(22, 21, 30))).Count);
    }

    [Fact]
    public async Task Report_postpones_only_its_own_file()
    {
        await using var db = await DbAsync(22);
        var svc = new InboxService(db, new Store([], false));
        Assert.True((await svc.ReportAsync(1, new InboxReportRequest(SplitsId, "not_found"), new(2026, 12, 23), Il(23, 21, 35))).Accepted);
        Assert.Equal([ResultsId], (await TasksAsync(db, Il(23, 21, 40))).Select(t => t.Id));
        Assert.Equal(2, (await TasksAsync(db, Il(24, 9))).Count);
    }

    [Fact]
    public async Task Unreadable_folder_asks_results_only()
    {
        await using var db = await DbAsync(22);
        var tasks = (await StatusAsync(db, Il(23, 22), fail: true)).Tasks;
        Assert.Contains(tasks, t => t.Id == ResultsId);
        Assert.DoesNotContain(tasks, t => t.Id == SplitsId);
    }

    [Fact]
    public async Task One_day_competition_is_unchanged()
    {
        await using var db = await DbAsync(22);
        var c = (await StatusAsync(db, Il(23, 12))).Competitions.Single(x => x.OrgCompId == 500);
        Assert.Equal(Statuses.ToDownload, c.Files[Results].Status);
        Assert.False(c.Files.ContainsKey(ResultsSplits));
    }
}
