using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Parsing.Discovery;
using Swimm.Parsing.Parsers.IsrOrg;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Источник промежуточных для доклейки без переимпорта. Пустой PDF у ОДНОЙ дисциплины
/// (6595, loglig 11586: мужская 4X50 комплекс 58140, 07.10.2026) ронял доклейку всего
/// соревнования — 825 личных заплывов длиннее 50 м остались без промежуточных. Теперь такая
/// дисциплина пропускается и называется в отчёте; сеть по-прежнему роняет всё.
/// </summary>
public class LogligSplitSourceProviderTests
{
    private const int RelayOk = 1, RelayMissing = 2, SwimOk = 3, SwimMissing = 4;

    private static byte[] Fixture(string name) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Parsing", name));

    private static int TeamsIn(string name)
    {
        using var ms = new MemoryStream(Fixture(name));
        return LogligRelaySplitParser.Parse(ms).Count;
    }

    private static int SwimsIn(string name)
    {
        using var ms = new MemoryStream(Fixture(name));
        return LogligIndividualSplitParser.Parse(ms).Count;
    }

    private const string RelayPdf = "loglig-split-relay-11586-58158-women-free.pdf";
    private const string SwimPdf = "loglig-split-indiv-13805-73034-women-200im.pdf";

    [Fact]
    public async Task DisciplineWithoutPdf_IsSkippedAndNamed_RestIsRead()
    {
        var provider = new LogligSplitSourceProvider(new FakeLoglig(), NullLogger<LogligSplitSourceProvider>.Instance);

        var source = await provider.FetchAsync(11586);

        Assert.Equal(TeamsIn(RelayPdf), source.Teams.Count);
        Assert.Equal(SwimsIn(SwimPdf), source.Swims.Count);
        Assert.Contains($"(пропущены): {RelayMissing}, {SwimMissing}", source.Message);
    }

