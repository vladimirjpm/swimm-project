using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Старты заплывов занятия (потоки занятия, этап 4; docs/plans/trainings-coach-flow-plan.md, §5.5) —
/// без БД. Сетка «заплыв × дорожка» — это рассадка, а плывут по ней несколько стартов подряд
/// (01.12.2026: 100, 100, 50, 50). Старты — строки сетов потока «заплывы», которые тренер отметил
/// галочкой «Timed» (<see cref="WorkoutSetDto.Timed"/>): строка «2 × 50» — два старта, повтор сета
/// повторяет его старты. Строки без дистанции (отдых, пояснение) стартов не дают.
///
/// Место старта во временах тренировки (<c>Sys_TrainingResults.SetNo/OrderNo</c>) — как при ручной
/// заливке 01.12: подряд идущие старты одной дистанции — один сет (100, 100 → 1.1, 1.2; 50, 50 →
/// 2.1, 2.2). Счёт сетов общий на все потоки «заплывы» занятия: у двух потоков номера не совпадают.
/// </summary>
public static class RaceStarts
{
    /// <summary>Стартов у занятия — не больше: дальше список обрезается (сетка такого не вместит).</summary>
    public const int MaxStarts = 40;

    /// <summary>
    /// Старт: <paramref name="No"/> — номер внутри своего потока (1..), как его видит тренер;
    /// <paramref name="SetNo"/>/<paramref name="OrderNo"/> — место во временах тренировки.
    /// </summary>
    public sealed record Start(string Stream, int No, int Distance, int SetNo, int OrderNo);

    /// <summary>
    /// Все старты занятия по потокам «заплывы» в порядке документа. Поток, все дорожки которого убраны
    /// уменьшением числа дорожек плана, стартов не даёт (как и сетки — <see cref="WorkoutRules.HasRaces"/>).
    /// </summary>
    public static IReadOnlyList<Start> Of(WorkoutDto? workout, int laneCount)
    {
        var result = new List<Start>();
        if (workout == null) return result;

        var setNo = 0;
        foreach (var stream in WorkoutRules.RaceStreams(workout))
        {
            if (!stream.Lanes.Any(no => no >= 1 && no <= laneCount)) continue;

            var no = 0;
            var orderNo = 0;
            int? previous = null;   // у нового потока сет всегда новый
            foreach (var distance in Distances(workout, stream.Key))
            {
                if (result.Count >= MaxStarts) return result;
                if (distance != previous)
                {
                    setNo++;
                    orderNo = 0;
                }
                result.Add(new Start(stream.Key, ++no, distance, setNo, ++orderNo));
                previous = distance;
            }
        }
        return result;
    }

    /// <summary>Дистанции стартов потока по порядку: сеты «Timed» этого потока, строка × повторы, сет × повтор.</summary>
    private static IEnumerable<int> Distances(WorkoutDto workout, string streamKey)
    {
        foreach (var set in workout.Sets.Where(s => s.Timed && s.Stream == streamKey))
            for (var repeat = 0; repeat < Math.Max(1, set.Repeat); repeat++)
                foreach (var line in set.Lines)
                {
                    if (line.Distance is not int distance || distance <= 0) continue;
                    for (var rep = 0; rep < Math.Max(1, line.Reps); rep++) yield return distance;
                }
    }

    /// <summary>
    /// Запись стартов одной строкой, как у ручной заливки («2x100-&gt;2x50») — имя сессии времён, которую
    /// завёл ввод из сетки. Пусто — стартов нет.
    /// </summary>
    public static string Summary(IReadOnlyList<Start> starts) =>
        string.Join("->", starts.GroupBy(s => s.SetNo).Select(g => $"{g.Count()}x{g.First().Distance}"));
}
