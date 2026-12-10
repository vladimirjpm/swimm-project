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
/// <param name="Label">«за 3 дня», «за 14…4 дня», «день старта», «регламент», «вечер результатов».</param>
/// <param name="Checks">Сколько проверок (заходов) за эти дни.</param>
/// <param name="OneDay">Запросов к :2053 у однодневного соревнования.</param>
/// <param name="MultiDay">Запросов к :2053 у соревнования на <see cref="LogligLevelCostTable.Days"/> дней.</param>
/// <param name="When">Подпись «когда»: слоты уровня 1 или шаг уровня 2.</param>
public sealed record LogligLevelCostRow(string Label, CostRange Checks, CostRange OneDay, CostRange MultiDay, string When);

/// <summary>Таблица уровня: строки, итог и что в ней не посчитано.</summary>
public sealed record LogligLevelCostTable(
    int Level, int Days, IReadOnlyList<LogligLevelCostRow> Rows, CostRange TotalOneDay, CostRange TotalMultiDay,
    IReadOnlyList<string> Notes);

/// <summary>
/// Сколько запросов к loglig.com:2053 уходит на ОДНО соревнование на каждом уровне
/// (docs/plans/loglig-request-levels-plan.md §5.5, §6.2-бис, В15). Числа не пишутся текстом, а считаются: вымышленный
/// старт прогоняется по 5-минутным шагам от края окна до дня старта ТЕМИ ЖЕ <see cref="StartListSweepRules.Decide"/>
/// и тихими часами, что ведут настоящий обход, поэтому правка любой настройки уровня сразу меняет таблицу.
///
/// Уровень 2 зависит от того, что выложит loglig, — два крайних сценария дают диапазон:
/// «посев сразу, первый заплыв утром» и «посева нет до старта, первый заплыв вечером».
/// Запросов за проверку: уровень 1 — только SL за каждую дату федерации (D); уровень 2 — программа + SL (1 + D), плюс
/// регламент раз в 7 дней. results-auto — ≈ 3 запроса за заход; на уровне 1 строка берётся один раз, на уровне 2
/// «ждёт тебя» перепроверяется раз в сутки до <see cref="ResultsAutoRules.WindowDays"/> дней.
/// </summary>
public static class LogligLevelCost
{
    /// <summary>Запросов к :2053 за один заход results-auto на строку (программа, регламент, зачёт — §5.2).</summary>
    public const int ResultsAutoRowRequests = 3;

    /// <summary>Регламент на уровне 2 перечитывается, если ему больше стольких дней.</summary>
    public const int RegulationEveryDays = 7;

    /// <summary>Сколько дней соревнования по умолчанию у колонки «N дней».</summary>
    public const int DefaultMultiDays = 3;

    private static readonly TimeSpan Step = TimeSpan.FromMinutes(5);

    // Вымышленный старт — зимой (Израиль UTC+2), чтобы переход на летнее время не путал счёт.
    private static readonly DateTime FakeStart = new(2027, 1, 20, 0, 0, 0, DateTimeKind.Utc);

    private sealed record Scenario(bool SeededAtOnce, int FirstHeatLocalHour);

    // Уровень 2: «посев сразу, первый заплыв в 08:00» и «посева нет до старта, первый заплыв в 17:00».
    private static readonly Scenario[] Scenarios = [new(true, 8), new(false, 17)];

