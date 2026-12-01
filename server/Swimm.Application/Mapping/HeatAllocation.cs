namespace Swimm.Application.Mapping;

/// <summary>
/// «Auto-fill» сетки заплывов (потоки занятия, этап 3 — docs/plans/trainings-coach-flow-plan.md §5.5):
/// раскладывает участников заплывов по клеткам «заплыв × дорожка» потока вида «заплывы». Чистая
/// функция, без БД, детерминирована. Кто участник (идёт и не отказался) — решает вызывающий.
///
/// Правила (решения Влада 01.12.2026):
/// <list type="bullet">
/// <item>Заявочного времени нет — порядок только по уровню группы (ранг 1 — сильнейший) и подуровню
/// (1 — верхний); без уровня — после всех, без подуровня — после своего уровня; дальше порядок состава.</item>
/// <item>Быстрые плывут в ПОСЛЕДНЕМ заплыве: клетки заполняются от последнего заплыва к первому, и
/// неполным остаётся первый (как на соревнованиях). Не хватило клеток — без клетки остаются самые
/// слабые (<see cref="Result.LeftOut"/>): тренер добавит заплыв или расставит руками.</item>
/// <item>Внутри заплыва быстрейшему — средняя дорожка потока, дальше по очереди к краям (при равном
/// расстоянии от середины — меньший номер): у дорожек 3–7 порядок 5, 4, 6, 3, 7.</item>
/// <item>Закреплённых (тренер поставил в клетку руками) не двигает: их клетка занята, сами они в
/// раскладке не участвуют. Закрепление вне дорожек потока или числа заплывов клетку не занимает.</item>
/// </list>
/// </summary>
public static class HeatAllocation
{
    /// <summary>
    /// Участник заплывов. <paramref name="LevelRank"/> — ранг уровня в группе (1 — сильнейший), null —
    /// уровня нет; <paramref name="SubLevel"/> — подуровень (1 — верхний), null — не задан;
    /// <paramref name="SortKey"/> — место в порядке состава.
    /// </summary>
    public sealed record Racer(int SwimmerId, int? LevelRank, int? SubLevel, int SortKey);

    /// <summary>Клетка: кто, на какой дорожке, в каком заплыве (1 — первый).</summary>
    public sealed record Cell(int SwimmerId, int LaneNo, int HeatNo);

    /// <summary>Разложенные (без закреплённых) и те, кому клетки не хватило, — от сильных к слабым.</summary>
    public sealed record Result(IReadOnlyList<Cell> Cells, IReadOnlyList<int> LeftOut);

    public static Result Fill(
        IEnumerable<int> lanes, int heats, IEnumerable<Racer> racers, IEnumerable<Cell>? pinned = null)
    {
        var laneOrder = CenterOut(lanes);
        var laneSet = laneOrder.ToHashSet();

        // Закреплённый занимает клетку, только если она есть в сетке; двое в одной — занята первым.
        var occupied = new HashSet<(int Lane, int Heat)>();
        var fixedIds = new HashSet<int>();
        foreach (var p in pinned ?? [])
        {
            if (!laneSet.Contains(p.LaneNo) || p.HeatNo < 1 || p.HeatNo > heats) continue;
            if (occupied.Add((p.LaneNo, p.HeatNo))) fixedIds.Add(p.SwimmerId);
        }

        var queue = new Queue<Racer>(racers
            .Where(r => !fixedIds.Contains(r.SwimmerId))
            .DistinctBy(r => r.SwimmerId)
            .OrderBy(r => r.LevelRank ?? int.MaxValue)
            .ThenBy(r => r.SubLevel ?? int.MaxValue)
            .ThenBy(r => r.SortKey)
            .ThenBy(r => r.SwimmerId));

        var cells = new List<Cell>();
        for (var heat = heats; heat >= 1 && queue.Count > 0; heat--)
            foreach (var lane in laneOrder)
            {
                if (queue.Count == 0) break;
                if (occupied.Contains((lane, heat))) continue;
                cells.Add(new Cell(queue.Dequeue().SwimmerId, lane, heat));
            }

        return new Result(cells, queue.Select(r => r.SwimmerId).ToList());
    }

    /// <summary>Дорожки потока от середины к краям: у 3–7 — 5, 4, 6, 3, 7; у 1–8 — 4, 5, 3, 6, 2, 7, 1, 8.</summary>
    public static IReadOnlyList<int> CenterOut(IEnumerable<int> lanes)
    {
        var sorted = lanes.Distinct().OrderBy(n => n).ToList();
        var middle = (sorted.Count - 1) / 2.0;
        return sorted
            .Select((no, index) => (No: no, Distance: Math.Abs(index - middle)))
            .OrderBy(x => x.Distance).ThenBy(x => x.No)
            .Select(x => x.No)
            .ToList();
    }
}
