using System.Globalization;
using System.Text.Json.Nodes;

namespace Swimm.Application.Mapping.MultiDay;

/// <summary>Заявка стартового листа на дорожке: по ней имя строки протокола приводится к карточке пловца.</summary>
public sealed record DayStartListEntry(
    MultiDayEventKey Key, int Heat, int Lane, int SwimmerId, string LastName, string FirstName, int? BirthYear);

/// <summary>
/// Пловец из PDF промежуточных (<c>SplitSwim</c> слоя Parsing — сюда его тип не виден, зависимость обратная).
/// </summary>
public sealed record DaySplit(
    string Time, int BirthYear, IReadOnlyList<string> Laps, int? Heat = null, int? Lane = null, string? Event = null);

/// <summary>Собранный день: строки для импорта и хвосты.</summary>
/// <param name="RowsJson">Строки дня в том же виде, что отдаёт парсер (snake_case), с раундами, промежуточными и именами.</param>
public sealed record DayBuild(
    string RowsJson, int Rows, int Timed, int SplitsWanted, int SplitsAttached, int NamesChanged, IReadOnlyList<DayTail> Tails);

/// <summary>
/// Многодневка, М1: строки одного дня из накопительного PDF — то, что 23.12.2026 у 16923 делалось руками
/// (docs/tasks/multiday-m1-dry-run-16923.md). Чистая функция.
///
/// 1. Берёт только события, которые правило дней разрешило (<see cref="MultiDayEvent.Take"/>): строки <c>NS</c>
///    непроплытых событий и чужих дней в занос не попадают и неявками не становятся; <c>NS</c> внутри
///    проплытого события остаётся, как в протоколе.
/// 2. Личным строкам ставит раунд и <c>heat_type</c> из стартового листа (<see cref="MultiDayRules.RoundFor"/>).
/// 3. Доклеивает промежуточные по ключу «время + год рождения + число отрезков»; если под ключ подошли разные
///    наборы — сужает по заплыву и дорожке, затем по заголовку события. Не сошлось — хвост, а не чужие отрезки.
/// 4. Приводит имя к карточке пловца из стартового листа (та же дорожка того же заплыва, год совпал) — иначе
///    импорт заводит двойника. В эстафете правятся ВСЕ три места: ноги, имя в самой строке и текст
///    <c>relay_swimmers_name</c> (23.12 второе пропустили — появился двойник #80157).
/// </summary>
public static class MultiDayDayBuilder
{
    public static DayBuild Build(
        string resultsJson, MultiDayVerdict verdict,
        IReadOnlyList<DayStartListEntry> entries, IReadOnlyList<DaySplit> splits)
    {
        var take = verdict.Events.Where(e => e.Take).ToDictionary(e => e.Key);
        var byLane = entries.GroupBy(e => (e.Key, e.Heat, e.Lane)).ToDictionary(g => g.Key, g => g.First());
        var splitIndex = splits.GroupBy(s => (NormTime(s.Time), s.BirthYear, s.Laps.Count))
            .ToDictionary(g => g.Key, g => g.ToList());
        var tails = new List<DayTail>(verdict.Notes);
        var renamed = new Dictionary<(string Last, string First, int Year), (string Last, string First)>();
        var unpaired = new List<JsonObject>();
        var relays = new List<JsonObject>();
        var day = new JsonArray();
        int timed = 0, wanted = 0, attached = 0;

        foreach (var node in JsonNode.Parse(resultsJson)!.AsArray())
        {
            var row = node!.AsObject();
            var key = MultiDayEventKey.Of(
                Text(row, "event_style_name"), Text(row, "event_style_len"), Text(row, "event_style_gender"), Text(row, "event_category"));
            if (!take.TryGetValue(key, out var ev)) continue;

            row = row.DeepClone().AsObject();
            row["date"] = verdict.Day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            var hasTime = !Bool(row, "time_fail") && (Text(row, "time")?.Any(c => c is >= '1' and <= '9') ?? false);
            if (hasTime) timed++;
            day.Add(row);

            if (Bool(row, "is_relay")) { relays.Add(row); continue; }

            if (ev.Round is { } listRound)
            {
                var (round, heatType) = MultiDayRules.RoundFor(listRound);
                row["round"] = round;
                row["heat_type"] = heatType;
            }

            var heat = Int(row, "heat");
            var lane = Int(row, "lane");
            var time = Text(row, "time");
            var year = Int(row, "birth_year");

            // Промежуточные: только дистанции от 100 м, только строки со временем.
            if (hasTime && year is { } y && int.TryParse(key.Distance, out var metres) && metres >= 100)
            {
                wanted++;
                switch (FindLaps(splitIndex, time!, y, metres / 50, heat, lane, ev.Title))
                {
                    case (var laps, _) when laps is not null:
                        row["time_split"] = laps;
                        attached++;
                        break;
                    case (_, true):
                        tails.Add(new(DayTailKinds.SplitAmbiguous, ev.Title,
                            "под «время + год + число отрезков» подошли разные наборы отрезков", heat, lane, time));
                        break;
                    default:
                        tails.Add(new(DayTailKinds.SplitMissing, ev.Title,
                            "в файле промежуточных пары нет", heat, lane, time));
                        break;
                }
            }

            // Имя по карточке стартового листа.
            if (heat is not { } h || lane is not { } l || !byLane.TryGetValue((key, h, l), out var entry))
            {
                unpaired.Add(row);
                continue;
            }
            var last = Text(row, "last_name") ?? "";
            var first = Text(row, "first_name") ?? "";
            if (entry.BirthYear is { } cardYear && year is { } rowYear && cardYear != rowYear)
            {
                tails.Add(new(DayTailKinds.YearMismatch, ev.Title,
                    $"в протоколе {last} {first} {rowYear}, в стартовом листе {entry.LastName} {entry.FirstName} {cardYear} (#{entry.SwimmerId}) — имя не трогали",
                    h, l, time));
                continue;
            }
            if (last == entry.LastName && first == entry.FirstName) continue;
            if (year is { } ny && renamed.TryAdd((last, first, ny), (entry.LastName, entry.FirstName)))
                tails.Add(new(DayTailKinds.NameChanged, ev.Title,
                    $"{last} {first} → {entry.LastName} {entry.FirstName} (#{entry.SwimmerId}, {ny})", h, l));
            row["last_name"] = entry.LastName;
            row["first_name"] = entry.FirstName;
        }

        // Те же люди в строках без пары в листе (финал при утреннем листе) и в эстафетах.
        foreach (var row in unpaired) Rename(row, renamed);
        foreach (var relay in relays)
        {
            Rename(relay, renamed);
            if (relay["relay_swimmers"] is not JsonArray legs) continue;
            var touched = false;
            foreach (var leg in legs.OfType<JsonObject>()) touched |= Rename(leg, renamed);
            if (touched)
                relay["relay_swimmers_name"] = string.Join(", ",
                    legs.OfType<JsonObject>().Select(l => $"{Text(l, "first_name")} {Text(l, "last_name")}"));
        }

        return new DayBuild(day.ToJsonString(), day.Count, timed, wanted, attached, renamed.Count, tails);
    }

