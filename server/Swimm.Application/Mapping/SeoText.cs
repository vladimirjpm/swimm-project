using System.Globalization;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Тексты серверных заголовков страниц витрины (A10 шаг 2): <c>&lt;title&gt;</c>, описание,
/// canonical и <c>noindex</c>. Единственное место, где решается, что видит поисковик в голом
/// HTML, — до того, как страницу дорисует скрипт.
///
/// Правила (azure-deploy-plan.md A10):
/// <list type="bullet">
/// <item>имена пловцов и названия клубов — ивритские, английские только фоллбеком (правило имён);</item>
/// <item>год рождения в заголовок и описание НЕ выносим — это профиль ребёнка;</item>
/// <item>пловец «скрыт из поиска» — <c>noindex</c>, но страница та же (данные протокола не прячем, Р76);</item>
/// <item>пловец, о котором нельзя сказать наверняка, что ему 18 (<see cref="IsCertainlyAdult"/>), —
///   <c>noindex</c> и вне sitemap (решение Влада 14.10.2026 после ревью /privacy: страницы детей не
///   индексируются; соревнования и клубы, где их имена есть как в протоколе, — индексируются);</item>
/// <item>псевдоклуб и склеенный клуб — <c>noindex</c>: их нет в sitemap и
///   не должно быть в выдаче.</item>
/// </list>
/// Интерфейс сайта английский — значит, и обвязка текста английская; имена — данные.
/// </summary>
public static class SeoText
{
    public const string SiteName = "SwimHub";

    /// <summary>Длина описания, после которой поисковики всё равно режут сниппет.</summary>
    public const int MaxDescriptionLength = 160;

    public static string SwimmerName(SeoSwimmerFacts s) =>
        Join(s.FirstName, s.LastName) is { Length: > 0 } he ? he : Join(s.FirstNameEn, s.LastNameEn);

    public static string ClubName(string? name, string? nameEn) =>
        !string.IsNullOrWhiteSpace(name) ? name.Trim() : (nameEn ?? "").Trim();

    /// <summary>
    /// Совершеннолетний НАВЕРНЯКА: известен только год рождения, поэтому 18 исполнилось точно лишь
    /// с 1 января года, когда «по году» стало 19. Год неизвестен (0) — считаем ребёнком: ошибка в
    /// эту сторону стоит странице в выдаче, в обратную — профиля ребёнка в поиске. Это не
    /// <c>SeasonMath.AgeInSeason</c>: там спортивный возраст, здесь — возраст человека.
    /// </summary>
    public static bool IsCertainlyAdult(int birthYear, int currentYear) =>
        birthYear > 0 && currentYear - birthYear >= 19;

    /// <summary>Самый поздний год рождения, при котором пловец в <paramref name="currentYear"/> наверняка взрослый.</summary>
    public static int LatestAdultBirthYear(int currentYear) => currentYear - 19;

    public static SeoHead Swimmer(SeoSwimmerFacts s, int currentYear)
    {
        var name = SwimmerName(s);
        var club = ClubName(s.ClubName, s.ClubNameEn);
        var who = club.Length > 0 ? $"{name} ({club})" : name;
        var description = s.Swims > 0
            ? $"{who}: {Count(s.Swims, "swim")} at {Count(s.Competitions, "competition")}. " +
              "Personal bests by event, latest results and progress."
            : $"{who}: swimming results, personal bests and progress.";
        return new SeoHead(
            Title: $"{name} — swimming results · {SiteName}",
            Description: Clip(description),
            CanonicalPath: $"/swimmers/{s.Id}",
            NoIndex: s.HideFromSearch || !IsCertainlyAdult(s.BirthYear, currentYear));
    }

    public static SeoHead Club(SeoClubFacts c)
    {
        var name = ClubName(c.Name, c.NameEn);
        // Прежнее название — сразу после имени, до общего хвоста: описание режется по длине,
        // а по старому названию клуб ищут чаще, чем по словам «roster, medals».
        var formerly = ClubFormerNames.FormerlySentence(c.FormerNames ?? []);
        var lead = formerly.Length > 0 ? $" {formerly}" : "";
        var description = c.Swimmers > 0
            ? $"{name}: {Count(c.Swimmers, "swimmer")}.{lead} Club roster, medals, records and season bests."
            : formerly.Length > 0
                ? $"{name}.{lead} Club roster, results, medals and records."
                : $"{name}: club roster, results, medals and records.";
        return new SeoHead(
            Title: $"{name} — swimming club · {SiteName}",
            Description: Clip(description),
            // Склеенный клуб: canonical на того, в кого склеен, — страница-дубль не конкурирует в выдаче.
            CanonicalPath: $"/clubs/{c.MergedIntoId ?? c.Id}",
            NoIndex: c.IsPseudo || c.MergedIntoId != null);
    }

    /// <summary>
    /// Название с подзаголовком. Подзаголовок, который уже есть в названии («Х - 23/10/2026» и «Х»
    /// у дней многодневки), не повторяем.
    /// </summary>
    public static string CompetitionName(string name, string? subName) =>
        string.IsNullOrWhiteSpace(subName) || name.Contains(subName.Trim(), StringComparison.Ordinal)
            ? name.Trim() : $"{name.Trim()} — {subName.Trim()}";

    /// <summary>«day 1 of 3» для дня многодневного события; у однодневного — пусто.</summary>
    public static string DayLabel(SeoCompetitionFacts c) =>
        c is { Day: > 0, Days: > 1 } ? $"day {c.Day} of {c.Days}" : "";

