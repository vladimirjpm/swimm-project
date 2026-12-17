using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Тревога прогона (решение Влада 17.12.2026): прогон прошёл без сбоя, но принёс плохую весть — метка на
/// /Admin/Jobs жёлтая (<see cref="JobRunOutcomes.Warning"/>), а не зелёная. Признак берётся из итога
/// (<c>Sys_JobRunLog.Summary</c>), поэтому работает и на старых строках, без колонки и миграции. Какие итоги
/// тревожные, решает правило самой службы — рядом с кодом, который этот итог пишет.
/// </summary>
public static class JobRunWarnings
{
    /// <summary>Успешный прогон с тревожным итогом.</summary>
    public static bool Is(JobRunLogRow r) => r.Success && r.Name switch
    {
        JobNames.Loglig2053Probe => Loglig2053ProbeRules.IsWarningSummary(r.Summary),
        JobNames.ResultsAuto => ResultsAutoWarnings.IsWarningSummary(r.Summary),
        _ => false,
    };

    /// <summary>Исход прогона для меток: ошибка, тревога или успех.</summary>
    public static string Outcome(JobRunLogRow r) =>
        !r.Success ? JobRunOutcomes.Failed : Is(r) ? JobRunOutcomes.Warning : JobRunOutcomes.Success;
}
