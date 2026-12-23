using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using static Swimm.Application.Inbox.InboxDownloadRules;

namespace Swimm.Application.Inbox;

/// <summary>
/// Результаты и промежуточные многодневного соревнования — каждый вечер (Влад, 23.12.2026;
/// docs/plans/multiday-auto-import-plan.md, М6). PDF loglig один на всё соревнование и растёт день за днём,
/// поэтому «файл уже лежит в папке» здесь ничего не значит: важно, положен ли он после последнего вечера.
/// Просим с <see cref="EveningFrom"/> по Израилю, пока в папке не появится файл свежее этого часа или день не
/// окажется в базе. Сайт эти файлы сам не заносит. Чистые функции, без I/O.
/// </summary>
public static class InboxDailyRules
{
    /// <summary>После вечерних финалов: раньше PDF ещё неполный.</summary>
    public static readonly TimeOnly EveningFrom = new(21, 30);

    public static bool IsMultiDay(InboxStatusFacts f) => f.End > f.Start;

    /// <summary>В базе есть результаты, но не за все дни диапазона сайта, и это не принято «как есть».</summary>
    public static bool DaysMissing(DateOnly start, DateOnly end, IReadOnlySet<DateOnly> pulledDays, bool accepted)
    {
        if (accepted || end <= start || pulledDays.Count == 0) return false;
        return Days(start, end).Any(d => !pulledDays.Contains(d));
    }

    /// <summary>Последний день соревнования, вечер которого уже прошёл; null — первый вечер ещё впереди.</summary>
    public static DateOnly? LastEvening(InboxStatusFacts f, DateTime nowUtc)
    {
        var local = IsraelTime.ToLocal(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc));
        var day = DateOnly.FromDateTime(local);
        if (TimeOnly.FromDateTime(local) < EveningFrom) day = day.AddDays(-1);
        if (day > f.End) day = f.End;
        return day < f.Start ? null : day;
    }

    /// <summary>Статус общего PDF результатов. Папка не прочитана — решаем только по базе.</summary>
    public static string ResultsStatus(InboxStatusFacts f, DateTime nowUtc) =>
        Status(f, f.PulledDays, f.ResultsFileAt, nowUtc);

    /// <summary>
    /// Статус общего PDF с промежуточными. Папка не прочитана — ждём: в базе не видно, приносили ли файл,
    /// в котором промежуточных нет.
    /// </summary>
    public static string SplitsStatus(InboxStatusFacts f, DateTime nowUtc) =>
        f.FolderFiles is null ? Statuses.Waiting : Status(f, f.SplitsDays, f.SplitsFileAt, nowUtc);

    private static string Status(InboxStatusFacts f, IReadOnlySet<DateOnly> done, DateTime? fileAt, DateTime nowUtc)
    {
        if (LastEvening(f, nowUtc) is not { } day) return Statuses.Waiting;
        // Все прошедшие дни в базе: файл не нужен, следующий — после ближайшего вечера.
        if (Days(f.Start, day).All(done.Contains)) return day < f.End ? Statuses.Waiting : Statuses.Downloaded;
        if (fileAt is not { } at) return Statuses.ToDownload;
        return IsraelTime.ToLocal(DateTime.SpecifyKind(at, DateTimeKind.Utc)) >= day.ToDateTime(EveningFrom)
            ? Statuses.Downloaded
            : Statuses.Redownload;
    }

    private static IEnumerable<DateOnly> Days(DateOnly from, DateOnly to)
    {
        for (var d = from; d <= to; d = d.AddDays(1)) yield return d;
    }
}
