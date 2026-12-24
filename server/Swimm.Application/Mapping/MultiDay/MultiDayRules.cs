using System.Globalization;
using System.Text.Json;
using Swimm.Domain;

namespace Swimm.Application.Mapping.MultiDay;

/// <summary>
/// Многодневка, этап М1 (docs/plans/multiday-auto-import-plan.md §3): накопительный PDF → дни и «готов ли
/// день». Чистые функции, без I/O. Отработано на файлах чемпионата 16923 за 22–23.12.2026
/// (docs/tasks/multiday-m1-dry-run-16923.md).
///
/// Правила:
/// - день события — из стартового листа, дата PDF — только если события в листе нет. В PDF 23.12 событие №49
///   напечатано днём раньше, чем его плыли, и по дате PDF день не стал бы готовым никогда;
/// - «проплыто» — <see cref="CompetitionProgress"/>, но по событиям дня, а не всего файла;
/// - событие, где времён меньше половины строк без отметки судьи, не берём — человеку (Влад, 24.12.2026;
///   «400 שומרי שבת»: 2 времени из 9, правило «проплыто» сочло бы его законченным и дало 7 ложных неявок);
/// - события листа нет в PDF целиком: если его заявки не подтверждены последним забором — день не держит,
///   идёт в отчёт (Влад, 24.12.2026; №56); иначе файл неполный, день не готов;
/// - за день есть предварительные без финалов (<see cref="StartListEveningRules"/>) — лист утренний, день не
///   готов: вечерний лист просит <c>/api/inbox/status</c> с 16:00;
/// - не проплытая эстафета день не держит: день заносится с отметкой «неполные» (Р114).
/// </summary>
public static class MultiDayRules
{
    /// <param name="rows">Все строки разбора общего PDF.</param>
    /// <param name="startList">События стартового листа всех дней.</param>
    /// <param name="daysInDb">Дни, которые уже занесены.</param>
    /// <param name="finalsPendingDays">Дни с предварительными без финалов.</param>
    public static IReadOnlyList<MultiDayVerdict> Evaluate(
        IReadOnlyList<MultiDayRow> rows,
        IReadOnlyList<MultiDayStartListEvent> startList,
        IReadOnlySet<DateOnly> daysInDb,
        IReadOnlySet<DateOnly> finalsPendingDays)
    {
        var listed = startList.GroupBy(e => e.Key).ToDictionary(g => g.Key, g => g.First());
        var pdfDates = rows.Select(r => r.Date).Distinct().Count();

        // «Проплыто» считаем одним вызовом на весь файл: страховка Р120 смотрит, есть ли в протоколе хоть одно время.
        var finished = CompetitionProgress
            .Evaluate(rows.Select(r => new ProgressRow(r.Key.ToString(), r.IsRelay, r.Heat, r.Printed, r.TimeFail, r.FailNote)))
            .Events.ToDictionary(e => e.Event, e => e.Finished);

        var events = rows.GroupBy(r => r.Key).Select(g =>
        {
            var first = g.First();
            listed.TryGetValue(g.Key, out var sl);
            var progress = g.Select(r => new ProgressRow("", r.IsRelay, r.Heat, r.Printed, r.TimeFail, r.FailNote)).ToList();
            var timed = progress.Count(r => r.HasTime);
            var open = progress.Count(r => !r.HasOfficialMark);
            var day = sl?.Day ?? first.Date;
            var isRelay = g.Any(r => r.IsRelay);
            var done = finished[g.Key.ToString()];

            string? skip = null;
            if (!done) skip = isRelay ? "эстафета не проплыта" : null; // личное не проплытое держит весь день
            else if (timed * 2 < open) skip = $"времён {timed} из {g.Count()} — меньше половины";
            else if (sl is null && !isRelay) skip = "личного события нет в стартовом листе — раунд не определить";

            return (Day: day, Event: new MultiDayEvent(
                g.Key, first.Title, isRelay, sl?.Number, g.Count(), timed, done,
                Take: done && skip is null, skip, sl?.Round, sl is not null && sl.Day != first.Date ? first.Date : null));
        }).ToList();

        var inFile = events.Select(e => e.Event.Key).ToHashSet();
        var days = events.Select(e => e.Day).Concat(startList.Select(e => e.Day)).Distinct().Order();

        var result = new List<MultiDayVerdict>();
        foreach (var day in days)
        {
            var dayEvents = events.Where(e => e.Day == day).Select(e => e.Event).ToList();
            var dayList = startList.Where(e => e.Day == day).ToList();
            var reasons = new List<string>();
            var notes = new List<DayTail>();

            if (pdfDates < 2) reasons.Add("в файле одна дата — делить на дни нечем (Р119)");
            if (dayList.Count == 0) reasons.Add("в стартовом листе нет событий этого дня");

            foreach (var missing in dayList.Where(e => !inFile.Contains(e.Key)))
            {
                var name = EventName(missing);
                if (missing.ConfirmedByLastPull)
                    reasons.Add($"события стартового листа нет в PDF: {name} ({missing.Entries} заявок)");
                else
                    notes.Add(new(DayTailKinds.EventMissingInPdf, name,
                        $"в стартовом листе {missing.Entries} заявок, последним забором не подтверждены, в протоколе события нет"));
            }

            var pending = dayEvents.Where(e => !e.Finished && !e.IsRelay).ToList();
            if (pending.Count > 0)
                reasons.Add($"не проплыто событий: {pending.Count} из {dayEvents.Count}"
                    + (pending.Count <= CompetitionProgressSummary.ListedPending
                        ? $" ({string.Join("; ", pending.Select(e => e.Title))})" : ""));

            if (finalsPendingDays.Contains(day))
                reasons.Add("в стартовом листе дня есть предварительные без финалов — вечерний лист ещё не занесён");

            foreach (var e in dayEvents)
            {
                if (e.MovedFrom is { } from)
                    notes.Add(new(DayTailKinds.EventMoved, e.Title,
                        $"в PDF {from:dd.MM}, по стартовому листу {day:dd.MM} — взят день листа"));
                if (e.SkipReason is { } why) notes.Add(new(DayTailKinds.EventSkipped, e.Title, why));
            }

            var state = daysInDb.Contains(day) ? MultiDayStates.InDb
                : reasons.Count > 0 ? MultiDayStates.NotReady
                : MultiDayStates.Ready;
            result.Add(new MultiDayVerdict(
                day, state, state == MultiDayStates.NotReady ? reasons : [], dayEvents, notes,
                Incomplete: state == MultiDayStates.Ready && dayEvents.Any(e => !e.Take)));
        }
        return result;
    }

