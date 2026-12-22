using System.Globalization;
using Swimm.Application.Dtos;

namespace Swimm.Application.Inbox;

/// <summary>
/// Что показать человеку, который качает файлы с loglig (docs/plans/azure-inbox-plan.md §7-бис):
/// окно дат и по каждому соревнованию — есть ли старт-лист и протокол, чего не хватает.
/// Чистые функции, вход — факты из базы (<see cref="InboxStatusFacts"/>).
/// </summary>
public static class InboxStatusRules
{
    /// <summary>Сколько дней вперёд показываем (план: «ближайшие ~14 дней»).</summary>
    public const int DaysAhead = 14;

    /// <summary>Сколько дней назад: протокол прошедшего старта ещё могут выложить.</summary>
    public const int DaysBack = 7;

    public const string NeedStartList = "start-list";
    public const string NeedProtocol = "protocol";
    public const string NeedRegulation = "regulation";

    public static class StartListStates
    {
        public const string Have = "have";
        public const string Needed = "needed";
        public const string NotNeeded = "not-needed";
    }

    /// <summary>Регламент (תקנון): без сохранённого разбора results-auto строку не затягивает (Р139).</summary>
    public static class RegulationStates
    {
        public const string Have = "have";
        public const string Needed = "needed";
        public const string NotNeeded = "not-needed";
    }

    public static class ProtocolStates
    {
        public const string Have = "have";
        /// <summary>Затянут, но помечен неполным — нужен полный.</summary>
        public const string Partial = "partial";
        /// <summary>Старт прошёл, протокола нет.</summary>
        public const string Needed = "needed";
        /// <summary>Старт идёт сейчас: протокол — когда выложат после заплывов.</summary>
        public const string Today = "today";
        public const string AfterStart = "after-start";
        public const string Cancelled = "cancelled";
    }

    /// <summary>Окно дат: [сегодня − 7; сегодня + 14].</summary>
    public static (DateOnly From, DateOnly To) Window(DateOnly today) =>
        (today.AddDays(-DaysBack), today.AddDays(DaysAhead));

    public static string LogligUrl(int logligId) => Constants.LogligUrls.Competition(logligId);

    public static string IsrUrl(int orgCompId) => $"https://isr.org.il/comp.asp?compID={orgCompId}";

    /// <summary>Контейнер Azure Blob для файлов друга (план §1). Единственное место этого имени.</summary>
    public const string Container = "inbox";

    /// <summary>Папка страны в контейнере: «Входящие» и compID — только у Израиля (план §2, §8).</summary>
    public const string CountryIsr = "ISR";

    /// <summary>
    /// Полный путь папки по плану §2, с контейнером и завершающим «/»:
    /// <c>inbox/ISR/20261210_comp16929_loglig16322_גביע קרן טנדלר/</c>. Главное — compID; без loglig-id
    /// эта часть пропускается. Из названия убираются знаки, которые ломают путь в Blob.
    /// </summary>
    public static string Folder(InboxStatusFacts f)
    {
        var date = f.Start.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var loglig = f.LogligId is int l ? $"_loglig{l}" : "";
        var name = SafeName(f.Name);
        return $"{Container}/{CountryIsr}/{date}_comp{f.OrgCompId}{loglig}" + (name.Length > 0 ? "_" + name : "") + "/";
    }

