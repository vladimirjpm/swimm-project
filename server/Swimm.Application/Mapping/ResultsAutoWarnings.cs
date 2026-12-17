using System.Text.RegularExpressions;

namespace Swimm.Application.Mapping;

/// <summary>
/// Тревога прогона results-auto для /Admin/Jobs (<see cref="JobRunWarnings"/>, решение Влада 17.12.2026): прогон прошёл,
/// но хоть одна строка «Входящих» упала — «сбой разбора» (сеть, 429, :2053 закрыт) или «импорт не удался», — либо у
/// пробы промежуточных сбой (<see cref="LogligSplitProbeRules.IsWarningTail"/>). Ждёт тебя / ещё идёт / протокола нет —
/// не сбой. Признак — по итогу (<see cref="JobRunSummaries.ResultsAuto"/>: «… #16914: сбой разбора — …»).
/// </summary>
public static class ResultsAutoWarnings
{
    private static readonly Regex FailedRowRx = new(
        $@"#\d+: (?:{Regex.Escape(ResultsAutoVerdicts.Label(ResultsAutoVerdicts.Failed))}|{Regex.Escape(ResultsAutoVerdicts.Label(ResultsAutoVerdicts.ImportFailed))})",
        RegexOptions.CultureInvariant);

    public static bool IsWarningSummary(string? summary) =>
        summary is not null && (FailedRowRx.IsMatch(summary) || LogligSplitProbeRules.IsWarningTail(summary));
}
