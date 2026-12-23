using Swimm.Application.Constants;
using Swimm.Application.Dtos;

namespace Swimm.Application.Inbox;

/// <summary>
/// Разовые образцы PDF в списке заданий (Влад, 22.12.2026): файлы, по которым решаем, как разбирать многодневки
/// (docs/plans/multiday-auto-import-plan.md §6). Имя с «_» — сайт такой файл не разбирает и в журнал не берёт,
/// поэтому образец ничего не занесёт. Задание уходит, когда файл лежит в папке соревнования.
/// Образцы больше не нужны — убрать строки из <see cref="All"/>. Чистые функции, без I/O.
/// </summary>
public static class InboxSampleRules
{
    /// <param name="FromLocal">С какого времени просить, по Израилю.</param>
    public sealed record Sample(int OrgCompId, string Key, string Filename, string What, DateTime FromLocal, Func<int, string> Url);

    public const int ChecksPerDay = 2;

    /// <summary>После вечерних финалов 23.12: раньше не увидеть, разделены ли в PDF отборы и финалы.</summary>
    private static readonly DateTime AfterFinals = new(2026, 12, 23, 21, 30, 0);

    public static readonly IReadOnlyList<Sample> All =
    [
        new(16923, "SAMPLE_BYHEAT", "_sample-byheat.pdf",
            "Образец: результаты по заплывам (PDF) — скачать после вечерних финалов",
            AfterFinals, id => LogligUrls.ResultsPdf(id, byHeat: true)),
    ];

    /// <summary>
    /// Образец, если путь — его файл в папке соревнования (<c>ISR/…comp16923…/_sample-byheat.pdf</c>); иначе null.
    /// </summary>
    public static Sample? Of(string? path)
    {
        var slash = path?.LastIndexOf('/') ?? -1;
        if (slash < 0) return null;
        var name = path![(slash + 1)..];
        // Имена с «_» InboxPathRules.Parse пропускает — папку узнаём по тому же пути с обычным именем.
        if (InboxPathRules.Parse(path[..(slash + 1)] + "sample.pdf") is not { OrgCompId: int compId }) return null;
        return All.FirstOrDefault(s => s.OrgCompId == compId
            && string.Equals(s.Filename, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Образцы, которые пора скачать. Папка не прочитана — не просим: не узнать, что уже лежит.</summary>
    public static IEnumerable<(Sample Sample, InboxCheckDto Check)> Due(InboxStatusFacts f, DateOnly today, DateTime nowUtc)
    {
        if (f.Cancelled || f.LogligId is null || f.SamplesInFolder is not { } have) yield break;
        var local = IsraelTime.ToLocal(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc));
        foreach (var s in All)
        {
            if (s.OrgCompId != f.OrgCompId || local < s.FromLocal || have.Contains(s.Key)) continue;
            var check = InboxAttemptRules.Build(
                ChecksPerDay, f.SampleAttempts.GetValueOrDefault(s.Key), today, f.Sweep.QuietToLocalHour);
            if (InboxAttemptRules.Due(check, nowUtc)) yield return (s, check);
        }
    }
}
