using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// «Just SL» (решение Влада 09.12.2026): посев изменился — заявки из самого общего листа, страницы
/// заплывов не спрашиваются; тот же путь, что ручная загрузка PDF.
/// </summary>
public partial class StartListPullServiceTests
{
    private static readonly StartListPullOptions SheetOnlyFar = new(StopEarlyIfNoSeed: true, SheetFirst: true, SheetOnly: true);

    private sealed class FakeSheetParser(LogligStartListPdfDto result) : IStartListPdfParser
    {
        public int Calls { get; private set; }
        public LogligStartListPdfDto Parse(byte[] pdf) { Calls++; return result; }
    }

    private static Func<DateOnly, LogligStartListSheetDto> SheetWithPdf(string fingerprint) =>
        day => new LogligStartListSheetDto(day, false, fingerprint, [0x25, 0x50, 0x44, 0x46]);

    private static StartListPullService SheetService(SwimmDbContext db, ICompetitionDiscoveryProvider provider, IStartListPdfParser parser) =>
        new(db, provider, new FakeRegulations(), NullLogger<StartListPullService>.Instance, parser);

    [Fact]
    public async Task Pull_SheetOnly_Changed_TakesEntriesFromSheet_AsksNoEvents()
    {
        await using var db = await SeedAsync(nameof(Pull_SheetOnly_Changed_TakesEntriesFromSheet_AsksNoEvents));
        var provider = new FakeProvider(SixEvents(), Lists(2, 3)) { Sheet = SheetWithPdf("B") };
        var parser = new FakeSheetParser(Pdf(CompDay,
            PdfEvent(2, Row(1, 4, null, "Дана Леви"), Row(1, 5, null, "Мая Коэн")),
            PdfEvent(3, Row(1, 3, null, "Ноа Перец"))));

        var report = await SheetService(db, provider, parser).PullAsync(OrgCompId, SheetOnlyFar, default);

        Assert.Empty(provider.StartListCalls);
        Assert.Equal(1, parser.Calls);
        Assert.Equal(StartListPullStatus.Ok, report.Status);
        Assert.Equal(StartListSheetOutcome.Changed, report.Sheet);
        Assert.Equal((3, 3, 0), (report.Entries, report.Added, report.EventsFetched));
        Assert.Contains("Just SL", report.Error);
        Assert.All(await db.CompetitionEntries.ToListAsync(), e => Assert.True(e.OrgDisciplineId < 0));
        Assert.Equal(HashOf("B"), (await db.StartListPulls.OrderByDescending(p => p.Id).FirstAsync()).SourceHash);
    }

    [Fact]
    public async Task Pull_SheetOnly_Unchanged_StillSkips()
    {
        await using var db = await SeedAsync(nameof(Pull_SheetOnly_Unchanged_StillSkips), d =>
            d.StartListPulls.Add(new StartListPull
            {
                OrgCompId = OrgCompId, PulledAt = DateTime.UtcNow.AddHours(-6), Status = StartListPullStatus.Ok,
                Events = 6, Entries = 3, SourceHash = HashOf("A")
            }));
        var provider = new FakeProvider(SixEvents(), Lists(2)) { Sheet = SheetWithPdf("A") };
        var parser = new FakeSheetParser(Pdf(CompDay));

        var report = await SheetService(db, provider, parser).PullAsync(OrgCompId, SheetOnlyFar, default);

        Assert.Equal(0, parser.Calls);
        Assert.Empty(provider.StartListCalls);
        Assert.Equal(StartListSheetOutcome.Unchanged, report.Sheet);
    }

    [Fact]
    public async Task Pull_SheetOnly_RelaysOnly_EmptyWithNote()
    {
        await using var db = await SeedAsync(nameof(Pull_SheetOnly_RelaysOnly_EmptyWithNote));
        var provider = new FakeProvider(SixEvents(), Lists(1)) { Sheet = SheetWithPdf("B") };
        var relay = PdfEvent(1, Row(1, 4, null, "Клуб А")) with { IsRelay = true };
        var parser = new FakeSheetParser(Pdf(CompDay, relay));

        var report = await SheetService(db, provider, parser).PullAsync(OrgCompId, SheetOnlyFar, default);

        Assert.Empty(provider.StartListCalls);
        Assert.Equal(StartListPullStatus.Empty, report.Status);
        Assert.Contains("эстафет 1", report.Error);
    }

    /// <summary>Режим Full SL (SheetOnly = false) — по-прежнему обход заплывов, лист не разбирается.</summary>
    [Fact]
    public async Task Pull_FullSl_Changed_WalksEvents_ParserUnused()
    {
        await using var db = await SeedAsync(nameof(Pull_FullSl_Changed_WalksEvents_ParserUnused));
        var provider = new FakeProvider(SixEvents(), Lists(2)) { Sheet = SheetWithPdf("B") };
        var parser = new FakeSheetParser(Pdf(CompDay));

        await SheetService(db, provider, parser).PullAsync(OrgCompId, SheetFirstFar, default);

        Assert.Equal(6, provider.StartListCalls.Count);
        Assert.Equal(0, parser.Calls);
    }

    [Theory]
    [InlineData(null, "full", "Full SL")]
    [InlineData("sheet", "sheet", "Just SL")]
    [InlineData(" SHEET ", "sheet", "Just SL")]
    [InlineData("что-то", "full", "Full SL")]
    public void StartListModes_ParseAndSwitch(string? stored, string mode, string label)
    {
        var sw = StartListModes.Switch(stored);
        Assert.Equal((mode, label, stored is null), (sw.Value, sw.Label, sw.IsDefault));
        Assert.Equal(["sheet", "full"], sw.Options.Select(o => o.Value));
    }

    [Theory]
    [InlineData(null, "full", "Full")]
    [InlineData("protocol", "protocol", "Just PDF")]
    [InlineData("всё", "full", "Full")]
    public void ResultsAutoScopes_ParseAndSwitch(string? stored, string scope, string label)
    {
        var sw = ResultsAutoScopes.Switch(stored);
        Assert.Equal((scope, label), (sw.Value, sw.Label));
        Assert.Equal(["protocol", "full"], sw.Options.Select(o => o.Value));
    }
}
