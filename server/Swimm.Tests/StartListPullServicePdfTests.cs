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

    private static LogligStartListPdfDto PdfNamed(string name, DateOnly? day, params LogligStartListPdfEventDto[] events) =>
        new(day, name, events);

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
    public async Task Pdf_AllDaysSheet_EachEventGetsItsOwnDay_TypoDayTakesPreviousEvent()
    {
        // Общий лист многодневки («הכל», 18.12.2026): день события — из файла. Опечатка loglig (март вместо февраля,
        // как у трёх событий 16718) и событие без дня — день предыдущего события.
        await using var db = await SeedAsync(nameof(Pdf_AllDaysSheet_EachEventGetsItsOwnDay_TypoDayTakesPreviousEvent));
        var provider = new FakeProvider([], new());
        LogligStartListPdfEventDto Ev(int number, string name, DateOnly? day) =>
            PdfEvent(number, Row(1, 4, null, name)) with { Day = day };

        var report = await Service(db, provider).ImportSheetPdfAsync(OrgCompId, Pdf(CompDay,
            Ev(1, "Дана Леви", CompDay),
            Ev(2, "Мая Коэн", new DateOnly(2026, 3, 19)),
            Ev(3, "Ноа Бар", CompDay.AddDays(1)),
            Ev(4, "Шира Гил", null)));

        Assert.Equal(StartListPullStatus.Ok, report.Status);
        var days = (await db.CompetitionEntries.ToListAsync())
            .ToDictionary(e => -e.OrgDisciplineId % 1000, e => DateOnly.FromDateTime(e.CompDate));
        Assert.Equal(CompDay, days[1]);
        Assert.Equal(CompDay, days[2]);
        Assert.Equal(CompDay.AddDays(1), days[3]);
        Assert.Equal(CompDay.AddDays(1), days[4]);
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

    /// <summary>Пятидневка 19–23.02: общий лист несёт день у каждого события.</summary>
    private static async Task<Swimm.Infrastructure.Data.SwimmDbContext> SeedFiveDaysAsync(string name)
    {
        var db = await SeedAsync(name);
        db.DiscoveredCompetitions.Single().DateEnd = new DateTime(2026, 2, 23);
        await db.SaveChangesAsync();
        return db;
    }

    private static LogligStartListPdfEventDto RoundEvent(int number, DateOnly day, string round, string? heatStart, string name) =>
        PdfEvent(number, Row(1, 4, null, name, heatStart: heatStart) with { Round = round }) with { Day = day };

    [Fact]
    public async Task Pdf_FinalWithoutHeatTime_KeepsItsPrintedDay()
    {
        // И-87 (16923): до посева у финала нет часов. День у события напечатан — заявка не должна
        // падать на первый день соревнования (финалы 24.12 лежали под 22.12, сшивка теряла результаты).
        await using var db = await SeedFiveDaysAsync(nameof(Pdf_FinalWithoutHeatTime_KeepsItsPrintedDay));

        await Service(db, new FakeProvider([], new())).ImportSheetPdfAsync(OrgCompId, Pdf(CompDay,
            RoundEvent(57, CompDay.AddDays(2), "prelim", "09:00", "Дана Леви"),
            RoundEvent(814, CompDay.AddDays(2), "final", null, "Дана Леви")));

        var final = (await db.CompetitionEntries.ToListAsync()).Single(e => e.OrgEventNumber == 814);
        Assert.Equal(new DateTime(2026, 2, 21), final.CompDate);
        Assert.Null(final.HeatStartAt);   // часов не назначили — время не выдумываем
    }

    [Fact]
    public async Task Pdf_FinalPrintedBeforeItsPrelims_MovesToPrelimDay()
    {
        // И-87: loglig напечатал финалы 50 вольным (№823/824) под 24.12, а предварительные — 25.12.
        // Финал раньше предварительных не плывут: день — как у предварительных, часы свои.
        await using var db = await SeedFiveDaysAsync(nameof(Pdf_FinalPrintedBeforeItsPrelims_MovesToPrelimDay));

        await Service(db, new FakeProvider([], new())).ImportSheetPdfAsync(OrgCompId, Pdf(CompDay,
            RoundEvent(823, CompDay.AddDays(2), "final", "19:24", "Дана Леви"),
            RoundEvent(824, CompDay.AddDays(2), "final", null, "Мая Коэн"),
            RoundEvent(79, CompDay.AddDays(4), "timed-final", "08:30", "Ноа Бар"),
            RoundEvent(86, CompDay.AddDays(3), "prelim", "09:48", "Дана Леви")));

        var entries = (await db.CompetitionEntries.ToListAsync()).ToDictionary(e => e.OrgEventNumber!.Value);
        // День — последнего предварительного (22.02), а не «גמר ישיר» младших (23.02).
        Assert.Equal(new DateTime(2026, 2, 22), entries[823].CompDate);
        Assert.Equal(new DateTime(2026, 2, 22, 17, 24, 0, DateTimeKind.Utc), entries[823].HeatStartAt);
        Assert.Equal(new DateTime(2026, 2, 22), entries[824].CompDate);
        Assert.Equal(new DateTime(2026, 2, 22), entries[86].CompDate);
    }

    [Fact]
    public async Task Pdf_FinalAfterItsPrelims_StaysOnItsDay()
    {
        // Финал на следующий день после предварительных бывает — такой день не трогаем.
        await using var db = await SeedFiveDaysAsync(nameof(Pdf_FinalAfterItsPrelims_StaysOnItsDay));

        await Service(db, new FakeProvider([], new())).ImportSheetPdfAsync(OrgCompId, Pdf(CompDay,
            RoundEvent(86, CompDay, "prelim", "09:48", "Дана Леви"),
            RoundEvent(823, CompDay.AddDays(1), "final", "19:24", "Дана Леви")));

        var final = (await db.CompetitionEntries.ToListAsync()).Single(e => e.OrgEventNumber == 823);
        Assert.Equal(new DateTime(2026, 2, 20), final.CompDate);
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
            PdfNamed("Кубок Хануки", new DateOnly(2026, 12, 9), PdfEvent(1, Row(1, 4, null, "Дана Леви"))));

        Assert.Equal(StartListPullStatus.Error, report.Status);
        Assert.Contains("другого соревнования", report.Error);
        Assert.Contains("Кубок Хануки", report.Error);   // название из файла — чтобы было видно, чей он
        Assert.Empty(await db.CompetitionEntries.ToListAsync());
        Assert.Equal(StartListPullStatus.Error, (await db.StartListPulls.SingleAsync()).Status);
    }

    [Fact]
    public async Task Pdf_LogligMisdatedDay_SameName_SingleDay_UsesFederationDay()
    {
        // compID 16929 (09.12.2026): федерация и название — 10.12, а программа у loglig — на 09.12.
        await using var db = await SeedAsync(nameof(Pdf_LogligMisdatedDay_SameName_SingleDay_UsesFederationDay));
        var provider = new FakeProvider([], new());

        var report = await Service(db, provider).ImportSheetPdfAsync(OrgCompId,
            PdfNamed("Чемпионат - 19/02/2026", CompDay.AddDays(-1), PdfEvent(1, Row(1, 4, null, "Дана Леви", heatStart: "09:45"))));

        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Contains("дата федерации 19.02.2026", report.Error);
        var entry = await db.CompetitionEntries.SingleAsync();
        Assert.Equal(new DateTime(2026, 2, 19), entry.CompDate);
        Assert.Equal(new DateTime(2026, 2, 19, 7, 45, 0, DateTimeKind.Utc), entry.HeatStartAt);
    }

    [Theory]
    [InlineData("גביע קרן טנדלר - 10/12/2026", "גביע קרן טנדלר - 10/12/2026", true)]
    [InlineData("גביע קרן טנדלר", "גביע קרן טנדלר - 10/12/2026", true)]
    [InlineData("גביע חנוכה רמת השרון", "גביע קרן טנדלר - 10/12/2026", false)]
    [InlineData("", "גביע קרן טנדלר - 10/12/2026", false)]
    public void SameCompetitionName_IgnoresDatesAndPunctuation(string sheet, string federation, bool same) =>
        Assert.Equal(same, StartListPullService.SameCompetitionName(sheet, federation));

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