    public static SeoHead Competition(SeoCompetitionFacts c)
    {
        var day = DayLabel(c);
        var dayPart = day.Length > 0 ? $", {day}" : "";
        var name = CompetitionName(c.Name, c.SubName) + dayPart;
        var when = string.IsNullOrWhiteSpace(c.Date) ? "" : $", {c.Date.Trim()}";
        // Курс одной подписью: «(25m pool)» / «(open water)» — у открытой воды бассейна нет.
        var pool = string.IsNullOrWhiteSpace(c.PoolType) ? "" : $" ({Constants.WaterKinds.Label(c.PoolType).ToLowerInvariant()})";
        var description = c.Swims > 0
            ? $"Results of {name}{when}{pool}: {Count(c.Swimmers, "swimmer")}, {Count(c.Swims, "swim")}. " +
              "Times, places, medals and club points."
            : $"{name}{when}{pool}: start list and results.";
        return new SeoHead(
            Title: $"{c.Name.Trim()}{(string.IsNullOrWhiteSpace(c.Date) ? "" : $" {c.Date.Trim()}")}{dayPart} — results · {SiteName}",
            Description: Clip(description),
            CanonicalPath: $"/competitions/{c.Id}",
            NoIndex: false);
    }

    // ── Страницы без сущности (Search Console 03.12.2026) ────────────────────────────────
    // 13 адресов «копия, канонический вариант не выбран»: у статичных страниц не было canonical,
    // и адрес с параметрами (`/records?tab=…`, `/season-best?…`) Google считал отдельной
    // страницей без указания на основную. Заголовки в html были рабочими («Records», «Help»).
    // Ключ — чистый путь без завершающего слэша; canonical — он же, без query.

    private static readonly Dictionary<string, (string Title, string Description)> StaticPages = new(StringComparer.Ordinal)
    {
        ["/"] = ($"{SiteName} — swimming results, records and personal bests",
            "Swimming competition results in Israel: times, places, medals, personal bests, records and season bests."),
        ["/competitions"] = ($"Swimming competitions — results · {SiteName}",
            "Results of swimming competitions in Israel: times, places, medals and club points."),
        // /results — «результаты по умолчанию» и адрес диплинков (?eventId=…&tab=swims&swimmerId=…):
        // query бесконечен, а содержимое то же, что у /competitions/{id}. Canonical без query
        // схлопывает все варианты в один адрес; в sitemap страницы нет — искать должны соревнование.
        ["/results"] = ($"Latest swimming results · {SiteName}",
            "Latest swimming competition results in Israel: times, places, medals and personal bests."),
        ["/records"] = ($"Swimming records by country · {SiteName}",
            "National, world and world junior swimming records: compare countries event by event."),
        ["/season-best"] = ($"Season bests — fastest swims of the season · {SiteName}",
            "Fastest swims of the season by event, age group and pool."),
        ["/normatives"] = ($"Swimming normatives — qualifying times by level · {SiteName}",
            "Qualifying times for swimming levels (MSMK, MS, KMS, adult and youth classes, masters) by stroke, distance and pool."),
        ["/about"] = ($"About · {SiteName}",
            $"What {SiteName} is: swimming results, personal bests, records and season bests in one place."),
        ["/privacy"] = ($"Privacy policy · {SiteName}",
            $"How {SiteName} collects, uses and protects personal data."),
        ["/terms"] = ($"Terms of use · {SiteName}", $"Terms of using {SiteName}."),
        ["/help/groups"] = ($"Groups — help · {SiteName}", $"How groups work on {SiteName}."),
    };

    /// <summary>Голова статичной страницы; null — такой страницы в списке нет.</summary>
    public static SeoHead? StaticHead(string path) =>
        StaticPages.TryGetValue(path, out var p) ? new SeoHead(p.Title, Clip(p.Description), path, false) : null;

    // ── Тело страницы в голом HTML (Search Console 01.11.2026) ───────────────────────────
    // Зачем: ссылки между страницами были только в скрипте, краулер знал адреса лишь по
    // sitemap и откладывал их («обнаружена, не проиндексирована»). Тело собирается только для
    // индексируемых страниц; пловцы в ссылках — только индексируемые (их отбирает репозиторий),
    // поэтому имён детей в серверном HTML нет. Заголовки разделов — английские, как интерфейс.

    /// <summary>Пределы списков: страница остаётся страницей, а не дампом базы.</summary>
    public const int MaxSwimmerLinks = 300;
    public const int MaxCompetitionLinks = 100;
    public const int HomeLatestCompetitions = 12;

    public static SeoBody SwimmerBody(SeoSwimmerFacts s, SeoHead head, SeoSwimmerLinks links,
        IReadOnlyList<SeoSwim>? swims = null)
    {
        var sections = new List<SeoSection>();
        if (links.Club is { } club)
            sections.Add(new SeoSection("Club", [ClubLink(club)]));
        sections.Add(Section("Competitions", NewestFirst(links.Competitions).Select(CompetitionLink), MaxCompetitionLinks));
        return new SeoBody(SwimmerName(s), head.Description, sections, Tables(PersonalBests(swims ?? [])),
            SwimmerSummary(links, swims ?? []));
    }

    // ── Факты строкой (ИИ-поиск, 25.12.2026) ─────────────────────────────────────────────
    // ИИ-агент цитирует прочитанный текст, а таблицу пересказывает хуже. Вторая строка тела —
    // то, что уже посчитано для таблиц и ссылок, одним предложением. Имён пловцов в ней нет.

