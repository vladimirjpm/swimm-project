using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.Inbox;
using Xunit;
using static Swimm.Tests.LogligRowPlayerTests;

namespace Swimm.Tests;

/// <summary>
/// Задания «страницы loglig для id пловцов» (19.12.2026): сначала программа соревнования, по ней — страницы дисциплин,
/// где плыл пловец без loglig-id; лежащая в папке страница разбирается штатным шагом игроков без запросов к loglig.
/// Данные — те же, что у <see cref="LogligRowPlayerTests"/> (старт 06.10.2023, loglig 9453, дисциплина 41431).
/// </summary>
public class InboxPagesServiceTests
{
    private static readonly DateTime Now = new(2023, 10, 20, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Day = new(2023, 10, 20);
    private const string GridPath = "ISR/_pages/grid-9453.html", EventPath = "ISR/_pages/event-41431.html";

    private sealed class Store(Dictionary<string, string> files) : IInboxBlobStore
    {
        public bool IsConfigured => true;
        public IReadOnlyList<InboxBlob> Blobs => files.Select(f => new InboxBlob(f.Key, "etag-" + Guid.NewGuid(), f.Value.Length, Now)).ToList();
        public Task<IReadOnlyList<InboxBlob>> ListAsync(string prefix, CancellationToken ct) => Task.FromResult(Blobs);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct) =>
            Task.FromResult<Stream>(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(files[path])));
    }

    private static LogligDisciplineGridRowDto Grid(int id, string style, string distance, string gender) =>
        new(id, null, "", "", style, distance, gender, "", false, null, null, 0, 0);

    private static (InboxPagesService Service, Mock<ICompetitionDiscoveryProvider> Provider) Build(SwimmDbContext db, Store store)
    {
        var (players, provider, _) = LogligRowPlayerTests.Build(db);
        provider.Setup(p => p.ParseDisciplineGrid("grid")).Returns([
            Grid(7, "backstroke", "100", "male"),       // стиль другой — не просим
            Grid(EventId, "freestyle", "100", "male"),
        ]);
        provider.Setup(p => p.ParseDisciplineGrid("junk")).Returns([]);
        provider.Setup(p => p.ParseEventResults("event")).Returns(Dto(Page()));
        return (new InboxPagesService(db, provider.Object, players, store, NullLogger<InboxPagesService>.Instance), provider);
    }

    [Fact]
    public async Task No_files_asks_for_the_programme_first()
    {
        using var db = Db();
        var store = new Store([]);
        var (service, _) = Build(db, store);

        var task = Assert.Single(await service.GetTasksAsync(store.Blobs, Day, Now));

        Assert.Equal(("grid9453", "heat_grid", "to_download"), (task.Id, task.Kind, task.Status));
        Assert.Equal("https://loglig.com:2053/LeagueTable/AthleticsDisciplines/9453?dateFilter=%D7%94%D7%9B%D7%9C", task.Url);
        Assert.Equal(("inbox/ISR/_pages/", "grid-9453.html"), (task.Folder, task.Filename));
        Assert.Equal((CompId, LogligCompetition), (task.OrgCompId, task.LogligId));
    }

    [Fact]
    public async Task Programme_in_folder_asks_only_for_pages_where_swimmer_without_id_swam()
    {
        using var db = Db();
        var store = new Store(new() { [GridPath] = "grid" });
        var (service, _) = Build(db, store);

        var task = Assert.Single(await service.GetTasksAsync(store.Blobs, Day, Now));

        Assert.Equal(("page41431", "heat_page", "event-41431.html"), (task.Id, task.Kind, task.Filename));
        Assert.Equal("https://loglig.com:2053/LeagueTable/AthleticsDisciplineResults/41431?isModal=True&showCategories=True", task.Url);
    }

    [Fact]
    public async Task Wrong_programme_file_is_asked_again()
    {
        using var db = Db();
        var store = new Store(new() { [GridPath] = "junk" });
        var (service, _) = Build(db, store);

        var task = Assert.Single(await service.GetTasksAsync(store.Blobs, Day, Now));

        Assert.Equal(("grid9453", "redownload"), (task.Id, task.Status));
    }

    [Fact]
    public async Task Page_in_folder_is_applied_without_network()
    {
        using var db = Db();
        var store = new Store(new() { [GridPath] = "grid", [EventPath] = "event" });
        var (service, provider) = Build(db, store);

        var tasks = await service.GetTasksAsync(store.Blobs, Day, Now);

        Assert.Empty(tasks);
        Assert.Equal(Mahmud, (await db.Results.AsNoTracking().SingleAsync(r => r.Id == 10)).LogligPlayerId);
        provider.Verify(p => p.FetchEventResultsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        provider.Verify(p => p.FetchDisciplineGridAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Reported_attempt_hides_the_task_until_tomorrow()
    {
        using var db = Db();
        db.InboxAttempts.Add(new Swimm.Domain.Entities.InboxAttempt { TaskId = "grid9453", Result = "not_found", AttemptedAt = Now.AddHours(-1) });
        db.SaveChanges();
        var store = new Store([]);
        var (service, _) = Build(db, store);

        Assert.Empty(await service.GetTasksAsync(store.Blobs, Day, Now));
        Assert.Single(await service.GetTasksAsync(store.Blobs, Day.AddDays(1), Now.AddDays(1)));
    }

    [Fact]
    public async Task Old_results_are_not_asked()
    {
        using var db = Db();
        var store = new Store([]);
        var (service, _) = Build(db, store);

        Assert.Empty(await service.GetTasksAsync(store.Blobs, Day.AddDays(InboxPageRules.LookbackDays), Now.AddDays(InboxPageRules.LookbackDays)));
    }

    [Theory]
    [InlineData("grid9453", "grid9453")]
    [InlineData("PAGE41431", "page41431")]
    [InlineData("page0", null)]
    [InlineData("pages41431", null)]
    public void Report_id_is_recognised(string id, string? canonical) =>
        Assert.Equal(canonical, InboxTaskRules.Parse(id)?.Id);

    [Theory]
    [InlineData("ISR/_pages/grid-9453.html", 9453, null)]
    [InlineData("isr/_pages/Event-41431.HTM", null, 41431)]
    [InlineData("ISR/_pages/sub/event-1.html", null, null)]
    [InlineData("ISR/_cards/event-1.html", null, null)]
    public void File_names(string path, int? grid, int? ev) =>
        Assert.Equal((grid, ev), (InboxPageRules.GridIdOf(path), InboxPageRules.EventIdOf(path)));
}
