namespace Swimm.Parsing.Parsers.SplashMeetManager;

// Модель итогового протокола Splash Meet Manager в памяти (шаг 1 плана
// docs/plans/swim4you-parser-plan.md). К базе и к ParsedCompetition не привязана намеренно:
// приведение к общей модели импорта — шаг 3, после решений Влада из §6 плана.

/// <summary>Весь протокол: подвал страницы + дистанции + то, что парсер не понял.</summary>
public sealed class SplashMeet
{
    /// <summary>Версия программы из подвала («11.62141»).</summary>
    public string? SplashVersion { get; set; }

    /// <summary>Длина бассейна из подвала («…, 25 метров»), а если там её нет — по отсечкам.</summary>
    public int? PoolLengthMeters { get; set; }

    /// <summary>Верхняя строка подвала, левая ячейка: обычно бассейн («ЦВВС «Невская Волна» , 25 метров»).</summary>
    public string? Venue { get; set; }

    /// <summary>Вторая строка подвала, левая ячейка: обычно место и даты («г. Санкт-Петербург, 25-26 января 2020 г.»).</summary>
    public string? PlaceAndDates { get; set; }

    /// <summary>Система хронометража из подвала («OMEGA ARES 21»).</summary>
    public string? Timing { get; set; }

    public int PageCount { get; set; }

    public List<SplashEvent> Events { get; } = [];

    /// <summary>Строки, которые парсер не понял, — с текстом. Цель шага 2: ноль или каждая объяснена.</summary>
    public List<SplashNote> Unparsed { get; } = [];

    /// <summary>Строка разобрана, но что-то в ней не сошлось (неизвестная ячейка, место без делёжа…).</summary>
    public List<SplashNote> Warnings { get; } = [];
}

/// <summary>Замечание парсера: страница, текст строки и что с ней не так.</summary>
public sealed record SplashNote(int Page, string Text, string Reason);

/// <summary>
/// Дистанция («Дистанция 1  Девочки, 50m Баттерфляй  Девушки 11-12 лет»). Один номер дистанции может
/// дать несколько записей: отдельная шапка у каждой возрастной группы (2026) и у каждого раунда.
/// </summary>
public sealed class SplashEvent
{
    public int Number { get; init; }

    /// <summary>Как напечатано: «Девочки», «Мальчики», «Смешанный».</summary>
    public string Gender { get; init; } = "";

    /// <summary>Длина одного этапа: 50 у «50m» и у «4 x 50m».</summary>
    public int DistanceMeters { get; init; }

    /// <summary>Число этапов у эстафеты («4 x 50m» → 4); у личной дистанции — null.</summary>
    public int? RelayLegs { get; init; }

    public string Stroke { get; init; } = "";

    /// <summary>Возрастная группа из шапки дистанции, как напечатана.</summary>
    public string AgeGroup { get; init; } = "";

    public DateOnly? Date { get; set; }

    /// <summary>Время начала, если напечатано («10:00»).</summary>
    public string? StartTime { get; set; }

    /// <summary>Раунд, если напечатан: «Предварительный», «Финальный», «Предварительный (переплыв)».</summary>
    public string? Round { get; set; }

    /// <summary>Строка «Очки: AQUA 2025» над таблицей.</summary>
    public string? PointsSystem { get; set; }

    public int FirstPage { get; init; }

    /// <summary>Строки рекордов над таблицей («Mad Wave Challenge 12  33.61  …»).</summary>
    public List<SplashRecordLine> Records { get; } = [];

    public List<SplashResult> Results { get; } = [];

    public List<SplashRelayResult> Relays { get; } = [];

    public bool IsRelay => RelayLegs is not null;
}

/// <summary>Действующий рекорд, напечатанный над таблицей дистанции.</summary>
public sealed record SplashRecordLine(
    string Label, string Time, int? TimeCentis, string Holder, string? Code, string? Place, DateOnly? Date);

/// <summary>Общая часть строки результата: место, время, очки.</summary>
public abstract class SplashResultBase
{
    /// <summary>Место. У делёжа номер напечатан только у первого — остальным он проставлен отсюда же.</summary>
    public int? Place { get; set; }