    private static string? Latest(IEnumerable<SeoCompetitionRef> competitions) =>
        NewestFirst(competitions).FirstOrDefault() is { } c
            ? $"Latest competition: {CompetitionName(c.Name, c.SubName)}{(string.IsNullOrWhiteSpace(c.Date) ? "" : $", {c.Date.Trim()}")}."
            : null;

    private static string? Summary(params string?[] parts) =>
        string.Join(' ', parts.Where(p => !string.IsNullOrWhiteSpace(p))) is { Length: > 0 } text ? text : null;

    public static string? SwimmerSummary(SeoSwimmerLinks links, IReadOnlyList<SeoSwim> swims)
    {
        var events = swims.Select(s => (s.Style, s.Distance)).Distinct().Count();
        var years = swims.Select(s => s.Date.Year).Distinct().OrderBy(y => y).ToList();
        return Summary(
            events > 0 ? $"Personal bests in {Count(events, "event")}." : null,
            years.Count == 0 ? null
                : years.Count == 1 ? $"Results on record: {years[0]}." : $"Results on record: {years[0]}–{years[^1]}.",
            Latest(links.Competitions));
    }

    public static string? ClubSummary(SeoClubLinks links) => Summary(
        links.Competitions.Count > 0 ? $"Results at {Count(links.Competitions.Count, "competition")}." : null,
        Latest(links.Competitions));

    /// <summary>Сколько клубов и дисциплин, и первые три клуба зачёта — из уже собранной таблицы.</summary>
    public static string? CompetitionSummary(SeoCompetitionLinks links, SeoProgramme? programme, SeoTable? standings)
    {
        var events = programme?.Events.Count ?? 0;
        var points = standings is null ? -1 : standings.Headers.ToList().IndexOf("Points");
        var top = points < 0 ? [] : standings!.Rows.Take(3).Select(r => $"{r[1].Text} ({r[points].Text})").ToList();
        return Summary(
            links.Clubs.Count > 0 ? $"{Count(links.Clubs.Count, "club")}." : null,
            events > 0 ? $"{Count(events, "event")} in the programme." : null,
            top.Count > 0 ? $"Top clubs by points: {string.Join(", ", top)}." : null);
    }

    // ── schema.org (ИИ-поиск, 25.12.2026) ────────────────────────────────────────────────
    // JSON-LD в голове: по нему робот узнаёт, ЧТО это за страница (человек, клуб, старт), а не
    // угадывает по тексту. Только у индексируемых страниц. «url» — путь от корня, хост
    // подставляет SeoPages. Года рождения и прочего сверх видимого текста страницы здесь нет.

    private static Dictionary<string, object> Schema(string type, string name, string path, string description) => new()
    {
        ["@context"] = "https://schema.org", ["@type"] = type, ["name"] = name, ["url"] = path,
        ["description"] = description,
    };

    /// <summary>
    /// Что на сайте можно ДЕЛАТЬ, а не только смотреть (25.12.2026): ИИ-агент рекомендует сайт под
    /// задачу человека («куда сложить видео заплывов», «как вести группу»), и узнать о таких
    /// возможностях ему больше неоткуда — они за входом и в скрипте. Формулировки — по блоку
    /// «Что умеет сайт» главной (home-about-copy.ts) и справке групп; обещать лишнего нельзя.
    /// Тот же текст — в <c>client/public/llms.txt</c>: меняешь здесь — поменяй и там.
    /// </summary>
    public const string Features =
        "Besides results, SwimHub lets parents, swimmers and coaches do things after signing in. " +
        "Attach a video to any swim by pasting a YouTube or Google Photos link, so each video stays next to its result. " +
        "Get a ready-made YouTube cover with the swimmer's name, event and time, and a poster with all of a swimmer's results from one competition. " +
        "Keep a personal Favorites list of swimmers and clubs. " +
        "Create a group for a club, a training camp or a coach's squad: a shared list of swimmers, a training schedule, " +
        "\"going / not going\" replies, lanes by level, training times, and photos and videos shared with the group.";

    public static Dictionary<string, object> SiteSchema() =>
        Schema("WebSite", SiteName, "/", $"{StaticPages["/"].Description} {Features}");

    /// <summary><c>/about</c> в голом HTML: что это за сайт и что на нём можно делать.</summary>
    public static SeoBody AboutBody() =>
        new($"About {SiteName}", $"{SiteName} is a website with {char.ToLowerInvariant(StaticPages["/"].Description[0])}{StaticPages["/"].Description[1..]}",
            [], Summary: Features);

    public static Dictionary<string, object> SwimmerSchema(SeoSwimmerFacts s, SeoHead head, SeoClubRef? club)
    {
        var name = SwimmerName(s);
        var schema = Schema("Person", name, head.CanonicalPath, head.Description);
        if (Join(s.FirstNameEn, s.LastNameEn) is { Length: > 0 } latin && latin != name)
            schema["alternateName"] = latin;
        if (club is not null) schema["memberOf"] = ClubRefSchema(club);
        return schema;
    }

    private static Dictionary<string, object> ClubRefSchema(SeoClubRef club) => new()
    {
        ["@type"] = "SportsOrganization", ["name"] = ClubName(club.Name, club.NameEn), ["url"] = $"/clubs/{club.Id}",
    };

    public static Dictionary<string, object> ClubSchema(SeoClubFacts c, SeoHead head)
    {
        var name = ClubName(c.Name, c.NameEn);
        var schema = Schema("SportsOrganization", name, head.CanonicalPath, head.Description);
        schema["sport"] = "Swimming";
        if (c.NameEn?.Trim() is { Length: > 0 } latin && latin != name)
            schema["alternateName"] = latin;
        return schema;
    }