    private static string SafeName(string name)
    {
        var chars = name.Where(c => !char.IsControl(c) && c is not ('/' or '\\' or '?' or '#' or '%' or '"' or ':' or '*' or '<' or '>' or '|'))
            .ToArray();
        var s = string.Join(' ', new string(chars).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return s.Length > 60 ? s[..60].TrimEnd() : s;
    }

    /// <summary>Одно соревнование: состояния старт-листа, протокола и список «чего не хватает».</summary>
    public static InboxCompetitionStatusDto Build(InboxStatusFacts f, DateOnly today, DateTime? nowUtc = null)
    {
        var protocol = ProtocolState(f, today);
        var startList = StartListState(f, today);
        var regulation = RegulationState(f);

        var needs = new List<string>(3);
        if (startList == StartListStates.Needed) needs.Add(NeedStartList);
        if (regulation == RegulationStates.Needed) needs.Add(NeedRegulation);
        if (protocol is ProtocolStates.Needed or ProtocolStates.Partial or ProtocolStates.Today) needs.Add(NeedProtocol);

        return new InboxCompetitionStatusDto
        {
            OrgCompId = f.OrgCompId,
            Name = f.Name,
            Venue = f.Venue,
            DateStart = f.Start,
            DateEnd = f.End,
            LogligId = f.LogligId,
            LogligUrl = f.LogligId is int l ? LogligUrl(l) : null,
            IsrUrl = IsrUrl(f.OrgCompId),
            Folder = Folder(f),
            Cancelled = f.Cancelled,
            StartListState = startList,
            StartListEntries = f.Entries,
            StartListPulledAt = f.LastPullAt,
            StartListPullStatus = f.LastPullStatus,
            ProtocolState = protocol,
            EmptySource = f.EmptySource,
            RegulationState = regulation,
            RegulationSource = f.RegulationSaved ? f.RegulationSource : null,
            RegulationCheckedAt = f.RegulationSaved ? f.RegulationCheckedAt : null,
            Needs = needs,
            Links = InboxLinkRules.Build(f),
            Files = InboxDownloadRules.Build(f, startList, regulation, protocol, today, nowUtc),
        };
    }

    /// <summary>
    /// «Всё уже есть»: результаты затянуты целиком и ничего не просим. Такое соревнование в ответе
    /// лишнее — качать по нему нечего (решение Влада, 18.12.2026). Отменённое — тоже: файлов не будет.
    /// </summary>
    public static bool IsComplete(InboxCompetitionStatusDto c) =>
        c.Cancelled || (c.ProtocolState == ProtocolStates.Have && c.Needs.Count == 0);

    /// <summary>
    /// Вся таблица: соревнования окна, по дате начала, затем по compID. Те, где всё уже есть
    /// (<see cref="IsComplete"/>), не показываем.
    /// </summary>
    public static InboxStatusDto BuildAll(IEnumerable<InboxStatusFacts> facts, DateOnly today, DateTime nowUtc,
        IReadOnlyList<InboxCardDto>? cards = null, IReadOnlyList<InboxTaskDto>? pages = null,
        string? firstTasks = null)
    {
        var (from, to) = Window(today);
        cards ??= [];
        var built = facts
            .Where(f => f.End >= from && f.Start <= to)
            .OrderBy(f => f.Start).ThenBy(f => f.OrgCompId)
            .Select(f => (Facts: f, Status: Build(f, today, nowUtc)))
            .Where(x => !IsComplete(x.Status))
            .ToList();
        return new InboxStatusDto
        {
            GeneratedAt = nowUtc,
            Today = today,
            From = from,
            To = to,
            Competitions = built.Select(x => x.Status).ToList(),
            Cards = cards,
            Tasks = InboxTaskRules.Build(built, cards, today, nowUtc, pages, firstTasks),
        };
    }

    private static string ProtocolState(InboxStatusFacts f, DateOnly today)
    {
        if (f.ProtocolPulled) return f.ProtocolPartial ? ProtocolStates.Partial : ProtocolStates.Have;
        if (f.Cancelled) return ProtocolStates.Cancelled;
        if (today < f.Start) return ProtocolStates.AfterStart;
        return today <= f.End ? ProtocolStates.Today : ProtocolStates.Needed;
    }

    /// <summary>
    /// Старт-лист нужен, пока старт не закончился и заявок в базе нет. После старта он уже
    /// никому не поможет, а при затянутом протоколе не нужен вовсе.
    /// </summary>
    private static string StartListState(InboxStatusFacts f, DateOnly today)
    {
        if (f.Entries > 0) return StartListStates.Have;
        if (f.Cancelled || f.ProtocolPulled || today > f.End) return StartListStates.NotNeeded;
        return StartListStates.Needed;
    }

    /// <summary>
    /// Регламент нужен, пока протокол не затянут: без сохранённого разбора results-auto строку
    /// не берёт (Р139), а сам забрать его не может, пока :2053 закрыт. Поэтому и после старта,
    /// пока протокола нет, регламент всё ещё нужен. Затянутому протоколу и отменённому старту — нет.
    /// Как у старт-листа, loglig-id на ответ не влияет: «нужен» — про нашу базу, а есть ли
    /// откуда качать, видно в колонке loglig.
    /// </summary>
    private static string RegulationState(InboxStatusFacts f)
    {
        if (f.RegulationSaved) return RegulationStates.Have;
        if (f.Cancelled || f.ProtocolPulled) return RegulationStates.NotNeeded;
        return RegulationStates.Needed;
    }
}
