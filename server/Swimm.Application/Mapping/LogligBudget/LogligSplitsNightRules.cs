using System.Globalization;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>Что видно о соревновании (compID) из базы — вход <see cref="LogligSplitsNightRules.Wanted"/>.</summary>
/// <param name="HasSplits">Ответ пробы <c>LogligHasSplits</c>: true / false / null (не проверяли).</param>
/// <param name="HasLogligId">loglig-id известен.</param>
/// <param name="MissingSplits">Есть личные результаты длиннее 50 м или эстафеты без отрезков.</param>
/// <param name="LastImportAt">Последний импорт дня (UTC); null — импорта нет.</param>
public sealed record LogligSplitsNightFacts(bool? HasSplits, bool HasLogligId, bool MissingSplits, DateTime? LastImportAt);

/// <summary>
/// Правила ночных промежуточных (этап 3, docs/plans/loglig-3-level3-spec.md §4–5): кто попадает в очередь, в каком порядке
/// читать дисциплины, когда «отрезков нет вовсе». Чистые.
/// </summary>
public static class LogligSplitsNightRules
{
    /// <summary>В очередь идут соревнования с последним импортом не старше стольких дней (решение 3-2); старое — кнопкой / CLI.</summary>
    public const int LookbackDays = 30;

    /// <summary>Оценка дисциплин элемента без плана — для прогноза: обычный старт / чемпионат.</summary>
    public const int UnplannedEstimate = 25;
    public const int UnplannedChampionshipEstimate = 90;

    public const string Trigger = "night";

    /// <summary>Соревнование ждёт ночных промежуточных: все условия §4 разом.</summary>
    public static bool Wanted(LogligSplitsNightFacts f, DateTime nowUtc) =>
        f.HasSplits == true
        && f.HasLogligId
        && f.MissingSplits
        && f.LastImportAt is { } at && at >= nowUtc.AddDays(-LookbackDays);

    /// <summary>Дисциплины в порядке чтения: личные длиннее 50 м (порядок программы), затем эстафеты.</summary>
    public static IReadOnlyList<SplitSourceDiscipline> Plan(IReadOnlyList<LogligDisciplineGridRowDto> grid)
    {
        var individual = grid
            .Where(r => !r.IsRelay && int.TryParse(r.Distance, NumberStyles.None, CultureInfo.InvariantCulture, out var d) && d > 50);
        return individual.Concat(grid.Where(r => r.IsRelay)).Select(SplitSourceDiscipline.From).ToList();
    }

    /// <summary>Что осталось читать: дисциплины плана, которых нет среди прочитанных (порядок плана).</summary>
    public static IReadOnlyList<SplitSourceDiscipline> Remaining(
        IReadOnlyList<SplitSourceDiscipline> plan, IReadOnlyCollection<int>? left) =>
        left is null ? plan : plan.Where(d => left.Contains(d.DisciplineId)).ToList();

    /// <summary>Сколько осталось номеров после порции.</summary>
    public static IReadOnlyList<int> After(IEnumerable<int> remaining, IReadOnlyCollection<int> read) =>
        remaining.Where(id => !read.Contains(id)).ToList();

    /// <summary>
    /// Все дисциплины прочитаны, а отрезков в базе у соревнования нет ни одной — на loglig их нет (ответ пробы → «нет»).
    /// Ночь, на которой все дисциплины оказались «без PDF», ответа не меняет: PDF мог ещё не появиться.
    /// </summary>
    public static bool NothingFound(bool finished, bool anySplitsStored, int plannedTotal, int missingThisNight, int readThisNight) =>
        finished && !anySplitsStored && plannedTotal > 0 && !(readThisNight > 0 && missingThisNight == readThisNight);

    /// <summary>Строка итога элемента: «compID 1505 — 38 из 92, осталось 54».</summary>
    public static string Line(int orgCompId, int done, int total, int left) =>
        $"compID {orgCompId} — {done} из {total}, осталось {left}";

    /// <summary>Подпись шага 9 /Admin/Competitions, пока элемент в очереди: «промежуточные: в очереди ночи, 38 из 92».</summary>
    public static string Caption(int done, int total) =>
        total > 0 ? $"промежуточные: в очереди ночи, {done} из {total}" : "промежуточные: в очереди ночи";
}