    public static Dictionary<string, object> CompetitionSchema(SeoCompetitionFacts c, SeoHead head)
    {
        var day = DayLabel(c);
        var schema = Schema("SportsEvent", CompetitionName(c.Name, c.SubName) + (day.Length > 0 ? $", {day}" : ""),
            head.CanonicalPath, head.Description);
        schema["sport"] = "Swimming";
        if (ParseCompetitionDate(c.Date) is { } date)
            schema["startDate"] = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return schema;
    }

    // ── Содержимое страницы (Search Console 03.12.2026) ──────────────────────────────────
    // «Просканирована, но не проиндексирована»: тело из одних ссылок у всех пловцов одинаковое.
    // Таблицы — то, чем страница отличается от соседних, и то, что на ней ищут.

    private static readonly string[] StyleOrder =
        ["freestyle", "backstroke", "breaststroke", "butterfly", "individual_medley", "free_relay", "medley_relay"];

    private static string StyleLabel(string style) => style switch
    {
        "individual_medley" => "individual medley",
        "free_relay" => "freestyle relay",
        "medley_relay" => "medley relay",
        _ => style.Replace('_', ' ').Trim(),
    };

    /// <summary>«100» → «100m», «4X200» → «4×200m»; нечисловое («כללי») — как есть.</summary>
    private static string DistanceLabel(string distance)
    {
        var d = distance.Trim().Replace('X', '×').Replace('x', '×');
        return d.Length > 0 && char.IsDigit(d[^1]) ? d + "m" : d;
    }

    /// <summary>
    /// «100m freestyle», «4×200m freestyle relay». Эстафета в базе бывает и со стилем самого
    /// плавания (freestyle + «4X100») — тогда слово relay дописывается по дистанции.
    /// </summary>
    public static string EventName(string style, string distance)
    {
        var label = DistanceLabel(distance);
        // Комбинированная эстафета в справочнике рекордов записана стилем individual_medley.
        var name = $"{label} {(label.Contains('×') && style == "individual_medley" ? "medley" : StyleLabel(style))}".Trim();
        return name.Contains('×') && !name.EndsWith("relay", StringComparison.Ordinal) ? name + " relay" : name;
    }

