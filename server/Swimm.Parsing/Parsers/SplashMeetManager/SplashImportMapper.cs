using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Swimm.Domain;
using Swimm.Parsing.Helpers;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

// Шаг 3 плана docs/plans/swim4you-parser-plan.md, ПРОБНЫЙ: протокол Splash Meet Manager → строки
// того JSON-контракта, который принимает IImportService.ImportAsync (snake_case, как у легаси-
// загрузки и у PDF-парсеров loglig). Сам импорт не меняется: чужой протокол идёт той же дорогой.
//
// Решения Влада (21.12.2026), на которых стоит перевод:
//  - имена и клубы — как в протоколе, по-русски; страна — у соревнования, пловца, клуба, результата;
//  - дата рождения: год — как у всех; полная (с 2025 года) — birth_date, только чтобы импорт различал тёзок
//    (Р147, Влад 23.12.2026). Ложится в Swimmers.FullBirthDate, наружу не выходит;
//  - проба — в локальную базу; связь с Sys_SourceCompetitions и витрина — не здесь.

/// <summary>Что протокол о себе не печатает: название (шапка — картинка) и страна.</summary>
/// <param name="SourceKey">Ключ источника и ключ соревнования в нём (журнал Sys_SourceCompetitions) — штамп на соревнование.</param>
/// <param name="IsAward">Наградное ли соревнование (решение Влада 21.12.2026: старты серии Mad Wave Challenge — наградные).
/// Протокол этого не печатает; без флага витрина прячет медали (Top clubs, Most decorated, High Point).</param>
public sealed record SplashImportOptions(string CompetitionName, string Country = "RUS", DateOnly? FallbackDate = null,
    string? SourceKey = null, string? SourceExternalKey = null, bool IsAward = true);

/// <summary>Итог перевода: строки для импорта и то, что перевести не удалось.</summary>
public sealed class SplashImportFile
{
    public List<SplashImportRow> Rows { get; } = [];