    /// <summary>
    /// Раунд и <c>heat_type</c> личной строки по раунду стартового листа. Парсер PDF метит всё утро
    /// <c>prelim</c>, и юниоры («גמר ישיר», прямой финал) остаются без медалей и очков: на 23.12 это 39 призовых
    /// мест вместо 144. Взрослые без вечернего финала (800, 1500) в листе тоже <c>timed-final</c> — отсюда их
    /// <c>heat_type = final</c> (И-84).
    /// </summary>
    public static (string Round, string HeatType) RoundFor(string startListRound) =>
        (startListRound, startListRound == ResultRounds.Prelim ? "prelim" : "final");

    /// <summary>Строки разбора (<see cref="Dtos.ParsedCompetition.ResultsJson"/>, snake_case) → строки правила.</summary>
    public static List<MultiDayRow> RowsFromJson(string resultsJson)
    {
        using var doc = JsonDocument.Parse(resultsJson);
        var rows = new List<MultiDayRow>();
        foreach (var o in doc.RootElement.EnumerateArray())
        {
            if (!TryDate(Str(o, "date"), out var date)) continue;
            rows.Add(new MultiDayRow(
                KeyOf(o), Str(o, "event") ?? "", date,
                o.TryGetProperty("is_relay", out var r) && r.ValueKind == JsonValueKind.True,
                o.TryGetProperty("heat", out var h) && h.ValueKind == JsonValueKind.Number ? h.GetInt32() : 0,
                Str(o, "time"), IsTrue(o, "time_fail"), Str(o, "time_fail_note")));
        }
        return rows;
    }

    internal static MultiDayEventKey KeyOf(JsonElement o) => MultiDayEventKey.Of(
        Str(o, "event_style_name"), Str(o, "event_style_len"), Str(o, "event_style_gender"), Str(o, "event_category"));

    /// <summary>Дата строки разбора: «23/12/2026».</summary>
    public static bool TryDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static string EventName(MultiDayStartListEvent e) =>
        (e.Number is { } n ? $"№{n} " : "") + $"{e.Key.Distance} {e.Key.Style} {e.Key.Gender} {e.Key.Category}";

    internal static bool IsTrue(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => bool.TryParse(v.GetString(), out var b) && b,
            _ => false,
        };

    internal static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
