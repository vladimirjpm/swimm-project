using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Validation;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Сохранённый разбор регламента (IRegulationStore, 09.12.2026): «Из PDF» пишет его по compID, пачка и
/// results-auto берут его без loglig.com:2053, проверка results-auto у строки сбрасывается.
/// </summary>
public class RegulationStoreTests
{
    private static SwimmDbContext Db(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name).Options);

    private static readonly RegulationAnalysisDto Analysis =
        new(HasMedals: true, HasClubStanding: false, IsChampionship: false, [], PoolType: "25m");

    private sealed class Analyzer(RegulationAnalysisDto result) : IRegulationAnalyzer
    {
        public RegulationAnalysisDto Analyze(Stream pdfStream, string fileName) => result;
    }

    private sealed class Fetch : IRegulationFetchService
    {
        public int Calls;
        public Task<RegulationFetchDto> FetchAsync(int logligId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new RegulationFetchDto(false, null, null, "регламент не проверен", Skipped: true));
        }
    }

    [Fact]
    public async Task UploadPdf_Stored_UsedWithoutLoglig_ResultsAutoRecheckReset()
    {
        await using var db = Db(nameof(UploadPdf_Stored_UsedWithoutLoglig_ResultsAutoRecheckReset));
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition
            { Id = 5, OrgCompId = 16915, Name = "ליגה", AutoPullCheckedAt = DateTime.UtcNow, AutoPullVerdict = "blocked" });
        await db.SaveChangesAsync();
        var fetch = new Fetch();
        var store = new RegulationStore(db, fetch, new Analyzer(Analysis));

        var saved = await store.UploadAsync(16915, [1, 2, 3], "takanon.pdf");

        Assert.True(saved.Found);
        Assert.Equal(RegulationSources.Pdf, saved.Source);
        var info = await db.CompetitionMeetInfos.AsNoTracking().SingleAsync();
        Assert.Equal(("takanon.pdf", false), (info.RegulationFileName, info.IsChampionship));
        Assert.NotNull(info.RegulationCheckedAt);
        Assert.Null((await db.DiscoveredCompetitions.AsNoTracking().SingleAsync()).AutoPullCheckedAt);

        var again = await store.GetOrFetchAsync(16915, logligId: 777);
        Assert.Equal(0, fetch.Calls);
        Assert.Equal(("25m", true), (again!.Analysis!.PoolType, again.Analysis.HasMedals));
        Assert.Contains("из PDF «takanon.pdf»", RegulationSources.Caption(again.Analysis, again.Source, "takanon.pdf", again.CheckedAt));
    }

    [Fact]
    public async Task UnreadablePdf_NotStored()
    {
        await using var db = Db(nameof(UnreadablePdf_NotStored));
        var store = new RegulationStore(db, new Fetch(), new Analyzer(Analysis with { Error = "не PDF" }));

        var r = await store.UploadAsync(1, [0], "x.pdf");

        Assert.False(r.Found);
        Assert.Empty(db.CompetitionMeetInfos);
        Assert.Null(await store.GetOrFetchAsync(1, logligId: null));
    }

    [Fact]
    public async Task Port2053Off_NothingStored_FetchNotSaved()
    {
        await using var db = Db(nameof(Port2053Off_NothingStored_FetchNotSaved));
        var fetch = new Fetch();
        var r = await new RegulationStore(db, fetch, new Analyzer(Analysis)).GetOrFetchAsync(1, logligId: 9);

        Assert.True(r!.Skipped);
        Assert.Equal(1, fetch.Calls);
        Assert.Empty(db.CompetitionMeetInfos);
    }
}
