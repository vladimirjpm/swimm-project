namespace Swimm.Parsing.Parsers.SplashMeetManager;

// Сверка разобранного протокола (шаг 2 плана docs/plans/swim4you-parser-plan.md): счётчики и
// самопроверки по модели в памяти. Про базу и импорт не знает — на вход только SplashMeet.

/// <summary>Расхождение самопроверки: какая проверка, где (страница, дистанция, строка) и что не сошлось.</summary>
public sealed record SplashCheckFinding(string Check, int Page, int? EventNumber, string Row, string Message);

/// <summary>Отчёт сверки одного файла: счётчики, непонятые строки, замечания парсера, расхождения самопроверок.</summary>
public sealed class SplashMeetReport
{
    public string? SplashVersion { get; init; }
    public int? PoolLengthMeters { get; init; }
    public string? PlaceAndDates { get; init; }
    public int PageCount { get; init; }

    /// <summary>Записей дистанций (один номер с несколькими группами или раундами — несколько записей).</summary>
    public int Events { get; init; }

    public int Results { get; init; }
    public int Relays { get; init; }

    /// <summary>Отсечки личных результатов и эстафет вместе.</summary>
    public int Splits { get; init; }

    /// <summary>Строк в делёжах места — и с напечатанным номером, и без него.</summary>
    public int SharedPlaceRows { get; init; }

    /// <summary>Отметок рекорда серии («РС» / «RC»).</summary>
    public int SeriesRecords { get; init; }

    /// <summary>Сколько строк с каждым статусом вместо места: DSQ, DNS, EXH.</summary>
    public IReadOnlyDictionary<string, int> Statuses { get; init; } = new Dictionary<string, int>();

    /// <summary>Строки, которые парсер не понял (из <see cref="SplashMeet.Unparsed"/>).</summary>
    public IReadOnlyList<SplashNote> Unparsed { get; init; } = [];

    /// <summary>Замечания парсера (из <see cref="SplashMeet.Warnings"/>).</summary>
    public IReadOnlyList<SplashNote> Warnings { get; init; } = [];

    /// <summary>Расхождения самопроверок.</summary>
    public IReadOnlyList<SplashCheckFinding> Findings { get; init; } = [];

    public int StatusCount(string status) => Statuses.GetValueOrDefault(status);

    /// <summary>Непонятых строк нет и самопроверки сошлись. Замечания парсера чистоте не мешают — их читают глазами.</summary>
    public bool IsClean => Unparsed.Count == 0 && Findings.Count == 0;
}

/// <summary>
/// Самопроверки разбора. Каждая ловит свой вид ошибки парсера (или опечатку в самом протоколе):
/// уехавшую колонку, пропущенную строку, склеенные ячейки.
/// </summary>
public static class SplashMeetCheck
{
    /// <summary>В подвале не нашлась версия программы — возможно, это не Splash Meet Manager.</summary>
    public const string Version = "version";

    /// <summary>У дистанции нет длины или стиля.</summary>
    public const string EventHeader = "event-header";

    /// <summary>Время есть, а места и статуса нет.</summary>
    public const string TimeWithoutPlace = "time-without-place";

    /// <summary>Последняя отсечка не равна итоговому времени.</summary>
    public const string LastSplit = "last-split";

    /// <summary>У личного результата нет фамилии или команды.</summary>
    public const string NameOrTeam = "name-or-team";

    /// <summary>У эстафеты с временем участников не столько, сколько этапов.</summary>
    public const string RelayLegs = "relay-legs";

    /// <summary>Места в группе идут не подряд (делёж занимает столько номеров, сколько в нём строк).</summary>
    public const string PlaceOrder = "place-order";

    /// <summary>Название проверки для отчёта.</summary>
    public static string Title(string check) => check switch
    {
        Version => "в подвале нет версии Splash",
        EventHeader => "дистанция без длины или стиля",
        TimeWithoutPlace => "время без места и статуса",
        LastSplit => "последняя отсечка не равна результату",
        NameOrTeam => "результат без фамилии или команды",
        RelayLegs => "у эстафеты участников не столько, сколько этапов",
        PlaceOrder => "места в группе не подряд",
        _ => check,
    };

