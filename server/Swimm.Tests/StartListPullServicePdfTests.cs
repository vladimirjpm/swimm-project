using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Стартовый протокол из PDF «SL», загруженного руками (09.12.2026): те же фазы сверки, что у
/// забора со страниц; номер заплыва loglig — из прошлого забора, иначе временный.
/// </summary>
public partial class StartListPullServiceTests
{
    private static LogligStartListPdfEventDto PdfEvent(int number, params LogligStartListRowDto[] rows) =>
        new(number, "50 חופשי", "בנות 10", "freestyle", "50", "female", "10", false, rows);

    private static LogligStartListPdfDto Pdf(DateOnly? day, params LogligStartListPdfEventDto[] events) =>
        new(day, "Чемпионат", events);

    private static readonly DateOnly CompDay = new(2026, 2, 19);

    [Fact]
    public async Task Pdf_KnownEvent_KeepsDisciplineIdFromPagePull_NothingChanges()
    {
        await using var db = await SeedAsync(nameof(Pdf_KnownEvent_KeepsDisciplineIdFromPagePull_NothingChanges));
        var provider = new FakeProvider([Event(501, number: 1)],
            new() { [501] = StartList(Row(1, 4, 777, "Дана Леви", seed: null, heatStart: "10:06")) });
        await Service(db, provider).PullAsync(OrgCompId);

        // В PDF loglig-id нет: пловец находится по имени и году — тот же, кого завёл забор.
        var report = await Service(db, provider).ImportSheetPdfAsync(OrgCompId,
            Pdf(CompDay, PdfEvent(1, Row(1, 4, null, "Дана Леви", seed: null, heatStart: "10:06"))));

        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Equal((0, 0, 1), (report.Added, report.Removed, report.Unchanged));
        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(501, entry.OrgDisciplineId);
        Assert.Contains("PDF", report.Error);
    }

    [Fact]
    public async Task Pdf_NoPagePull_ProvisionalId_ThenPagePullReplacesIt()
    {
        await using var db = await SeedAsync(nameof(Pdf_NoPagePull_ProvisionalId_ThenPagePullReplacesIt));
        var provider = new FakeProvider([Event(501, number: 1)],
            new() { [501] = StartList(Row(1, 4, 777, "Дана Леви")) });

        var pdf = await Service(db, provider).ImportSheetPdfAsync(OrgCompId,
            Pdf(CompDay, PdfEvent(1, Row(1, 4, null, "Дана Леви"))));
        Assert.Equal(1, pdf.Added);
        var provisional = StartListPullService.ProvisionalDisciplineId(OrgCompId, 1);
        Assert.True(provisional < 0);
        Assert.Equal(provisional, (await db.CompetitionEntries.SingleAsync()).OrgDisciplineId);

        // Повторная загрузка того же листа — тот же временный номер, без дублей.
        var again = await Service(db, provider).ImportSheetPdfAsync(OrgCompId,
            Pdf(CompDay, PdfEvent(1, Row(1, 4, null, "Дана Леви"))));
        Assert.Equal((0, 1), (again.Added, again.Unchanged));

        // Удачный забор со страниц убирает временную заявку и кладёт настоящую.
        await Service(db, provider).PullAsync(OrgCompId);
        var entries = await db.CompetitionEntries.ToListAsync();
        Assert.Equal(501, Assert.Single(entries).OrgDisciplineId);
    }

    [Fact]
    public async Task Pdf_HeatTimeOnSheetDay_BecomesUtc()
    {
        await using var db = await SeedAsync(nameof(Pdf_HeatTimeOnSheetDay_BecomesUtc));
        var provider = new FakeProvider([], new());

        await Service(db, provider).ImportSheetPdfAsync(OrgCompId,
            Pdf(CompDay, PdfEvent(1, Row(2, 3, null, "Дана Леви", heatStart: "16:31"))));

        var entry = await db.CompetitionEntries.SingleAsync();
        // Февраль — зимнее время Израиля, UTC+2.
        Assert.Equal(new DateTime(2026, 2, 19, 14, 31, 0, DateTimeKind.Utc), entry.HeatStartAt);
        Assert.Equal(new DateTime(2026, 2, 19), entry.CompDate);
    }

    [Fact]
    public async Task Pdf_OtherCompetitionsDay_Refused_NothingWritten()
    {
        await using var db = await SeedAsync(nameof(Pdf_OtherCompetitionsDay_Refused_NothingWritten));
        var provider = new FakeProvider([], new());

        var report = await Service(db, provider).ImportSheetPdfAsync(OrgCompId,
            Pdf(new DateOnly(2026, 12, 9), PdfEvent(1, Row(1, 4, null, "Дана Леви"))));

        Assert.Equal(StartListPullStatus.Error, report.Status);
        Assert.Contains("другого соревнования", report.Error);
        Assert.Empty(await db.CompetitionEntries.ToListAsync());
        Assert.Equal(StartListPullStatus.Error, (await db.StartListPulls.SingleAsync()).Status);
    }

    [Fact]
    public async Task Pdf_RelaysSkipped_OnlyRelays_IsEmpty()
    {
        await using var db = await SeedAsync(nameof(Pdf_RelaysSkipped_OnlyRelays_IsEmpty));
        var provider = new FakeProvider([], new());
        var relay = PdfEvent(1, Row(1, 4, null, "Клуб А")) with { IsRelay = true };

        var report = await Service(db, provider).ImportSheetPdfAsync(OrgCompId, Pdf(CompDay, relay));

        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Contains("эстафет 1", report.Error);
    }
}