    /// <summary>Порядок дисциплин: стиль как в программе, внутри — по метрам (эстафета — по общей длине).</summary>
    private static (int Style, int Meters, string Distance) EventOrder(string style, string distance)
    {
        var at = Array.IndexOf(StyleOrder, style);
        var meters = distance.Split('X', 'x', '×')
            .Select(p => int.TryParse(p.Trim().TrimEnd('m'), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .Aggregate(1, (a, b) => a * b);
        return (at < 0 ? StyleOrder.Length : at, meters, distance);
    }

    /// <summary>
    /// Личные рекорды: лучшее время в каждой дисциплине и бассейне (25 и 50 м — разные рекорды).
    /// При равном времени — более ранний старт: рекорд установлен тогда. null — заплывов нет.
    /// </summary>
    public static SeoTable? PersonalBests(IReadOnlyList<SeoSwim> swims)
    {
        var rows = swims
            .GroupBy(s => (s.Style, s.Distance, s.PoolType))
            .Select(g => g.OrderBy(s => s.TimeMs).ThenBy(s => s.Date).ThenBy(s => s.Competition.Id).First())
            .OrderBy(s => EventOrder(s.Style, s.Distance)).ThenBy(s => s.PoolType, StringComparer.Ordinal)
            .Select(s => (IReadOnlyList<SeoCell>)
            [
                new(EventName(s.Style, s.Distance)),
                new(Constants.WaterKinds.IsOpenWaterCourse(s.PoolType) ? "Open water" : s.PoolType),
                new(SwimTime.FormatMs(s.TimeMs)),
                new(s.Date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)),
                new(CompetitionName(s.Competition.Name, s.Competition.SubName), $"/competitions/{s.Competition.Id}"),
            ])
            .ToList();
        return rows.Count == 0 ? null
            : new SeoTable("Personal bests", ["Event", "Pool", "Time", "Date", "Competition"], rows);
    }

    private static string GenderLabel(string gender) => gender switch
    {
        "female" => "Women", "male" => "Men", "mixed" => "Mixed", _ => "",
    };

    private static int GenderOrder(string gender) => gender switch { "female" => 0, "male" => 1, "mixed" => 2, _ => 3 };

    /// <summary>
    /// Программа соревнования: дисциплина, пол, число заплывов и лучшее время. Имён нет — таблица
    /// одинаково годится взрослому и детскому старту. null — результатов нет.
    /// </summary>
    public static SeoTable? Programme(IReadOnlyList<SeoEventRow> events)
    {
        var rows = events
            .OrderBy(e => EventOrder(e.Style, e.Distance)).ThenBy(e => GenderOrder(e.Gender))
            .Select(e => (IReadOnlyList<SeoCell>)
            [
                new(EventName(e.Style, e.Distance)),
                new(GenderLabel(e.Gender)),
                new(e.Swims.ToString("N0", CultureInfo.InvariantCulture)),
                new(SwimTime.FormatMs(e.FastestMs)),
            ])
            .ToList();
        return rows.Count == 0 ? null : new SeoTable("Events", ["Event", "Gender", "Swims", "Fastest time"], rows);
    }

    // ── Страницы дисциплин рекордов (Search Console 03.12.2026) ──────────────────────────
    // 13 «копий без канонического варианта» — это /records?stroke=…: одна голова и пустое тело
    // на все дисциплины. Дисциплина — отдельная страница под запрос «рекорд страны на 200 м
    // вольным»: свой заголовок, canonical на себя, рейтинг стран в теле, адрес в sitemap.

    /// <summary>Страна, чей рекорд выносится в описание страницы (на витрине её строка подсвечена).</summary>
    public const string HomeRegion = "ISR";

    /// <summary>
    /// Адрес страницы дисциплины — он же canonical. Порядок параметров как у клиентского
    /// `routes.records`; страны (`country`) в нём нет: она только подсвечивает строку.
    /// </summary>
    public static string DisciplinePath(SeoDiscipline d) =>
        $"/records?stroke={Uri.EscapeDataString(d.Style)}&distance={Uri.EscapeDataString(d.Distance)}" +
        $"&gender={Uri.EscapeDataString(d.Gender)}&pool={Uri.EscapeDataString(d.PoolType)}";

    private static string GenderWord(string gender) => gender switch
    {
        "female" => "women", "male" => "men", "mixed" => "mixed", _ => gender,
    };

    /// <summary>«200m freestyle men, 50m pool».</summary>
    public static string DisciplineName(SeoDiscipline d) =>
        $"{EventName(d.Style, d.Distance)} {GenderWord(d.Gender)}, {d.PoolType} pool";

    public static IEnumerable<SeoDiscipline> OrderDisciplines(IEnumerable<SeoDiscipline> disciplines) =>
        disciplines.OrderBy(d => d.PoolType == "50m" ? 0 : 1).ThenBy(d => GenderOrder(d.Gender))
            .ThenBy(d => EventOrder(d.Style, d.Distance));

    private static string CountryLabel(SeoRecordRow r) =>
        string.IsNullOrWhiteSpace(r.CountryName) ? r.RegionCode : $"{r.CountryName.Trim()} ({r.RegionCode})";

    /// <summary>Отставание от мирового: «+1.23», «−0.65» (быстрее мирового — находка сторожа), «0.00».</summary>
    private static string BehindLabel(int? ms) => ms switch
    {
        null => "",
        0 => "0.00",
        > 0 => "+" + SwimTime.FormatMs(ms),
        _ => "−" + SwimTime.FormatMs(-ms.Value),
    };

    /// <summary>
    /// « (Имя)» для описания страницы. Состав эстафеты и прочие длинные строки в описание не идут —
    /// оно режется на 160 знаках, и хвост съел бы место Израиля; в таблице имя есть целиком.
    /// </summary>
    /// <summary>
    /// Держатель для таблицы: ивритское имя первым (правило имён), латинское — в скобках, по нему
    /// тоже ищут, и так же имя написано на самой странице. У состава эстафеты латиница не
    /// дублируется: восемь имён в ячейке не читаются. Иврита нет — имя как в рейтинге.
    /// </summary>
    public static string HolderLabel(SeoRecordRow r) => HolderLabel(r.HolderName, r.HolderNameLocal);

    public static string HolderLabel(string? holderLatin, string? holderLocal)
    {
        var latin = (holderLatin ?? "").Trim();
        var local = (holderLocal ?? "").Trim();
        if (local.Length == 0) return latin;
        return latin.Length == 0 || latin == local || local.Contains(',') || HolderLatinName.HasHebrew(latin)
            ? local : $"{local} ({latin})";
    }

    /// <summary>Держатель для описания: одно имя, ивритское если есть.</summary>
    private static string? HolderShort(SeoRecordRow r) =>
        string.IsNullOrWhiteSpace(r.HolderNameLocal) ? r.HolderName : r.HolderNameLocal;

    private static string HolderNote(string? holder) =>
        holder?.Trim() is { Length: > 0 and <= 30 } name ? $" ({name})" : "";

    public static SeoHead RecordsDiscipline(SeoDiscipline d, SeoRecordRanking ranking)
    {
        var name = DisciplineName(d);
        var countries = ranking.Rows.Count == 1 ? "1 country" : $"{ranking.Rows.Count} countries";
        var home = ranking.Rows.FirstOrDefault(r => r.RegionCode == HomeRegion);
        string Describe(bool worldHolder, bool homeHolder)
        {
            var text = $"{name}: national records of {countries}.";
            if (!string.IsNullOrWhiteSpace(ranking.WorldTime))
                text += $" World record {ranking.WorldTime.Trim()}{(worldHolder ? HolderNote(ranking.WorldHolder) : "")}.";
            if (home is not null)
                text += $" Israel: {home.Time.Trim()}{(homeHolder ? HolderNote(HolderShort(home)) : "")}, rank {home.Rank}.";
            return text;
        }
        // Не влезло в сниппет — жертвуем именами (сначала мировым), а не местом Израиля в хвосте.
        var description = new[] { Describe(true, true), Describe(false, true), Describe(false, false) }
            .FirstOrDefault(t => t.Length <= MaxDescriptionLength) ?? Describe(false, false);
        return new SeoHead(
            Title: $"{name} — national records ranking · {SiteName}",
            Description: Clip(description),
            CanonicalPath: DisciplinePath(d),
            NoIndex: false);
    }

    /// <summary>
    /// Тело страницы дисциплины: рейтинг стран с держателями рекордов,
    /// та же дисциплина в другом бассейне и у другого пола, остальные дисциплины того же разреза.
    /// </summary>
    public static SeoBody RecordsDisciplineBody(SeoDiscipline d, SeoHead head, SeoRecordRanking ranking,
        IReadOnlyList<SeoDiscipline> all)
    {
        var rows = ranking.Rows
            .Select(r => (IReadOnlyList<SeoCell>)
            [
                new(r.Rank.ToString(CultureInfo.InvariantCulture)),
                new(CountryLabel(r)),
                new(HolderLabel(r)),
                // Помеченная запись видна как есть, с пометкой — время из справочника мы не прячем.
                new(r.IssueReason != null ? $"{r.Time.Trim()} (under review)" : r.Time.Trim()),
                new((r.RecordDate ?? "").Trim()),
                new(BehindLabel(r.BehindWorldMs)),
            ])
            .ToList();
        var table = rows.Count == 0 ? null
            : new SeoTable("National records", ["Rank", "Country", "Holder", "Time", "Date", "Behind world record"], rows);

        var sameEvent = OrderDisciplines(all.Where(x => x != d && x.Style == d.Style && x.Distance == d.Distance))
            .Select(x => new SeoLink(DisciplinePath(x), DisciplineName(x))).ToList();
        var sameCut = OrderDisciplines(all.Where(x => x != d && x.Gender == d.Gender && x.PoolType == d.PoolType))
            .Select(x => new SeoLink(DisciplinePath(x), EventName(x.Style, x.Distance))).ToList();
        return new SeoBody(DisciplineName(d), head.Description,
        [
            new SeoSection("Same event", sameEvent),
            new SeoSection($"More events: {GenderWord(d.Gender)}, {d.PoolType} pool", sameCut),
        ], Tables(table));
    }

    /// <summary>
    /// `/records` — все дисциплины ссылками, по бассейну и полу: отсюда краулер доходит до каждой.
    /// Первым разделом — индексируемые пары стран H2H.
    /// </summary>
    public static SeoBody RecordsBody(IReadOnlyList<SeoDiscipline> all, IReadOnlyList<SeoComparePairRef>? pairs = null) =>
        new("Swimming records by country", StaticHead("/records")!.Description,
            OrderDisciplines(all)
                .GroupBy(d => (d.PoolType, d.Gender))
                .Select(g => new SeoSection($"{char.ToUpperInvariant(GenderWord(g.Key.Gender)[0])}{GenderWord(g.Key.Gender)[1..]}, {g.Key.PoolType} pool",
                    g.Select(d => new SeoLink(DisciplinePath(d), EventName(d.Style, d.Distance))).ToList()))
                .Prepend(Section("Head-to-head: national records of two countries", PairLinks(pairs ?? []), MaxPairLinks))
                .Where(s => s.Links.Count > 0)
                .ToList());

    // ── Страницы пар стран H2H (25.12.2026) ──────────────────────────────────────────────
    // Пара стран — отдельная страница под запрос «Israel vs Greece swimming records»: свой
    // заголовок, canonical на себя, счёт и таблица сравнения в теле. Пар — десятки тысяч, и
    // почти у всех десятки общих дисциплин (на 25.12.2026: 212 стран, 22 353 пары, у 16 678 —
    // от 30 общих), поэтому одного порога мало: в индекс идут пары с Израилем и пары стран,
    // чьи пловцы держат мировые рекорды. Остальные открываются с тем же содержимым, но noindex.
    // Ослабить отбор — только в IsPairCandidate / MinComparedForIndex.

    /// <summary>Сколько общих дисциплин нужно паре, чтобы страница не была пустышкой.</summary>
    public const int MinComparedForIndex = 30;

    public const int MaxPairLinks = 400;

    /// <summary>
    /// Пара из адреса в каноническом порядке: Израиль первым (сайт израильский, так пару и ищут),
    /// иначе по алфавиту кодов. null — код не alpha-3 или страны совпали.
    /// </summary>
    public static SeoCountryPair? Pair(string? a, string? b)
    {
        static string? Code(string? s) =>
            s?.Trim().ToUpperInvariant() is { Length: 3 } c && c.All(ch => ch is >= 'A' and <= 'Z') ? c : null;
        if (Code(a) is not { } x || Code(b) is not { } y || x == y) return null;
        if (y == HomeRegion || (x != HomeRegion && string.CompareOrdinal(y, x) < 0)) (x, y) = (y, x);
        return new SeoCountryPair(x, y);
    }

    /// <summary>Пара, которую стоит считать: с Израилем или двух стран — держателей мировых рекордов.</summary>
    public static bool IsPairCandidate(SeoCountryPair pair, IReadOnlySet<string> worldRecordNations) =>
        pair.A == HomeRegion || pair.B == HomeRegion
        || (worldRecordNations.Contains(pair.A) && worldRecordNations.Contains(pair.B));

    public static bool IsIndexablePair(SeoCountryPair pair, int compared, IReadOnlySet<string> worldRecordNations) =>
        compared >= MinComparedForIndex && IsPairCandidate(pair, worldRecordNations);

    /// <summary>Адрес страницы пары — он же canonical; порядок параметров как у клиентского `routes.records`.</summary>
    public static string ComparePath(SeoCountryPair pair) => $"/records?tab=h2h&a={pair.A}&b={pair.B}";

    private static string Country(string? name, string code) => string.IsNullOrWhiteSpace(name) ? code : name.Trim();

    public static string PairName(SeoCountryPair pair, string? nameA, string? nameB) =>
        $"{Country(nameA, pair.A)} vs {Country(nameB, pair.B)}";

    private static IEnumerable<SeoLink> PairLinks(IEnumerable<SeoComparePairRef> pairs) =>
        pairs.OrderByDescending(p => p.Compared).ThenBy(p => p.Pair.A, StringComparer.Ordinal).ThenBy(p => p.Pair.B, StringComparer.Ordinal)
            .Select(p => new SeoLink(ComparePath(p.Pair), PairName(p.Pair, p.NameA, p.NameB), Count(p.Compared, "event")));

    public static SeoHead RecordsCompare(SeoRecordCompare c, bool indexable)
    {
        var (a, b) = (Country(c.NameA, c.Pair.A), Country(c.NameB, c.Pair.B));
        var tied = c.Ties > 0 ? $", {c.Ties} tied" : "";
        return new SeoHead(
            Title: $"{a} vs {b} — national swimming records head to head · {SiteName}",
            Description: Clip($"{a} vs {b}: national swimming records compared in {Count(c.Compared, "event")}. " +
                              $"{a} is faster in {c.WinsA}, {b} in {c.WinsB}{tied}."),
            CanonicalPath: ComparePath(c.Pair),
            NoIndex: !indexable);
    }

    /// <summary>
    /// Тело страницы пары: счёт строкой, таблица на каждый разрез «пол × бассейн» (длинная вода
    /// первой) и ссылки на другие пары каждой из стран. Дисциплина без рекорда у одной стороны
    /// остаётся строкой с прочерком и в счёт не идёт — как на экране.
    /// </summary>
    public static SeoBody RecordsCompareBody(SeoRecordCompare c, SeoHead head, IReadOnlyList<SeoComparePairRef> pairs)
    {
        var (a, b) = (Country(c.NameA, c.Pair.A), Country(c.NameB, c.Pair.B));
        static string Time(SeoCompareSide? s) => s is null ? "—" : s.IssueReason != null ? $"{s.Time.Trim()} (under review)" : s.Time.Trim();
        static string Text(string? s) => (s ?? "").Trim();

        var tables = c.Rows
            .GroupBy(r => (r.PoolType, r.Gender))
            .OrderBy(g => g.Key.PoolType == "50m" ? 0 : 1).ThenBy(g => GenderOrder(g.Key.Gender))
            .Select(g => new SeoTable(
                $"{GenderLabel(g.Key.Gender)}, {g.Key.PoolType} pool",
                ["Event", a, $"{a} holder", $"{a} date", b, $"{b} holder", $"{b} date", "Faster", "Gap"],
                g.OrderBy(r => EventOrder(r.Style, r.Distance))
                    .Select(r => (IReadOnlyList<SeoCell>)
                    [
                        new(EventName(r.Style, r.Distance), DisciplinePath(new SeoDiscipline(r.Style, r.Distance, r.Gender, r.PoolType))),
                        new(Time(r.A)), new(Text(r.A?.Holder)), new(Text(r.A?.RecordDate)),
                        new(Time(r.B)), new(Text(r.B?.Holder)), new(Text(r.B?.RecordDate)),
                        new(r.Outcome switch { "a" => a, "b" => b, "tie" => "Tie", _ => "" }),
                        new(r.DeltaMs is { } ms ? SwimTime.FormatMs(ms) : ""),
                    ])
                    .ToList()))
            .ToArray();

        SeoSection Others(string code, string name) => Section($"{name} vs other countries",
            PairLinks(pairs.Where(p => p.Pair != c.Pair && (p.Pair.A == code || p.Pair.B == code))), 60);

        return new SeoBody($"{a} vs {b} — national swimming records head to head", head.Description,
            [Others(c.Pair.A, a), Others(c.Pair.B, b)],
            Tables(tables),
            "Only events where both countries have a record count towards the score. " +
            "Records in a 25m pool and in a 50m pool are separate.");
    }

    private static IReadOnlyList<SeoTable>? Tables(params SeoTable?[] tables) =>
        tables.OfType<SeoTable>().ToList() is { Count: > 0 } list ? list : null;

    public static SeoBody ClubBody(SeoClubFacts c, SeoHead head, SeoClubLinks links) =>
        new(ClubName(c.Name, c.NameEn), head.Description,
        [
            Section("Swimmers", ByText(links.Swimmers.Select(SwimmerLink)), MaxSwimmerLinks),
            Section("Recent competitions", NewestFirst(links.Competitions).Select(CompetitionLink), MaxCompetitionLinks),
        ], Summary: ClubSummary(links));

    /// <summary>
    /// Клубный зачёт: очки по протокольным местам, порядок — очки, затем медали. Равные очки и
    /// медали — одно место. Клуб без очков и без медалей в таблицу не идёт (он есть в разделе
    /// Clubs). Ссылка — только на клуб со своей страницей (<paramref name="linkable"/>).
    /// Ненаградное соревнование — без колонок медалей; очков нет ни у кого — таблица медалей.
    /// </summary>
    public static SeoTable? ClubStandings(SeoStandings? standings, IReadOnlySet<int> linkable)
    {
        if (standings is null) return null;
        var medals = standings.HasAwards;
        var rows = standings.Rows
            .Where(r => r.Points > 0 || (medals && r.Gold + r.Silver + r.Bronze > 0))
            .OrderByDescending(r => r.Points)
            .ThenByDescending(r => r.Gold).ThenByDescending(r => r.Silver).ThenByDescending(r => r.Bronze)
            .ThenBy(r => r.Name, StringComparer.Ordinal)
            .ToList();
        if (rows.Count == 0) return null;
        var points = rows.Any(r => r.Points > 0);

        static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
        (int, int, int, int) Key(SeoClubStanding r) => (r.Points, medals ? r.Gold : 0, medals ? r.Silver : 0, medals ? r.Bronze : 0);

        var table = new List<IReadOnlyList<SeoCell>>(rows.Count);
        var rank = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (i == 0 || Key(r) != Key(rows[i - 1])) rank = i + 1;
            var cells = new List<SeoCell> { new(N(rank)), new(r.Name, linkable.Contains(r.ClubId) ? $"/clubs/{r.ClubId}" : null) };
            if (points) cells.Add(new(N(r.Points)));
            if (medals) cells.AddRange([new(N(r.Gold)), new(N(r.Silver)), new(N(r.Bronze))]);
            cells.Add(new(N(r.Swimmers)));
            table.Add(cells);
        }

        var headers = new List<string> { "Rank", "Club" };
        if (points) headers.Add("Points");
        if (medals) headers.AddRange(["Gold", "Silver", "Bronze"]);
        headers.Add("Swimmers");
        var title = !points ? "Medal table" : standings.Unofficial ? "Club standings (unofficial)" : "Club standings";
        return new SeoTable(title, headers, table);
    }