    /// <summary>Место поделено: номера в строке не было, время совпало со строкой выше (или это та строка выше).</summary>
    public bool PlaceShared { get; set; }

    /// <summary>Вместо места: <c>DSQ</c>, <c>DNS</c>, <c>DNF</c>, <c>WDR</c> (снялся до старта), <c>EXH</c> (вне конкурса — время есть, места нет).</summary>
    public string? Status { get; set; }

    public string Team { get; set; } = "";

    /// <summary>Код региона («МОС», «СПБ», «KAZ»); с 2026 его нет — город стоит в названии команды.</summary>
    public string? RegionCode { get; set; }

    /// <summary>Время реакции на старте, секунды («+0,66» → 0.66).</summary>
    public decimal? ReactionTime { get; set; }

    /// <summary>Итоговое время как напечатано («1:10.25»).</summary>
    public string? Time { get; set; }

    /// <summary>Итоговое время в сотых секунды.</summary>
    public int? TimeCentis { get; set; }

    /// <summary>Очки серии (колонка «Очки» / «МВЧ» / «очки MCH»): «60,00» → 60.</summary>
    public decimal? Points { get; set; }

    /// <summary>Очки World Aquatics (колонка «Очки WA», 2025).</summary>
    public int? WaPoints { get; set; }

    /// <summary>Отбор в финал («Q»; «A», «R» — основной и запасной, 2015–2016).</summary>
    public string? Qualifier { get; set; }

    /// <summary>Возрастная группа из подзаголовка внутри дистанции («Девушки (9-10 лет)»).</summary>
    public string? AgeSubgroup { get; set; }

    /// <summary>Отметка «РС» — рекорд серии Mad Wave Challenge.</summary>
    public bool SeriesRecord { get; set; }

    /// <summary>Отсечки по порядку дистанции.</summary>
    public List<SplashSplit> Splits { get; } = [];

    public int Page { get; set; }
}

/// <summary>Личный результат.</summary>
public sealed class SplashResult : SplashResultBase
{
    /// <summary>«ФАМИЛИЯ Имя» как напечатано.</summary>
    public string FullName { get; set; } = "";

    /// <summary>Часть прописными буквами.</summary>
    public string LastName { get; set; } = "";

    public string FirstName { get; set; } = "";

    /// <summary>Год рождения — и когда напечатан только он, и когда полная дата.</summary>
    public int? BirthYear { get; set; }

    /// <summary>Полная дата рождения (печатается с 2025 года).</summary>
    public DateOnly? BirthDate { get; set; }

    /// <summary>Разряд, с которым пловец пришёл на старт (колонка после рождения).</summary>
    public string? EntryRank { get; set; }

    /// <summary>Норматив, на который проплыл в этом заплыве (колонка после времени).</summary>
    public string? AchievedRank { get; set; }
}

/// <summary>Результат эстафетной команды.</summary>
public sealed class SplashRelayResult : SplashResultBase
{
    /// <summary>Название заявки с номером команды, как напечатано («КСШОР №1 Тверь 1»).</summary>
    public string EntryName { get; set; } = "";

    /// <summary>Номер команды клуба — последняя цифра названия заявки.</summary>
    public int? TeamNumber { get; set; }

    /// <summary>
    /// Участники по этапам. В протоколе они стоят в две колонки; порядок этапов — сверху вниз
    /// по левой колонке, потом по правой (так же Splash раскладывает отсечки).
    /// </summary>
    public List<SplashRelayLeg> Legs { get; } = [];
}

/// <summary>Участник эстафеты.</summary>
public sealed record SplashRelayLeg(
    int Leg, string FullName, int? BirthYear, decimal? ReactionTime, string? Time, int? TimeCentis);

/// <summary>
/// Отсечка: метка дистанции, время нарастающим итогом и время отрезка. В файлах, где напечатаны
/// только отрезки, итог досчитан парсером; если отрезки не сходятся с результатом — итог пустой.
/// </summary>
public sealed record SplashSplit(
    int DistanceMeters, string? Cumulative, int? CumulativeCentis, string? Lap, int? LapCentis);