    /// <summary>Что переводчик не узнал или отбросил — с числом строк. Пусто — всё легло в контракт.</summary>
    public List<string> Notes { get; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Массив result-объектов — вход <c>IImportService.ImportAsync</c>.</summary>
    public string ToJson() => JsonSerializer.Serialize(Rows, JsonOptions);
}

/// <summary>Строка результата в контракте импорта. Имена полей — те же, что у <c>ResultJsonItem</c>.</summary>
public sealed class SplashImportRow
{
    [JsonPropertyName("country")] public string Country { get; init; } = "";
    [JsonPropertyName("competition")] public string Competition { get; init; } = "";
    [JsonPropertyName("is_masters")] public bool IsMasters { get; init; }
    [JsonPropertyName("is_award")] public bool IsAward { get; init; }
    [JsonPropertyName("age_group")] public string AgeGroup { get; init; } = "";
    [JsonPropertyName("date")] public string Date { get; init; } = "";
    [JsonPropertyName("event")] public string Event { get; init; } = "";
    [JsonPropertyName("event_style_name")] public string EventStyleName { get; init; } = "";
    [JsonPropertyName("event_style_len")] public string EventStyleLen { get; init; } = "";
    [JsonPropertyName("event_style_gender")] public string EventStyleGender { get; init; } = "";
    [JsonPropertyName("event_style_age")] public string EventStyleAge { get; init; } = "";
    [JsonPropertyName("event_category")] public string? EventCategory { get; init; }
    [JsonPropertyName("heat_type")] public string? HeatType { get; init; }
    [JsonPropertyName("round")] public string? Round { get; init; }
    [JsonPropertyName("pool_type")] public string PoolType { get; init; } = "";
    [JsonPropertyName("entry_rank")] public string? EntryRank { get; init; }
    [JsonPropertyName("achieved_rank")] public string? AchievedRank { get; init; }
    [JsonPropertyName("series_points")] public decimal? SeriesPoints { get; init; }
    [JsonPropertyName("source_key")] public string? SourceKey { get; init; }
    [JsonPropertyName("source_external_key")] public string? SourceExternalKey { get; init; }
    [JsonPropertyName("position")] public int? Position { get; init; }
    [JsonPropertyName("heat")] public int Heat { get; init; }
    [JsonPropertyName("lane")] public int Lane { get; init; }
    [JsonPropertyName("last_name")] public string LastName { get; init; } = "";
    [JsonPropertyName("first_name")] public string FirstName { get; init; } = "";
    [JsonPropertyName("last_name_en")] public string LastNameEn { get; init; } = "";
    [JsonPropertyName("first_name_en")] public string FirstNameEn { get; init; } = "";
    [JsonPropertyName("birth_year")] public int BirthYear { get; init; }
    [JsonPropertyName("birth_date")] public DateOnly? BirthDate { get; init; }
    [JsonPropertyName("club")] public string Club { get; init; } = "";
    [JsonPropertyName("club_en")] public string ClubEn { get; init; } = "";
    [JsonPropertyName("time")] public string Time { get; init; } = "";
    [JsonPropertyName("time_split")] public string? TimeSplit { get; init; }
    [JsonPropertyName("time_fail")] public bool TimeFail { get; init; }
    [JsonPropertyName("time_fail_note")] public string? TimeFailNote { get; init; }
    [JsonPropertyName("international_points")] public int InternationalPoints { get; init; }
    [JsonPropertyName("note")] public string? Note { get; init; }
    [JsonPropertyName("is_relay")] public bool? IsRelay { get; init; }
    [JsonPropertyName("relay_team_name")] public string? RelayTeamName { get; init; }
    [JsonPropertyName("relay_swimmers_name")] public string? RelaySwimmersName { get; init; }
    [JsonPropertyName("relay_swimmers")] public List<SplashImportRelaySwimmer>? RelaySwimmers { get; init; }
}

public sealed record SplashImportRelaySwimmer(
    [property: JsonPropertyName("order")] int Order,
    [property: JsonPropertyName("last_name")] string LastName,
    [property: JsonPropertyName("first_name")] string FirstName,
    [property: JsonPropertyName("birth_year")] int? BirthYear,
    [property: JsonPropertyName("club")] string? Club,
    [property: JsonPropertyName("split_time")] string? SplitTime);

public static class SplashImportMapper
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static SplashImportFile Map(SplashMeet meet, SplashImportOptions options)
    {
        var file = new SplashImportFile();
        var notes = new Dictionary<string, int>(StringComparer.Ordinal);
        void Note(string text) => notes[text] = notes.GetValueOrDefault(text) + 1;

        var pool = meet.PoolLengthMeters is int len ? $"{len}m" : "";
        if (pool.Length == 0) Note("в подвале нет длины бассейна — курс пуст, импорт такое соревнование не заведёт");

        foreach (var ev in meet.Events)
        {
            var date = ev.Date ?? options.FallbackDate;
            if (date is null) Note($"дистанция {ev.Number}: нет даты — строки пропущены");
            if (date is null) continue;

            var style = Style(ev, Note);
            var gender = Gender(ev.Gender, Note);
            var length = ev.IsRelay ? $"{ev.RelayLegs}X{ev.DistanceMeters}" : ev.DistanceMeters.ToString(CultureInfo.InvariantCulture);
            var round = Round(ev.Round, Note);
            var header = $"{ev.Number}. {ev.Gender}, {(ev.IsRelay ? $"{ev.RelayLegs} x " : "")}{ev.DistanceMeters}m {ev.Stroke}";

            SplashImportRow Row(SplashResultBase r, string lastName, string firstName, int birthYear, bool relay,
                List<SplashImportRelaySwimmer>? members, string? teamName)
            {
                // Группа протокола — в event_category (в миксе с префиксом, как у loglig: «mix-13-14»).
                // age_group / event_style_age — НАШИ поля: возраст числом и наша полоса по нему.
                var label = SplashAgeGroup.Label(r.AgeSubgroup ?? ev.AgeGroup, date.Value.Year);
                var category = label.Length == 0 ? null : gender == "mixed" ? $"mix-{label}" : label;
                var years = Age(date.Value, birthYear);
                var age = relay && label.Length > 0 ? label : years > 0 ? years.ToString(CultureInfo.InvariantCulture) : label;
                if (StatusOf(r.Status) is not var (failNote, mark))
                {
                    Note($"неизвестный статус «{r.Status}» — строка пошла как обычная");
                    (failNote, mark) = (null, null);
                }
                var failed = failNote is not null;

                var marks = new List<string>();
                if (r.SeriesRecord) marks.Add("РС");
                if (mark is not null) marks.Add(mark);

                return new SplashImportRow
                {
                    Country = options.Country,
                    Competition = options.CompetitionName,
                    IsAward = options.IsAward,
                    AgeGroup = years > 0 ? AgeGroupHelper.GetAgeGroup(years) : label,
                    Date = date.Value.ToString(ParserConstants.DateFormat, CultureInfo.InvariantCulture),
                    Event = label.Length > 0 ? $"{header}, {label}" : header,
                    EventStyleName = style,
                    EventStyleLen = length,
                    EventStyleGender = gender,
                    EventStyleAge = age,
                    EventCategory = category,
                    HeatType = HeatType(ev.Round, round),
                    Round = round,
                    PoolType = pool,
                    EntryRank = Blank((r as SplashResult)?.EntryRank),
                    AchievedRank = Blank((r as SplashResult)?.AchievedRank),
                    SeriesPoints = r.Points,
                    SourceKey = Blank(options.SourceKey),
                    SourceExternalKey = Blank(options.SourceExternalKey),
                    // EXH — вне конкурса: время есть, места нет. DSQ/DNS — места тоже нет.
                    Position = r.Status is null ? r.Place : null,
                    LastName = lastName,
                    FirstName = firstName,
                    BirthYear = birthYear,
                    BirthDate = relay ? null : (r as SplashResult)?.BirthDate,
                    Club = r.Team,
                    Time = failed ? "" : r.Time ?? "",
                    TimeSplit = failed ? null : Splits(r),
                    TimeFail = failed,
                    TimeFailNote = failNote,
                    InternationalPoints = r.WaPoints ?? 0,
                    Note = marks.Count > 0 ? string.Join(", ", marks) : null,
                    IsRelay = relay ? true : null,
                    RelayTeamName = teamName,
                    RelaySwimmersName = members is { Count: > 0 }
                        ? string.Join(", ", members.Select(m => $"{m.FirstName} {m.LastName}".Trim()))
                        : null,
                    RelaySwimmers = members,
                };
            }

            foreach (var r in ev.Results)
            {
                if (r.LastName.Length == 0) { Note($"дистанция {ev.Number}: строка без фамилии — пропущена"); continue; }
                if (r.BirthYear is null) Note("нет года рождения — в импорт ушёл 0");
                file.Rows.Add(Row(r, SplashPersonName.LastName(r.LastName), SplashPersonName.FirstName(r.FirstName),
                    r.BirthYear ?? 0, relay: false, members: null, teamName: null));
            }

            foreach (var r in ev.Relays)
            {
                var team = r.Team.Length > 0 ? r.Team : r.EntryName;
                var members = r.Legs.OrderBy(l => l.Leg).Select(l =>
                {
                    var (last, first) = SplashPersonName.Split(l.FullName);
                    return new SplashImportRelaySwimmer(l.Leg, SplashPersonName.LastName(last), SplashPersonName.FirstName(first), l.BirthYear, team, l.Time?.Replace(',', '.'));
                }).ToList();
                r.Team = team;
                // Строка эстафеты принадлежит первому участнику — так же её кладут парсеры loglig.
                // Состава нет (команда не вышла на старт) — строка без пловца, как и там.
                var first = members.FirstOrDefault();
                file.Rows.Add(Row(r, first?.LastName ?? "", first?.FirstName ?? "", first?.BirthYear ?? 0, relay: true,
                    members.Count > 0 ? members : null, r.EntryName.Length > 0 ? r.EntryName : team));
            }
        }

        file.Notes.AddRange(notes.OrderBy(n => n.Key, StringComparer.Ordinal).Select(n => $"{n.Key} (строк: {n.Value})"));
        return file;
    }

