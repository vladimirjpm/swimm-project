using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>Коды строки состояния «ждём национальные рекорды» (уходят в JSON дашборда).</summary>
public static class RecordsWaitingStates
{
    /// <summary>Ожидающих нет — строка не показывается.</summary>
    public const string Ok = "ok";

    /// <summary>Ждём: источник ещё не обновил ни одной ожидающей строки.</summary>
    public const string Waiting = "waiting";

    /// <summary>Источник обновил хотя бы одну — можно брать.</summary>
    public const string Ready = "ready";

    /// <summary>Ожидающие есть, но проба ещё ни разу не шла.</summary>
    public const string Unknown = "unknown";

    /// <summary>Ожидающие есть, последняя проба упала.</summary>
    public const string Failed = "failed";
}

/// <summary>
/// Строка состояния на дашборде (просьба Влада 11.12.2026): «мировые обновлены, национальные
/// отстают — ждём источник» или «национальные обновились — можно брать».
///
/// Ожидающие берутся ЖИВЫЕ (<see cref="CountryRecordBehindOwnWorld"/>), итог пробы — последний
/// сохранённый. Поэтому после Apply строка гаснет сразу, не дожидаясь следующей пробы.
/// Время пробы в текст не входит: его дописывает страница («проверено 3 ч назад»).
/// </summary>
public static class RecordsWaitingStatus
{
    /// <summary>Куда вести, когда можно брать: там кнопка «Прогнать только ожидающие» и Apply.</summary>
    public const string ReadyLink = "/Admin/Import?diff=records";

    /// <summary>Сколько упавших стран перечислить в тексте.</summary>
    private const int ListedCodes = 10;

    public static RecordsWaitingStatusDto Evaluate(
        IEnumerable<CountryRecordBehindWorldDto> behindWorld, RecordsWaitingProbeResult? probe)
    {
        var waiting = RecordsWaitingProbeRule.Waiting(behindWorld);
        var n = waiting.Count;
        var m = waiting.Select(w => w.Country.ToUpperInvariant()).Distinct().Count();

        if (n == 0)
            return new(RecordsWaitingStates.Ok, null, 0, 0, 0, probe?.CheckedAt, null);

        var head = $"Ждём национальные: {Records(n)} у {Countries(m)}";

        if (probe is null)
            return new(RecordsWaitingStates.Unknown,
                $"{head} — источник ещё не проверяли (проба идёт хвостом records-check)", n, m, 0, null, null);

        var k = waiting.Count(w => probe.Updated.Any(u => RecordsWaitingProbeRule.StillFaster(u, w)));
        if (k > 0)
            return new(RecordsWaitingStates.Ready,
                $"Национальные обновились: {k} из {n} — можно брать", n, m, k, probe.CheckedAt, ReadyLink);

        if (probe.Error is { } error)
            return new(RecordsWaitingStates.Failed,
                $"{head} — проверить источник не удалось: {error}", n, m, 0, probe.CheckedAt, null);

        return new(RecordsWaitingStates.Waiting,
            $"{head} — источник ещё не обновил{FailedTail(probe)}", n, m, 0, probe.CheckedAt, null);
    }

    /// <summary>
    /// Хвост итога прогона records-check в /Admin/Jobs: «ожидающие: источник обновил 2 из 23».
    /// null — проба не понадобилась (ожидающих нет или выключена).
    /// </summary>
    public static string? ProbeSummary(RecordsWaitingProbeOutcome outcome)
    {
        if (outcome.Skipped is { } skipped) return $"ожидающие: проба пропущена — {skipped}";
        if (outcome.Result is not { } r) return null;
        if (r.Error is { } error) return $"ожидающие: проба упала — {error}";
        return $"ожидающие: источник обновил {r.Updated.Count} из {r.Waiting}{FailedTail(r)}";
    }

    private static string FailedTail(RecordsWaitingProbeResult probe) =>
        probe.FailedCountries.Count == 0
            ? ""
            : ", не скачались: " + string.Join(", ", probe.FailedCountries.Take(ListedCodes))
              + (probe.FailedCountries.Count > ListedCodes ? "…" : "");

    private static string Records(int n) => $"{n} {MissingDayTexts.Plural(n, "рекорд", "рекорда", "рекордов")}";

    private static string Countries(int m) => $"{m} {MissingDayTexts.Plural(m, "страны", "стран", "стран")}";
}