    /// <summary>Таблица для уровня <paramref name="level"/> при настройках <paramref name="options"/> (уровень в них не важен).</summary>
    /// <param name="daysAhead">Окно вперёд (<c>StartListDaysAhead</c>).</param>
    /// <param name="days">Дней соревнования у колонки «N дней» (1..31).</param>
    public static LogligLevelCostTable PerCompetition(int level, StartListSweepOptions options, int daysAhead, int days,
        IReadOnlyList<int>? resultsAutoSlots = null)
    {
        days = Math.Clamp(days, 1, 31);
        var o = options with { Level = LogligLevels.Parse(level.ToString()) };
        var gentle = o.IsGentle;
        var window = Math.Max(1, daysAhead);
        var maxDays = gentle ? o.Window(window) : window;

        // Проверок по дням до старта: min/max по сценариям.
        var checks = new Dictionary<int, CostRange>();
        var regulation = new CostRange(int.MaxValue, 0);
        foreach (var sc in Scenarios)
        {
            var (byDay, reg) = Simulate(o, window, sc);
            for (var d = 0; d <= maxDays; d++)
            {
                var n = byDay.GetValueOrDefault(d);
                checks[d] = checks.TryGetValue(d, out var r) ? new(Math.Min(r.Min, n), Math.Max(r.Max, n)) : new(n, n);
            }
            regulation = new(Math.Min(regulation.Min, reg), Math.Max(regulation.Max, reg));
        }
        if (gentle) regulation = new(0, 0);

        int PerCheck(int d) => gentle ? d : 1 + d;
        var rows = new List<LogligLevelCostRow>();

        // Дальние дни (больше 3 до старта) — одной строкой «за N…4», как в плане §5.5.
        var nearBorder = Math.Min(3, maxDays);
        if (maxDays > nearBorder)
        {
            var sum = new CostRange(0, 0);
            for (var d = maxDays; d > nearBorder; d--) sum += checks[d];
            var label = maxDays == nearBorder + 1 ? $"за {maxDays} дн." : $"за {maxDays}…{nearBorder + 1} дн.";
            rows.Add(Row(label, sum, WhenFor(o, nearBorder + 1)));
        }
        for (var d = nearBorder; d >= 1; d--)
            rows.Add(Row(d == 1 ? "за 1 день" : $"за {d} дн.", checks[d], WhenFor(o, d)));
        rows.Add(Row("день старта", checks[0], WhenFor(o, 0)));

        if (!gentle)
            rows.Add(new("регламент", regulation, regulation, regulation, $"раз в {RegulationEveryDays} дн."));

        // Вечер результатов.
        var slots = resultsAutoSlots ?? LocalHourSlots.TryParse(ResultsAutoLevelRules.DefaultSlots)!;
        var resultsVisits = gentle ? new CostRange(1, 1) : new CostRange(1, 1 + ResultsAutoRules.WindowDays);
        var resultsReq = resultsVisits * ResultsAutoRowRequests;
        rows.Add(new("вечер результатов (results-auto)", resultsVisits, resultsReq, resultsReq,
            gentle ? $"{LocalHourSlots.Human(slots)}, одна строка"
                   : $"каждый час с 20:00; «ждёт тебя» — раз в сутки до {ResultsAutoRules.WindowDays} дн."));

        var total1 = rows.Aggregate(new CostRange(0, 0), (a, r) => a + r.OneDay);
        var totalN = rows.Aggregate(new CostRange(0, 0), (a, r) => a + r.MultiDay);

        var notes = new List<string>();
        if (gentle)
            notes.Add("Страницы заплывов и карточки пловцов не запрашиваются: промежуточных, игроков по строкам, пола и " +
                      "смены клуба нет — их добирают кнопками или уровнем 2.");
        else
            notes.Add("Full SL — ещё обход страниц заплывов на каждый изменённый SL (≈ 30–40 заплывов × 1–3 изменения); " +
                      "Full у results-auto — ещё ≈ 60–100 (промежуточные, игроки, пол). Оценка по телеметрии.");
        return new(level, days, rows, total1, totalN, notes);

        LogligLevelCostRow Row(string label, CostRange c, string when) =>
            new(label, c, c * PerCheck(1), c * PerCheck(days), when);
    }

    private static string WhenFor(StartListSweepOptions o, int days)
    {
        if (o.IsGentle) return LocalHourSlots.Human(StartListSweepRules.SlotsFor(days, o));
        if (days == 0) return $"каждые {o.StartDayIntervalHours} ч до первого заплыва";
        if (days <= o.NearDays) return $"{o.NearSeededIntervalHours} ч с посевом, {o.NearNoSeedIntervalHours} ч без";
        return $"раз в {o.FarIntervalHours} ч";
    }

    /// <summary>Прогон одного сценария: проверок по дням до старта и сколько раз читался регламент.</summary>
    private static (Dictionary<int, int> ByDay, int Regulation) Simulate(StartListSweepOptions o, int daysAhead, Scenario sc)
    {
        var firstHeat = LocalHourSlots.At(FakeStart, sc.FirstHeatLocalHour)!.Value;
        // Отсчёт — с полуночи по Израилю дня, когда старт входит в окно.
        var from = LocalHourSlots.At(FakeStart.AddDays(-daysAhead), 0)!.Value;
        var to = LocalHourSlots.At(FakeStart.AddDays(1), 0)!.Value;

        var pulls = new List<StartListPullFact>();
        var byDay = new Dictionary<int, int>();
        DateTime? lastTick = null, lastRegulation = null;
        var regulation = 0;
        for (var now = from; now < to; now += Step)
        {
            if (StartListSweepRules.InQuietHours(now, o)) continue;
            if (lastTick is { } t && now - t < StartListSweepRules.TickFloor) continue;
            var c = new StartListSweepCandidate(0, FakeStart, true, pulls, firstHeat);
            if (StartListSweepRules.Decide(c, now, daysAhead, o) != StartListSweepVerdict.Due) continue;

            lastTick = now;
            var days = StartListSweepRules.DaysToStart(FakeStart, now);
            byDay[days] = byDay.GetValueOrDefault(days) + 1;
            var seeded = sc.SeededAtOnce;
            pulls.Add(new StartListPullFact(now, seeded ? StartListPullStatus.Ok : StartListPullStatus.Empty,
                30, seeded ? 120 : 0, 0, 0, 0));
            if (!o.IsGentle && (lastRegulation is not { } lr || now - lr >= TimeSpan.FromDays(RegulationEveryDays)))
            {
                lastRegulation = now;
                regulation++;
            }
        }
        return (byDay, regulation);
    }
}