    // Справочник Styles — английские ключи; эстафеты лежат под freestyle / individual_medley
    // с длиной «4X50» (так их кладут парсеры loglig, отдельных ключей эстафет в данных нет).
    private static string Style(SplashEvent ev, Action<string> note)
    {
        var s = ev.Stroke.ToLower(Ru);
        if (s.Contains("вольн")) return "freestyle";
        if (s.Contains("спин")) return "backstroke";
        if (s.Contains("брасс")) return "breaststroke";
        if (s.Contains("баттерфл")) return "butterfly";
        if (s.Contains("комплекс") || s.Contains("комбинир")) return "individual_medley";
        note($"неизвестный стиль «{ev.Stroke}» — ушёл как напечатан");
        return ev.Stroke;
    }

    /// <summary>
    /// Статус протокола → причина, по которой времени нет (<c>TimeFailNote</c>), и отметка в примечание.
    /// EXH — вне конкурса, время есть. WDR — снялся до старта (Брест 2016): для сайта это неявка,
    /// напечатанную отметку храним рядом. Null — статус незнаком.
    /// </summary>
    private static (string? FailNote, string? Mark)? StatusOf(string? printed) => printed switch
    {
        null => (null, null),
        "DSQ" or "DQ" => ("DQ", null),
        "DNS" => ("DNS", null),
        "DNF" => ("DNF", null),
        "WDR" => ("DNS", "WDR"),
        "EXH" => (null, "EXH"),
        _ => null,
    };

