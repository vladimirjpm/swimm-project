using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>
/// Правила карточки «loglig» дашборда /Admin (docs/plans/loglig-week-budget-plan.md §7): раскладка счётчика по дням и
/// процессам, остаток сегодня, прогноз на будущие дни и цвет. Чистые функции — вход собирает <c>LogligDayCardService</c>.
/// <list type="bullet">
/// <item><b>Красный</b>: сегодня был отказ у потолка; обязательных (сегодня — с уже ушедшим) больше потолка; «:2053 закрыт до».</item>
/// <item><b>Жёлтый</b>: остаток дня 0; обязательных на какой-то из дней ≥ 80 % потолка; прогноз не посчитался.</item>
/// <item><b>Зелёный</b> — остальное.</item>
/// </list>
/// </summary>
public static class LogligDayCardRules
{
    public const string Ok = "ok";
    public const string Warn = "warn";
    public const string Danger = "danger";

    public const int PastDays = 7;
    public const int FutureDays = 7;

    /// <summary>Доля потолка, с которой прогноз обязательных — жёлтый.</summary>
    public const double TightShare = 0.8;

    private static readonly string[] ProcessOrder = [Loglig2053Process.Prod, Loglig2053Process.ProdAdmin, Loglig2053Process.Local];

    private static readonly HashSet<string> CardKinds = new(StringComparer.Ordinal)
    {
        Loglig2053Rows.ImportCard, Loglig2053Rows.ClubNew, Loglig2053Rows.GenderCard, Loglig2053Rows.Verify,
        Loglig2053Rows.ClubRepeat, Loglig2053Kinds.Card,
    };

    /// <summary>
    /// Процесс, в котором идут заборы: свой, если расписание идёт здесь; иначе у ProdAdmin — прод (админка открыта в
    /// ProdAdmin, заборы ведёт прод), у остальных — свой.
    /// </summary>
    public static string PullProcessFor(Loglig2053Process own) =>
        !own.RunsPulls && own.Name == Loglig2053Process.ProdAdmin ? Loglig2053Process.Prod : own.Name;

    public static LogligDayCard Build(LogligDayCardInput input)
    {
        var today = DateOnly.FromDateTime(IsraelTime.ToLocal(input.NowUtc));
        var processes = input.Counts.Select(c => c.Process)
            .Append(input.PullProcess).Append(input.OwnProcess)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(Rank).ThenBy(p => p, StringComparer.Ordinal)
            .ToList();

        var expected = input.Forecast is { Days.Count: > 0 } f ? Future(f.Days[0], input.Cap) : null;
        var todayRows = processes.Select(p => Today(input, p, today, expected?.Total ?? 0)).ToList();
        var future = input.Forecast?.Days.Skip(1).Take(FutureDays).Select(d => Future(d, input.Cap)).ToList() ?? [];
        var past = Enumerable.Range(1, PastDays)
            .Select(back => today.AddDays(-back))
            .SelectMany(day => processes.Select(p => Usage(input.Counts, day, p, input.CounterSince)))
            .ToList();

        var (tone, notes) = Tone(input, todayRows, future);
        var head = todayRows.First(t => t.Process == input.PullProcess);
        return new LogligDayCard(input.NowUtc, today, input.Level, input.Cap, tone, Headline(input, head), notes,
            input.JobsEnabled, input.Forecast is null, todayRows, expected, future, past, input.CounterSince);
    }

    private static int Rank(string process)
    {
        var i = Array.IndexOf(ProcessOrder, process);
        return i < 0 ? int.MaxValue : i;
    }

    /// <summary>Раскладка счётчика одного дня и процесса.</summary>
    public static LogligDayCardUsage Usage(IReadOnlyList<LogligDayCardCount> counts, DateOnly day, string process, DateOnly? since)
    {
        // Проба темпа (rate-probe) идёт мимо потолка — в раскладку и «ост» не входит, её видно в разделе «Проба :2053».
        var rows = counts.Where(c => c.Day == day && c.Process == process && !Loglig2053Rows.IsOutsideCap(c.Kind)).ToList();
        if (rows.Count == 0)
            return new LogligDayCardUsage(day, process, "—", null, 0, 0, 0, 0, 0, 0, 0, 0, 0, null, 0, 0,
                NoData: since is null || day < since);

        int Sum(Func<string, bool> kind) => rows.Where(r => kind(r.Kind)).Sum(r => r.Requests);
        var sl = Sum(k => k == Loglig2053Kinds.StartList);
        var regulation = Sum(k => k == Loglig2053Kinds.Regulation);
        var standings = Sum(k => k == Loglig2053Kinds.Standings);
        var programme = Sum(k => k == Loglig2053Kinds.Programme);
        var probe = Sum(k => k == Loglig2053Kinds.Probe);
        var cards = Sum(CardKinds.Contains);
        var splits = Sum(k => k == Loglig2053Kinds.Splits);
        var total = rows.Sum(r => r.Requests);
        var other = total - sl - regulation - standings - programme - probe - cards - splits;

        // Уровни дня — в порядке последней записи: «1 → 2», если уровень меняли посреди суток.
        var levels = rows.GroupBy(r => r.Level).OrderBy(g => g.Max(r => r.UpdatedAt)).Select(g => g.Key.ToString());
        var cap = rows.MaxBy(r => r.UpdatedAt)!.Cap;
        return new LogligDayCardUsage(day, process, string.Join(" → ", levels), cap,
            sl, regulation, standings, programme, probe, cards, splits, other, total,
            Math.Max(0, cap - total), rows.Sum(r => r.Refused429), rows.Sum(r => r.CapRefused));
    }