    public static SeoBody CompetitionBody(SeoCompetitionFacts c, SeoHead head, SeoCompetitionLinks links,
        SeoProgramme? programme = null, SeoStandings? standings = null)
    {
        var swimmersByClub = (programme?.Clubs ?? []).ToDictionary(x => x.ClubId, x => x.Swimmers);
        SeoLink Club(SeoClubRef club) => swimmersByClub.TryGetValue(club.Id, out var n) && n > 0
            ? ClubLink(club) with { Note = Count(n, "swimmer") } : ClubLink(club);
        var day = DayLabel(c);
        var heading = CompetitionName(c.Name, c.SubName);
        if (day.Length > 0)
            heading += $" — {char.ToUpperInvariant(day[0])}{day[1..]}{(string.IsNullOrWhiteSpace(c.Date) ? "" : $", {c.Date.Trim()}")}";
        var clubStandings = ClubStandings(standings, links.Clubs.Select(x => x.Id).ToHashSet());
        return new(heading, head.Description,
        [
            Section("Clubs", ByText(links.Clubs.Select(Club)), int.MaxValue),
            Section("Swimmers", ByText(links.Swimmers.Select(SwimmerLink)), MaxSwimmerLinks),
        ], Tables(clubStandings, Programme(programme?.Events ?? [])),
            CompetitionSummary(links, programme, clubStandings));
    }

