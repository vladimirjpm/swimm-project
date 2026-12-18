using Swimm.Application.Constants;
using Swimm.Domain.Entities;

namespace Swimm.Application.Mapping;

/// <summary>Диапазон «от … до»; Min = Max — одно число.</summary>
public readonly record struct CostRange(int Min, int Max)
{
    public static CostRange operator +(CostRange a, CostRange b) => new(a.Min + b.Min, a.Max + b.Max);
    public static CostRange operator *(CostRange a, int k) => new(a.Min * k, a.Max * k);
    public override string ToString() => Min == Max ? Min.ToString() : $"{Min}–{Max}";
}

/// <summary>Строка таблицы «запросов на одно соревнование»: дни до старта (или вечер результатов).</summary>
/// <param name="Label">«за 3 дня», «день старта», «вечер результатов».</param>
/// <param name="Checks">Сколько проверок (заходов) за эти дни.</param>
/// <param name="OneDay">Запросов к :2053 у однодневного соревнования.</param>
/// <param name="MultiDay">Запросов к :2053 у соревнования на <see cref="LogligLevelCostTable.Days"/> дней.</param>
/// <param name="When">Подпись «когда»: слоты.</param>
public sealed record LogligLevelCostRow(string Label, CostRange Checks, CostRange OneDay, CostRange MultiDay, string When);

/// <summary>Таблица: строки, итог и что в ней не посчитано.</summary>
public sealed record LogligLevelCostTable(
    int Days, IReadOnlyList<LogligLevelCostRow> Rows, CostRange TotalOneDay, CostRange TotalMultiDay,
    IReadOnlyList<string> Notes);

/// <summary>
/// Сколько ОБЯЗАТЕЛЬНЫХ запросов к loglig.com:2053 уходит на ОДНО соревнование — одна таблица на все уровни
/// (docs/plans/loglig-week-budget-plan.md §8: заборы на уровнях 1–3 одинаковы, уровни отличает потолок дня и то, на что
/// идёт остаток). Числа не пишутся текстом, а считаются: вымышленный старт прогоняется по 5-минутным шагам от края окна
/// до дня старта ТЕМИ ЖЕ <see cref="StartListSweepRules.Decide"/> и тихими часами, что ведут обход, поэтому правка
/// любой настройки слотов сразу меняет таблицу. Проверка — общий SL за все дни одним запросом (до 18.12.2026 — за каждую дату федерации). results-auto — заход
/// <see cref="ResultsAutoRowCost"/>; многодневку и чемпионат он не качает (<see cref="ResultsAutoRules.PreGate"/>).
/// </summary>
public static class LogligLevelCost
{
    /// <summary>
    /// Обязательных запросов к :2053 за один заход results-auto на строку: программа, регламент, зачёт —
    /// по одному запросу, итого 3 (<see cref="ResultsAutoRowCost"/>, шаг 1д).
    /// </summary>
    public static CostRange ResultsAutoRowRequests => ResultsAutoRowCost.Range;

    /// <summary>Сколько дней соревнования по умолчанию у колонки «N дней».</summary>
    public const int DefaultMultiDays = 3;

    private static readonly TimeSpan Step = TimeSpan.FromMinutes(5);

    // Вымышленный старт — зимой (Израиль UTC+2), чтобы переход на летнее время не путал счёт.
    private static readonly DateTime FakeStart = new(2027, 1, 20, 0, 0, 0, DateTimeKind.Utc);

    // Первый заплыв — вечером: утренний слот дня старта не срезается.
    private const int FirstHeatLocalHour = 17;