    private static string Gender(string printed, Action<string> note)
    {
        var s = printed.ToLower(Ru);
        if (s.Contains("смеш")) return "mixed";
        if (s.Contains("дев") || s.Contains("жен")) return "female";
        if (s.Contains("мальч") || s.Contains("юнош") || s.Contains("муж")) return "male";
        note($"неизвестный пол «{printed}» — ушёл как none");
        return "none";
    }

    private static string? Round(string? printed, Action<string> note)
    {
        if (string.IsNullOrWhiteSpace(printed)) return null;
        var s = printed.ToLower(Ru);
        if (s.Contains("предвар")) return "prelim";
        if (s.Contains("финал")) return "final";
        note($"неизвестный раунд «{printed}» — раунд пуст");
        return null;
    }

    /// <summary>
    /// Роль заплыва (<see cref="HeatTypes"/>) по напечатанному раунду. Переплыв — двое с одинаковым временем
    /// доплывают за последнюю дорожку в финал. Раунд у него тот же «Предварительный», поэтому отличает его
    /// только роль: без неё это вторая строка того же пловца в том же отборе за день. Места 1–2 в переплыве —
    /// не места дистанции, очков за них протокол не печатает.
    /// </summary>
    private static string? HeatType(string? printed, string? round) =>
        printed is not null && printed.ToLower(Ru).Contains("переплыв") ? HeatTypes.Extra : round;

    /// <summary>
    /// Возраст — по КАЛЕНДАРНОМУ году старта: так нарезаны группы в этих протоколах (Руза, декабрь
    /// 2026: группа «9 лет» — 2017 г.р.). У loglig возраст считается по году окончания сезона
    /// федерации (docs/season-boundary-rule.md) — там группы нарезаны по сезону. Принцип один:
    /// возраст обязан попадать в группу, напечатанную в протоколе.
    /// </summary>
    internal static int Age(DateOnly date, int birthYear) => birthYear > 0 ? date.Year - birthYear : 0;

    /// <summary>
    /// Отрезки через «;» — формат <c>Results.TimeSplit</c>. Отрезок берётся как напечатан, а где
    /// напечатан только нарастающий итог — разницей с предыдущей отсечкой. Не выходит хотя бы один —
    /// отсечки не пишем вовсе: половина отрезков хуже, чем ни одного.
    /// </summary>
    internal static string? Splits(SplashResultBase r)
    {
        if (r.Splits.Count == 0) return null;
        var laps = new List<string>(r.Splits.Count);
        int? previous = 0;
        foreach (var s in r.Splits)
        {
            var lap = s.Lap?.Replace(',', '.')
                ?? (s.LapCentis is int c ? SplashCellText.FormatCentis(c) : null)
                ?? (s.CumulativeCentis is int total && previous is int before && total > before ? SplashCellText.FormatCentis(total - before) : null);
            if (string.IsNullOrWhiteSpace(lap)) return null;
            laps.Add(lap);
            previous = s.CumulativeCentis;
        }
        return string.Join(';', laps);
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
