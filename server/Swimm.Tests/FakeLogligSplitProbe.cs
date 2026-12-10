using Swimm.Application.Abstractions;

namespace Swimm.Tests;

/// <summary>Заглушка пробы промежуточных для тестов, где она не предмет проверки (прогноз).</summary>
internal sealed class FakeLogligSplitProbe(int pending = 0) : ILogligSplitProbeService
{
    public Task<LogligSplitProbeReport> ProbePendingAsync(int maxRequests, CancellationToken ct = default) =>
        Task.FromResult(LogligSplitProbeReport.Empty);

    public Task<LogligSplitProbeResult> ProbeAsync(int orgCompId, CancellationToken ct = default) =>
        Task.FromResult(new LogligSplitProbeResult(orgCompId, null, 0, ""));

    public Task<IReadOnlyList<int>> ListPendingAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<int>>(Enumerable.Range(1, pending).ToList());

    public Task<int> PendingCountAsync(DateTime nowUtc, CancellationToken ct = default) => Task.FromResult(pending);
}