    /// <summary>Таблица при настройках <paramref name="options"/> (считаются слоты).</summary>
    /// <param name="daysAhead">Окно вперёд (<c>StartListDaysAhead</c>).</param>
    /// <param name="days">Дней соревнования у колонки «N дней» (1..31).</param>
    public static LogligLevelCostTable PerCompetition(StartListSweepOptions options, int daysAhead, int days,
        IReadOnlyList<int>? resultsAutoSlots = null)
    {
        days = Math.Clamp(days, 1, 31);
        var o = options;
        var window = Math.Max(1, daysAhead);
        var maxDays = o.Window(window);
        var checks = Simulate(o, window);

        var rows = new List<LogligLevelCostRow>();
        var nearBorder = Math.Min(3, maxDays);
        if (maxDays > nearBorder)
        {
            var sum = 0;
            for (var d = maxDays; d > nearBorder; d--) sum += checks.GetValueOrDefault(d);
            var label = maxDays == nearBorder + 1 ? $"за {maxDays} дн." : $"за {maxDays}…{nearBorder + 1} дн.";
            rows.Add(Row(label, sum, When(nearBorder + 1)));
        }
        for (var d = nearBorder; d >= 1; d--)
            rows.Add(Row(d == 1 ? "за 1 день" : $"за {d} дн.", checks.GetValueOrDefault(d), When(d)));
        rows.Add(Row("день старта", checks.GetValueOrDefault(0), When(0)));

        // Вечер результатов: однодневное — один заход; многодневку results-auto не качает (PreGate) — 0.
        var slots = resultsAutoSlots ?? LocalHourSlots.TryParse(ResultsAutoLevelRules.DefaultSlots)!;
        rows.Add(new("вечер результатов (results-auto)", new(1, 1), ResultsAutoRowRequests,
            days == 1 ? ResultsAutoRowRequests : new(0, 0),
            $"{LocalHourSlots.Human(slots)}, одна строка; программа ×2–3, регламент ×1–2, зачёт ×1"));

        var total1 = rows.Aggregate(new CostRange(0, 0), (a, r) => a + r.OneDay);
        var totalN = rows.Aggregate(new CostRange(0, 0), (a, r) => a + r.MultiDay);

        string[] notes =
        [
            "Таблица одна на все уровни: заборы на уровнях 1–3 одинаковые, уровни отличает потолок дня и то, на что идёт остаток.",
            "results-auto: программа, регламент и зачёт — по одному запросу за заход. Многодневку и чемпионат results-auto не качает — " +
            "их затягивает человек (запросы кнопок сюда не входят).",
            "Не входит (необязательное, только в остаток дня; на уровне 1 фон не читает): до 24 страниц заплывов ради шкалы зачёта, если зачёт есть; " +
            "карточки loglig на импорте — уровень 1: не запрашиваются; уровни 2–3: до 20 за импорт, в остаток дня.",
        ];
        return new(days, rows, total1, totalN, notes);

        LogligLevelCostRow Row(string label, int n, string when) =>
            // Общий лист SL — один запрос на проверку при любом числе дней («הכל», 18.12.2026).
            new(label, new(n, n), new(n, n), new(n, n), when);

        string When(int d) => LocalHourSlots.Human(StartListSweepRules.SlotsFor(d, o));
    }

    /// <summary>Прогон вымышленного старта: проверок по дням до старта.</summary>
    private static Dictionary<int, int> Simulate(StartListSweepOptions o, int daysAhead)
    {
        var firstHeat = LocalHourSlots.At(FakeStart, FirstHeatLocalHour)!.Value;
        // Отсчёт — с полуночи по Израилю дня, когда старт входит в окно.
        var from = LocalHourSlots.At(FakeStart.AddDays(-daysAhead), 0)!.Value;
        var to = LocalHourSlots.At(FakeStart.AddDays(1), 0)!.Value;

        var pulls = new List<StartListPullFact>();
        var byDay = new Dictionary<int, int>();
        DateTime? lastTick = null;
        for (var now = from; now < to; now += Step)
        {
            if (StartListSweepRules.InQuietHours(now, o)) continue;
            if (lastTick is { } t && now - t < StartListSweepRules.TickFloor) continue;
            var c = new StartListSweepCandidate(0, FakeStart, true, pulls, firstHeat);
            if (StartListSweepRules.Decide(c, now, daysAhead, o) != StartListSweepVerdict.Due) continue;

            lastTick = now;
            var days = StartListSweepRules.DaysToStart(FakeStart, now);
            byDay[days] = byDay.GetValueOrDefault(days) + 1;
            pulls.Add(new StartListPullFact(now, StartListPullStatus.Ok, 30, 120, 0, 0, 0));
        }
        return byDay;
    }
}