    /// <summary>Отрезки строки: (отрезки, _) — нашлись однозначно; (null, true) — неоднозначно; (null, false) — нет.</summary>
    private static (string? Laps, bool Ambiguous) FindLaps(
        Dictionary<(string, int, int), List<DaySplit>> index,
        string time, int year, int lapCount, int? heat, int? lane, string title)
    {
        if (!index.TryGetValue((NormTime(time), year, lapCount), out var found)) return (null, false);
        if (Distinct(found) is { } only) return (only, false);

        var byLane = found.Where(s => s.Heat is not null && s.Lane is not null && s.Heat == heat && s.Lane == lane).ToList();
        if (byLane.Count > 0 && Distinct(byLane) is { } laneOnly) return (laneOnly, false);

        var byEvent = (byLane.Count > 0 ? byLane : found)
            .Where(s => s.Event is not null && SameTitle(s.Event, title)).ToList();
        if (byEvent.Count > 0 && Distinct(byEvent) is { } eventOnly) return (eventOnly, false);

        return (null, true);
    }

    /// <summary>Единственный набор отрезков среди найденных; null — наборов несколько.</summary>
    private static string? Distinct(List<DaySplit> found)
    {
        var sets = found.Select(s => string.Join(";", s.Laps)).Distinct().ToList();
        return sets.Count == 1 ? sets[0] : null;
    }

    private static bool SameTitle(string a, string b) =>
        string.Equals(Squash(a), Squash(b), StringComparison.Ordinal);

    private static string Squash(string s) => new(s.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());

    /// <summary>«00:59.10» и «59.10» — одно время: PDF промежуточных минуты-нули не печатает.</summary>
    private static string NormTime(string time)
    {
        var t = time.Trim();
        while (t.StartsWith("00:", StringComparison.Ordinal)) t = t[3..];
        return t;
    }

    private static bool Rename(JsonObject who, Dictionary<(string, string, int), (string Last, string First)> renamed)
    {
        if (Int(who, "birth_year") is not { } year) return false;
        if (!renamed.TryGetValue((Text(who, "last_name") ?? "", Text(who, "first_name") ?? "", year), out var to)) return false;
        who["last_name"] = to.Last;
        who["first_name"] = to.First;
        return true;
    }

    private static string? Text(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int? Int(JsonObject o, string name) =>
        o[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static bool Bool(JsonObject o, string name) => o[name] switch
    {
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<string>(out var s) => bool.TryParse(s, out var b) && b,
        _ => false,
    };
}