    [Fact]
    public async Task NetworkFailureOnRelay_StillFailsEverything()
    {
        var provider = new LogligSplitSourceProvider(
            new FakeLoglig(networkFailure: RelayMissing), NullLogger<LogligSplitSourceProvider>.Instance);

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.FetchAsync(11586));
    }

    // Ранняя остановка (решение Влада 06.12.2026): кнопка «זמני ביניים» у loglig есть везде, поэтому
    // «промежуточных нет» видно только по ответам. Первые три личные длиннее 50 м пусты — дальше
    // не спрашиваем: у соревнования без электроники запросов было по одному на заплыв.

    [Fact]
    public async Task FirstThreeIndividualEmpty_StopsAsking_RelaysToo()
    {
        var loglig = new FakeLoglig(grid:
        [
            FakeLoglig.Row(RelayOk, "freestyle", "4X50", relay: true),
            FakeLoglig.Row(10, "freestyle", "50", relay: false),
            FakeLoglig.Row(11, "freestyle", "100", relay: false),
            FakeLoglig.Row(12, "backstroke", "100", relay: false),
            FakeLoglig.Row(13, "freestyle", "200", relay: false),
            FakeLoglig.Row(14, "medley", "200", relay: false),
            FakeLoglig.Row(15, "freestyle", "400", relay: false),
        ]);
        var provider = new LogligSplitSourceProvider(loglig, NullLogger<LogligSplitSourceProvider>.Instance);

        var source = await provider.FetchAsync(15889);

        Assert.Equal([11, 12, 13], loglig.Asked);
        Assert.Empty(source.Teams);
        Assert.Empty(source.Swims);
        Assert.False(source.Incomplete);
        Assert.Contains("промежуточных нет", source.Message);
        Assert.Contains("остальные 2 личных и 1 эстафетных не запрашивались", source.Message);
    }

    [Fact]
    public async Task Championship_AsksEverything_AndSaysNotFound()
    {
        var loglig = new FakeLoglig(grid:
        [
            FakeLoglig.Row(20, "freestyle", "4X50", relay: true),
            FakeLoglig.Row(11, "freestyle", "100", relay: false),
            FakeLoglig.Row(12, "backstroke", "100", relay: false),
            FakeLoglig.Row(13, "freestyle", "200", relay: false),
            FakeLoglig.Row(14, "medley", "200", relay: false),
        ]);
        var provider = new LogligSplitSourceProvider(loglig, NullLogger<LogligSplitSourceProvider>.Instance);

        var source = await provider.FetchAsync(15889, askAll: true);

        Assert.Equal([11, 12, 13, 14, 20], loglig.Asked);
        Assert.Empty(source.Swims);
        Assert.Contains("спрошены все дисциплины (4 личных, 1 эстафетных): промежуточные не найдены", source.Message);
    }

    [Fact]
    public async Task SplitsFoundWithinFirstThree_AsksEverything()
    {
        var loglig = new FakeLoglig(grid:
        [
            FakeLoglig.Row(RelayOk, "freestyle", "4X50", relay: true),
            FakeLoglig.Row(11, "freestyle", "100", relay: false),
            FakeLoglig.Row(12, "backstroke", "100", relay: false),
            FakeLoglig.Row(SwimOk, "medley", "200", relay: false),
            FakeLoglig.Row(14, "freestyle", "400", relay: false),
        ]);
        var provider = new LogligSplitSourceProvider(loglig, NullLogger<LogligSplitSourceProvider>.Instance);

        var source = await provider.FetchAsync(13805);

        Assert.Equal([11, 12, SwimOk, 14, RelayOk], loglig.Asked);
        Assert.Equal(SwimsIn(SwimPdf), source.Swims.Count);
        Assert.Equal(TeamsIn(RelayPdf), source.Teams.Count);
    }

    // Этап 3: чтение порциями (ночные промежуточные).

    [Fact]
    public async Task Plan_IndividualOver50First_ThenRelays()
    {
        var provider = new LogligSplitSourceProvider(new FakeLoglig(), NullLogger<LogligSplitSourceProvider>.Instance);

        var plan = await provider.PlanAsync(11586);

        Assert.Equal([SwimOk, SwimMissing, RelayOk, RelayMissing], plan.Select(d => d.DisciplineId));
    }

    [Fact]
    public async Task Portion_ReadsNoMoreThanMax_PdfMissingCountsAsRead()
    {
        var loglig = new FakeLoglig();
        var provider = new LogligSplitSourceProvider(loglig, NullLogger<LogligSplitSourceProvider>.Instance);
        var plan = await provider.PlanAsync(11586);

        var portion = await provider.FetchPortionAsync(11586, plan, 2);

        Assert.Equal([SwimOk, SwimMissing], loglig.Asked);
        Assert.Equal([SwimOk, SwimMissing], portion.Read);
        Assert.Equal([SwimMissing], portion.Missing);
        Assert.Equal(SwimsIn(SwimPdf), portion.Source.Swims.Count);
        Assert.False(portion.Stopped);
    }

    [Fact]
    public async Task Portion_Refusal_ReturnsWhatWasRead_Stopped()
    {
        var loglig = new FakeLoglig(refuseAt: SwimMissing);
        var provider = new LogligSplitSourceProvider(loglig, NullLogger<LogligSplitSourceProvider>.Instance);
        var plan = await provider.PlanAsync(11586);

        var portion = await provider.FetchPortionAsync(11586, plan, 10);

        Assert.True(portion.Stopped);
        Assert.Equal([SwimOk], portion.Read);                       // 4-я не прочитана и остаётся в плане
        Assert.Equal(SwimsIn(SwimPdf), portion.Source.Swims.Count);
    }

    [Fact]
    public async Task TwoPortions_GiveTheSameAsFetch()
    {
        var provider = new LogligSplitSourceProvider(new FakeLoglig(), NullLogger<LogligSplitSourceProvider>.Instance);
        var plan = await provider.PlanAsync(11586);

        var first = await provider.FetchPortionAsync(11586, plan, 3);
        var second = await provider.FetchPortionAsync(11586, plan.Where(d => !first.Read.Contains(d.DisciplineId)).ToList(), 3);
        var full = await provider.FetchAsync(11586);

        Assert.Equal(full.Swims.Count, first.Source.Swims.Count + second.Source.Swims.Count);
        Assert.Equal(full.Teams.Count, first.Source.Teams.Count + second.Source.Teams.Count);
        Assert.Equal(4, first.Read.Count + second.Read.Count);
    }


    private sealed class FakeLoglig(int? networkFailure = null, IReadOnlyList<LogligDisciplineGridRowDto>? grid = null, int? refuseAt = null)
        : ICompetitionDiscoveryProvider
    {
        /// <summary>Дисциплины, у которых спросили PDF промежуточных, по порядку.</summary>
        public List<int> Asked { get; } = [];

        public Task<IReadOnlyList<LogligDisciplineGridRowDto>> FetchDisciplineGridAsync(
            int logligId, CancellationToken ct = default) =>
            Task.FromResult(grid ??
            [
                Row(RelayOk, "freestyle", "4X50", relay: true),
                Row(RelayMissing, "medley", "4X50", relay: true),
                Row(SwimOk, "medley", "200", relay: false),
                Row(SwimMissing, "backstroke", "100", relay: false),
            ]);

        public Task<byte[]> FetchDisciplineSplitPdfAsync(int logligId, int disciplineId, CancellationToken ct = default)
        {
            Asked.Add(disciplineId);
            if (disciplineId == networkFailure) throw new HttpRequestException("сеть отвалилась");
            if (disciplineId == refuseAt) throw new HttpRequestException("429", null, System.Net.HttpStatusCode.TooManyRequests);
            return disciplineId switch
            {
                RelayOk => Task.FromResult(Fixture(RelayPdf)),
                SwimOk => Task.FromResult(Fixture(SwimPdf)),
                _ => throw new LogligSplitPdfMissingException(logligId, disciplineId),
            };
        }

        public static LogligDisciplineGridRowDto Row(int id, string style, string distance, bool relay) =>
            new(id, id, $"{distance} {style}", "מאסטרס נ 21-99", style, distance, "female", "21-99",
                relay, null, new DateTime(2025, 1, 3, 10, 0, 0), 0, 0);

        public Task<IReadOnlyList<DiscoveredListItem>> FetchListAsync(bool finished, int? year = null, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<DiscoveredDetails> FetchDetailsAsync(int orgCompId, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<byte[]> FetchResultsPdfAsync(int logligId, string culture = "he-IL", CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<int>> FetchEventIdsAsync(int logligId, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<LogligEventResultsDto> FetchEventResultsAsync(int eventId, CancellationToken ct = default)
            => throw new NotSupportedException();
        public Task<LogligStartListDto> FetchStartListAsync(int disciplineId, CancellationToken ct = default)
            => throw new NotSupportedException();
    }
}