    public static SplashMeetReport Run(SplashMeet meet)
    {
        var findings = new List<SplashCheckFinding>();
        var statuses = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int results = 0, relays = 0, splits = 0, shared = 0, records = 0;

        if (meet.SplashVersion is null)
            findings.Add(new SplashCheckFinding(Version, 0, null, "", "в подвале страницы нет строки «Splash Meet Manager, …»"));

        foreach (var ev in meet.Events)
        {
            if (ev.DistanceMeters == 0 || ev.Stroke.Length == 0)
                findings.Add(new SplashCheckFinding(EventHeader, ev.FirstPage, ev.Number, EventLabel(ev),
                    $"длина {ev.DistanceMeters}, стиль «{ev.Stroke}»"));
            // Пустая дистанция — не ошибка: Руза 2026, эстафета 43 «9 лет» напечатана одной шапкой, без команд.

            results += ev.Results.Count;
            relays += ev.Relays.Count;
            records += ev.Results.Count(r => r.SeriesRecord) + ev.Relays.Count(r => r.SeriesRecord);

            var rows = ev.Results.Cast<SplashResultBase>().Concat(ev.Relays).ToList();
            foreach (var r in rows)
            {
                splits += r.Splits.Count;
                if (r.PlaceShared) shared++;
                if (r.Status is not null) statuses[r.Status] = statuses.GetValueOrDefault(r.Status) + 1;

                if (r.Time is not null && r.Place is null && r.Status is null)
                    findings.Add(new SplashCheckFinding(TimeWithoutPlace, r.Page, ev.Number, RowLabel(r), $"время {r.Time}"));

                // В файлах с отсечками-отрезками (Руза 2021/2022) у строк с пропущенным касанием итог пустой —
                // их парсер уже выписал в замечания, здесь сравнивать нечего.
                // У снятого и не доплывшего (DSQ, DNF) итога нет, а отсечки до схода напечатаны — тоже нечего.
                var unfinished = r.TimeCentis is null && r.Status is "DSQ" or "DNF";
                if (!unfinished && r.Splits.Count > 0 && r.Splits[^1].CumulativeCentis is int last && last != r.TimeCentis)
                    findings.Add(new SplashCheckFinding(LastSplit, r.Page, ev.Number, RowLabel(r),
                        $"отсечка {r.Splits[^1].DistanceMeters}m: {r.Splits[^1].Cumulative} ≠ результат {r.Time ?? "—"}"));
            }

            foreach (var r in ev.Results.Where(r => r.LastName.Length == 0 || r.Team.Length == 0))
                findings.Add(new SplashCheckFinding(NameOrTeam, r.Page, ev.Number, RowLabel(r),
                    $"фамилия «{r.LastName}», команда «{r.Team}»"));

            foreach (var r in ev.Relays.Where(r => r.Time is not null && r.Legs.Count != ev.RelayLegs))
                findings.Add(new SplashCheckFinding(RelayLegs, r.Page, ev.Number, RowLabel(r),
                    $"участников {r.Legs.Count}, этапов {ev.RelayLegs}"));

            // Места в группе идут подряд; делёж занимает столько номеров, сколько в нём строк (15. / — / 17.).
            foreach (var group in rows.Where(r => r.Place is not null).GroupBy(r => r.AgeSubgroup))
            {
                int expected = 1, previous = 0;
                foreach (var r in group)
                {
                    if (r.Place != previous && r.Place != expected)
                        findings.Add(new SplashCheckFinding(PlaceOrder, r.Page, ev.Number, RowLabel(r),
                            $"ждали место {expected}, стоит {r.Place}"));
                    previous = r.Place!.Value;
                    expected++;
                }
            }
        }

        return new SplashMeetReport
        {
            SplashVersion = meet.SplashVersion,
            PoolLengthMeters = meet.PoolLengthMeters,
            PlaceAndDates = meet.PlaceAndDates,
            PageCount = meet.PageCount,
            Events = meet.Events.Count,
            Results = results,
            Relays = relays,
            Splits = splits,
            SharedPlaceRows = shared,
            SeriesRecords = records,
            Statuses = statuses,
            Unparsed = meet.Unparsed,
            Warnings = meet.Warnings,
            Findings = findings,
        };
    }

    private static string EventLabel(SplashEvent ev) =>
        SplashPageReader.Squeeze($"Дистанция {ev.Number} {ev.Gender} {ev.DistanceMeters}m {ev.Stroke} {ev.AgeGroup}");

    /// <summary>Строка результата для человека: место или статус, кто, время.</summary>
    private static string RowLabel(SplashResultBase r)
    {
        var place = r.Status ?? (r.Place is int p ? $"{p}." : "—");
        var who = r switch
        {
            SplashResult x => x.FullName,
            SplashRelayResult x => x.EntryName,
            _ => "",
        };
        return SplashPageReader.Squeeze($"{place} {who} {r.Team} {r.Time}");
    }
}
