using System.Net;
using Microsoft.EntityFrameworkCore;
using Moq;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;
using static Swimm.Tests.LogligRowPlayerTests;

namespace Swimm.Tests;

/// <summary>
/// Ночной шаг страниц (этап 2б, П2, docs/plans/loglig-2b-night-queue-spec.md §6): план — только дисциплины, где плыл
/// пловец без loglig-id; чтение — не больше лимита; сопоставление без строк без времени; все запросы — вид
/// <c>heat-pages</c>. Данные — те же, что у <see cref="LogligRowPlayerTests"/> (братья בדארנה, loglig 9453).
/// </summary>
public class LogligRowPlayerNightTests
{
    private static readonly LogligRowsNightTarget Target = new(CompId, null, null);

    private static LogligDisciplineGridRowDto Grid(int id, string style, string distance, string gender, bool relay = false) =>
        new(id, null, "", "", style, distance, gender, "", relay, null, null, 0, 0);

    // ── План ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Plan_NobodyWithoutLogligId_NoRequests()
    {
        using var db = Db();
        foreach (var s in db.Swimmers) { s.LogligId = 900 + s.Id; s.LogligIdStatus = "Verified"; }
        db.SaveChanges();
        var (service, provider, _) = Build(db);

        var plan = await service.PlanPagesAsync(Target);

        Assert.True(plan.Ok);
        Assert.Equal((0, 0), (plan.Wanted, plan.Requests));
        Assert.Empty(plan.Pages);
        Assert.Empty(provider.Invocations);
    }

    [Fact]
    public async Task Plan_OnlyStyleDistanceGender_RelaysSkipped_ProgrammeOrder_GridUnderHeatPages()
    {
        using var db = Db();
        var (service, provider, _) = Build(db);
        string? purpose = null;
        provider.Setup(p => p.FetchDisciplineGridAsync(LogligCompetition, It.IsAny<CancellationToken>()))
            .Callback(() => purpose = Loglig2053Purpose.Current)
            .ReturnsAsync([
                Grid(5, "freestyle", "100", "female"),          // пол другой
                Grid(4, "freestyle", "100", "none"),            // мастерс: пол сетки неизвестен — берём
                Grid(3, "backstroke", "100", "male"),           // стиль другой
                Grid(2, "freestyle", "4X50", "male", relay: true),
                Grid(1, "freestyle", "50", "male"),             // дистанция другая
                Grid(EventId, "Freestyle", "100", "male"),
            ]);

        var plan = await service.PlanPagesAsync(Target);

        Assert.True(plan.Ok);
        Assert.Equal((3, 1), (plan.Wanted, plan.Requests));
        Assert.Equal([4, EventId], plan.Pages);
        Assert.Equal(Loglig2053Rows.HeatPages, purpose);
    }

    [Fact]
    public async Task Plan_GridRefused_Stopped()
    {
        using var db = Db();
        var (service, provider, _) = Build(db);
        provider.Setup(p => p.FetchDisciplineGridAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("потолок", null, HttpStatusCode.TooManyRequests));

        var plan = await service.PlanPagesAsync(Target);

        Assert.True(plan.Stopped);
        Assert.False(plan.Ok);
    }

    [Theory]
    [InlineData("medley", "individual_medley")]
    [InlineData("Individual_Medley", "individual_medley")]
    [InlineData(" Butterfly ", "butterfly")]
    public void Plan_StyleNormalised(string grid, string ours) =>
        Assert.Equal([7], LogligRowPlayerPagePlanRules.Plan([Grid(7, grid, "200", "male")], [new LogligPageWanted(ours, "200", "male")]));

    // ── Чтение ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Stamp_NoMoreThanLimit_RemovesRead_UntimedNotMatched_AllHeatPages()
    {
        using var db = Db();
        await AddNoShowRowAsync(db);
        var (service, provider, audit) = Build(db);
        var purposes = new List<string?>();
        provider.Setup(p => p.FetchEventResultsAsync(EventId, It.IsAny<CancellationToken>()))
            .Callback(() => purposes.Add(Loglig2053Purpose.Current))
            .ReturnsAsync(PageWithNoShow());

        var report = await service.StampPagesAsync(Target, [EventId, OtherEvent], maxRequests: 1, LogligRowsNightRules.Trigger);

        Assert.True(report.Ok);
        Assert.Equal((1, 1, 3), (report.PagesRead, report.Requests, report.Written));
        Assert.Equal([OtherEvent], report.PagesLeft);
        Assert.False(report.Stopped);
        provider.Verify(p => p.FetchEventResultsAsync(OtherEvent, It.IsAny<CancellationToken>()), Times.Never);
        provider.Verify(p => p.FetchEventIdsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        // Страница с неявкой прочитана целиком, но прочитаны не все — строка без времени игрока не получает.
        Assert.Null((await db.Results.AsNoTracking().SingleAsync(r => r.Id == 13)).LogligPlayerId);
        Assert.Equal(Mahmud, (await db.Results.AsNoTracking().SingleAsync(r => r.Id == 10)).LogligPlayerId);
        Assert.Equal([Loglig2053Rows.HeatPages], purposes);
        Assert.Contains("\"Trigger\":\"night\"", Assert.Single(audit).DetailsJson);
    }

    [Fact]
    public async Task Stamp_FullPageFallback_CountsInLimit()
    {
        using var db = Db();
        var (service, provider, _) = Build(db, modalHasLinks: false);

        var tight = await service.StampPagesAsync(Target, [EventId], maxRequests: 1, "night");
        Assert.Equal(0, tight.PagesRead);                                           // на запасную страницу места нет
        Assert.Equal([EventId], tight.PagesLeft);
        provider.Verify(p => p.FetchEventResultsFullPageAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);

        var enough = await service.StampPagesAsync(Target, [EventId], maxRequests: 2, "night");
        Assert.Equal((1, 2, 3), (enough.PagesRead, enough.Requests, enough.Written));
        Assert.Empty(enough.PagesLeft);
    }

    [Fact]
    public async Task Stamp_Refused_StopsAndKeepsPages()
    {
        using var db = Db();
        var (service, provider, _) = Build(db);
        provider.Setup(p => p.FetchEventResultsAsync(OtherEvent, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("дневное число вида выбрано", null, HttpStatusCode.TooManyRequests));

        var report = await service.StampPagesAsync(Target, [OtherEvent, EventId], maxRequests: 10, "night");

        Assert.True(report.Stopped);
        Assert.Equal([OtherEvent, EventId], report.PagesLeft);
        provider.Verify(p => p.FetchEventResultsAsync(EventId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Stamp_UnreadablePage_StaysInPlan()
    {
        using var db = Db();
        var (service, provider, _) = Build(db);
        provider.Setup(p => p.FetchEventResultsAsync(OtherEvent, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("сеть"));

        var report = await service.StampPagesAsync(Target, [OtherEvent, EventId], maxRequests: 10, "night");

        Assert.False(report.Stopped);
        Assert.Equal(1, report.PagesRead);
        Assert.Equal([OtherEvent], report.PagesLeft);
    }

    [Fact]
    public async Task Stamp_ZeroRoom_NoRequests()
    {
        using var db = Db();
        var (service, provider, audit) = Build(db);

        var report = await service.StampPagesAsync(Target, [EventId], maxRequests: 0, "night");

        Assert.Equal(0, report.Requests);
        Assert.Equal([EventId], report.PagesLeft);
        Assert.Empty(provider.Invocations);
        Assert.Empty(audit);
    }
}