    private static LogligDayCardToday Today(LogligDayCardInput input, string process, DateOnly today, int expectedToday)
    {
        var used = Usage(input.Counts, today, process, input.CounterSince) with { NoData = false };
        var pulls = process == input.PullProcess;
        // Прогноз не посчитался — резерв равен потолку: необязательное не идёт (как в Loglig2053DayBudget).
        var reserve = !pulls ? 0 : input.Forecast is null ? input.Cap : expectedToday;
        var blocked = input.Blocks.Where(b => b.Process == process && b.Until > input.NowUtc)
            .Select(b => (DateTime?)b.Until).FirstOrDefault();
        return new LogligDayCardToday(process, pulls, used, reserve, Math.Max(0, input.Cap - used.Total - reserve), blocked);
    }

    private static LogligDayCardFuture Future(LogligDayForecastDay d, int cap)
    {
        var m = d.Mandatory;
        return new LogligDayCardFuture(d.Day, m.Sl, m.Regulation, m.Standings, m.Programme, m.Probe, m.Total, cap, cap - m.Total);
    }

    private static string Headline(LogligDayCardInput input, LogligDayCardToday head)
    {
        var parts = new List<string> { LogligLevels.Label(input.Level), $"сегодня {head.Used.Total} / {input.Cap}" };
        if (!input.JobsEnabled) parts.Add(":2053 выключен для фона");
        else if (input.Forecast is null) parts.Add("прогноз не посчитался");
        else parts.Add($"заборам ещё {head.Reserve}");
        parts.Add($"остаток {head.Left}");
        return string.Join(" · ", parts);
    }

    private static (string Tone, IReadOnlyList<string> Notes) Tone(
        LogligDayCardInput input, IReadOnlyList<LogligDayCardToday> today, IReadOnlyList<LogligDayCardFuture> future)
    {
        var danger = new List<string>();
        var warn = new List<string>();

        foreach (var t in today)
        {
            if (t.BlockedUntil is { } until)
                danger.Add($"{t.Process}: :2053 закрыт до {IsraelTime.ToLocal(until):dd.MM HH:mm} (Retry-After)");
            if (t.Used.CapRefused > 0)
                danger.Add($"{t.Process}: сегодня отказов у потолка — {t.Used.CapRefused}");
            if (!t.RunsPulls) continue;
            if (input.Forecast is not null && t.Used.Total + t.Reserve > input.Cap)
                danger.Add($"сегодня обязательных больше потолка: ушло {t.Used.Total}, ещё {t.Reserve}, потолок {input.Cap}");
            else if (t.Left == 0)
                warn.Add("остаток дня 0 — необязательное сегодня не пойдёт");
        }

        foreach (var d in future)
        {
            if (d.Total > d.Cap)
                danger.Add($"{d.Day:dd.MM}: обязательных {d.Total} — больше потолка {d.Cap}");
            else if (d.Total > 0 && d.Total >= d.Cap * TightShare)
                warn.Add($"{d.Day:dd.MM}: обязательных {d.Total} из {d.Cap} — впритык");
        }

        if (input.Forecast is null) warn.Add("прогноз не посчитался — остаток дня оставлен заборам целиком");
        if (!input.JobsEnabled) warn.Add(":2053 выключен для фона — заборы и карточки по расписанию не идут");

        // Выключатель фона — пометка, цвет сам по себе не меняет.
        var tone = danger.Count > 0 ? Danger : warn.Count > (input.JobsEnabled ? 0 : 1) ? Warn : Ok;
        return (tone, [.. danger, .. warn]);
    }
}
