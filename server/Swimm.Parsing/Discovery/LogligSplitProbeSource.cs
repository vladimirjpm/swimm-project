using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Parsing.Parsers.IsrOrg;

namespace Swimm.Parsing.Discovery;

/// <summary>
/// Один запрос пробы промежуточных: PDF «זמני ביניים» одной дисциплины → есть ли пловец с отрезками
/// (<see cref="LogligIndividualSplitParser"/>, тот же разбор, что у доклейки). Этап 2а, docs/plans/loglig-2a-probe-spec.md.
/// </summary>
public sealed class LogligSplitProbeSource(ICompetitionDiscoveryProvider loglig) : ILogligSplitProbeSource
{
    public async Task<LogligSplitProbeStep> ProbeDisciplineAsync(int logligId, int disciplineId, CancellationToken ct = default)
    {
        byte[] pdf;
        try
        {
            pdf = await loglig.FetchDisciplineSplitPdfAsync(logligId, disciplineId, ct);
        }
        catch (LogligSplitPdfMissingException)
        {
            return LogligSplitProbeStep.PdfMissing;
        }

        using var stream = new MemoryStream(pdf);
        var withLaps = LogligIndividualSplitParser.Parse(stream).Count(s => s.Laps.Count > 0);
        return LogligSplitProbeRules.Verdict(withLaps);
    }
}