    /// <summary><c>/competitions</c> — все соревнования, новые сверху.</summary>
    public static SeoBody CompetitionsBody(IReadOnlyList<SeoCompetitionRef> competitions) =>
        new("Swimming competitions", "Competition results: times, places, medals and club points.",
            [Section("Competitions", NewestFirst(competitions).Select(CompetitionLink), int.MaxValue)]);

    /// <summary>Главная — последние соревнования; остальные — по ссылке на <c>/competitions</c>.</summary>
    public static SeoBody HomeBody(IReadOnlyList<SeoCompetitionRef> competitions) =>
        new(SiteName, "Swimming results, personal bests, records and season bests.",
            [new SeoSection("Latest competitions",
                NewestFirst(competitions).Take(HomeLatestCompetitions).Select(CompetitionLink).ToList())],
            Summary: Features);

    /// <summary>Дата соревнования из базы (dd/MM/yyyy); null — не разобрать.</summary>
    public static DateOnly? ParseCompetitionDate(string? date) =>
        DateOnly.TryParseExact(date?.Trim(), "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : null;

    private static IEnumerable<SeoCompetitionRef> NewestFirst(IEnumerable<SeoCompetitionRef> competitions) =>
        competitions.OrderByDescending(c => ParseCompetitionDate(c.Date) ?? DateOnly.MinValue).ThenByDescending(c => c.Id);

    private static IEnumerable<SeoLink> ByText(IEnumerable<SeoLink> links) =>
        links.OrderBy(l => l.Text, StringComparer.Ordinal).ThenBy(l => l.Path, StringComparer.Ordinal);

    private static SeoSection Section(string title, IEnumerable<SeoLink> links, int max)
    {
        var all = links.ToList();
        return all.Count <= max ? new SeoSection(title, all) : new SeoSection(title, all.Take(max).ToList(), all.Count - max);
    }

    private static SeoLink CompetitionLink(SeoCompetitionRef c) =>
        new($"/competitions/{c.Id}", CompetitionName(c.Name, c.SubName),
            string.IsNullOrWhiteSpace(c.Date) ? null : c.Date.Trim());

    private static SeoLink SwimmerLink(SeoSwimmerRef s) =>
        new($"/swimmers/{s.Id}",
            Join(s.FirstName, s.LastName) is { Length: > 0 } he ? he : Join(s.FirstNameEn, s.LastNameEn));

    private static SeoLink ClubLink(SeoClubRef c) => new($"/clubs/{c.Id}", ClubName(c.Name, c.NameEn));

    private static string Join(string first, string last) => $"{first?.Trim()} {last?.Trim()}".Trim();

    private static string Count(int n, string noun) =>
        n == 1 ? $"1 {noun}" : $"{n.ToString("N0", CultureInfo.InvariantCulture)} {noun}s";

    private static string Clip(string s) =>
        s.Length <= MaxDescriptionLength ? s : s[..(MaxDescriptionLength - 1)].TrimEnd() + "…";
}
