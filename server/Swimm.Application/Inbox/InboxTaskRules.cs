using System.Globalization;
using System.Text.RegularExpressions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;

namespace Swimm.Application.Inbox;

/// <summary>
/// Плоский список заданий <c>tasks</c> ответа «что качать» (Влад, 19.12.2026): только то, что делать сейчас,
/// уже в порядке выполнения. Программа друга идёт сверху вниз и после каждого задания шлёт отчёт
/// <c>POST /api/inbox/report</c> с <see cref="InboxTaskDto.Id"/> — сайт пишет попытку в журнал
/// (<c>Sys_InboxAttempts</c>) и сам решает, когда просить снова.
///
/// Очереди в базе нет: список каждый раз выводится из тех же статусов, что поле <c>files</c> и секция
/// <c>cards</c>, поэтому отмена или перенос соревнования учитываются сами.
///
/// Порядок (Влад, 19.12.2026): таканон — первым (он есть всегда), затем стартовый лист, перед результатами
/// таканон ещё раз, результаты, разовые образцы (<see cref="InboxSampleRules"/>), карточки пловцов, в конце — страницы loglig для id пловцов
/// (<see cref="InboxPageRules"/>). Внутри группы — ближайший старт первым.
/// Чистые функции, без I/O.
/// </summary>
public static class InboxTaskRules
{
    public static class Kinds
    {
        /// <summary>Найти соревнование на loglig и сообщить его id: без него качать нечего.</summary>
        public const string LogligId = "loglig_id";
        public const string Regulation = "regulation";
        public const string StartList = "start_list";
        public const string Results = "results";
        public const string Card = "card";
        /// <summary>Программа соревнования loglig (список дисциплин) — по ней сайт выбирает страницы результатов.</summary>
        public const string HeatGrid = "heat_grid";
        /// <summary>Страница результатов одной дисциплины loglig — из неё берутся id игроков (<see cref="InboxPageRules"/>).</summary>
        public const string HeatPage = "heat_page";
        /// <summary>Разовый образец PDF для разбора формата (<see cref="InboxSampleRules"/>).</summary>
        public const string Sample = "sample";
    }

    public static class Results
    {
        public const string Found = "found";
        public const string NotFound = "not_found";
        public static readonly IReadOnlyList<string> All = [Found, NotFound];
    }

    /// <summary>Ключ задания «найти loglig-id» в id (<c>comp16922.LOGLIG_ID</c>); файла у него нет.</summary>
    public const string LogligIdKey = "LOGLIG_ID";

    /// <summary>Настройка: id заданий через запятую, которые разово поднять на первое место (Влад, 22.12.2026).</summary>
    public const string FirstTasksKey = "InboxFirstTasks";

    /// <summary>Таканон и поиск loglig-id просим раз в день, результаты — два раза.</summary>
    public const int RegulationChecksPerDay = 1;
    public const int LogligIdChecksPerDay = 1;
    public const int ResultsChecksPerDay = 2;

    /// <summary>Стартовый лист, который уже есть, накануне и в дни соревнования просим заново раз в день.</summary>
    public const int StartListRefreshChecksPerDay = 1;

    /// <summary>
    /// Час по Израилю, с которого в день с вечерними финалами просим лист ещё раз (Влад, 23.12.2026): утро
    /// чемпионата кончается около 13:30, финалы идут с 17:00.
    /// </summary>
    public const int EveningFinalsFromHour = 16;

    private static readonly string[] FileKeys =
        [InboxDownloadRules.StartListAll, InboxDownloadRules.Regulation, InboxDownloadRules.Results,
            InboxDownloadRules.ResultsSplits, LogligIdKey,
            .. InboxSampleRules.All.Select(s => s.Key).Distinct()];

    private static readonly Regex CompRx = new(@"^comp(\d{1,9})\.([A-Z_]{2,20})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CardRx = new(@"^card(\d{1,9})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex PageRx = new(@"^(grid|page)(\d{1,9})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string FileId(int orgCompId, string key) =>
        "comp" + orgCompId.ToString(CultureInfo.InvariantCulture) + "." + key;

    public static string CardId(int logligId) => "card" + logligId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Программа соревнования: <c>grid&lt;loglig-id соревнования&gt;</c>.</summary>
    public static string GridId(int logligId) => "grid" + logligId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Страница результатов дисциплины: <c>page&lt;номер дисциплины loglig&gt;</c>.</summary>
    public static string PageId(int eventId) => "page" + eventId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Разобранный id задания: либо соревнование и ключ файла, либо loglig-id пловца.</summary>
    public sealed record ParsedId(string Id, int? OrgCompId, string? Key, int? CardLogligId);

    /// <summary>Id из отчёта → канонический вид; null — это не id задания.</summary>
    public static ParsedId? Parse(string? id)
    {
        id = id?.Trim();
        if (string.IsNullOrEmpty(id) || id.Length > 64) return null;
        if (CompRx.Match(id) is { Success: true } m
            && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var compId) && compId > 0)
        {
            var key = FileKeys.FirstOrDefault(k => string.Equals(k, m.Groups[2].Value, StringComparison.OrdinalIgnoreCase));
            return key is null ? null : new ParsedId(FileId(compId, key), compId, key, null);
        }
        if (CardRx.Match(id) is { Success: true } c
            && int.TryParse(c.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var logligId) && logligId > 0)
            return new ParsedId(CardId(logligId), null, null, logligId);
        // Страницы loglig: в журнал идёт только попытка, поэтому хватает самого id.
        if (PageRx.Match(id) is { Success: true } p
            && int.TryParse(p.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var pageId) && pageId > 0)
            return new ParsedId(p.Groups[1].Value.ToLowerInvariant() + pageId.ToString(CultureInfo.InvariantCulture), null, null, null);
        return null;
    }

    /// <summary>
    /// Попытки по одному заданию из журнала: последняя и сколько их было в её день (по Израилю).
    /// null — попыток нет.
    /// </summary>
    public static InboxAttempts? Attempts(IEnumerable<DateTime> attemptedAtUtc)
    {
        var local = attemptedAtUtc
            .Select(t => TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(t, DateTimeKind.Utc)), IsraelTime.Zone))
            .OrderBy(t => t)
            .ToList();
        if (local.Count == 0) return null;
        var last = local[^1];
        var day = DateOnly.FromDateTime(last.DateTime);
        return new InboxAttempts(last, day, local.Count(t => DateOnly.FromDateTime(t.DateTime) == day));
    }

    /// <summary>Таканон пора перепроверить: старт начался, результаты ещё нужны, свежего файла с дня старта нет.</summary>
    public static bool RegulationRecheckDue(InboxStatusFacts f, string protocolState, DateOnly today)
    {
        if (today < f.Start) return false;
        if (protocolState is not (InboxStatusRules.ProtocolStates.Today or InboxStatusRules.ProtocolStates.Needed
            or InboxStatusRules.ProtocolStates.Partial)) return false;
        return !OnOrAfterStart(f.RegulationFoundAt, f.Start) && !OnOrAfterStart(f.RegulationCheckedAt, f.Start);
    }

    private static bool OnOrAfterStart(DateTime? utc, DateOnly start) =>
        utc is { } t && DateOnly.FromDateTime(IsraelTime.ToLocal(DateTime.SpecifyKind(t, DateTimeKind.Utc))) >= start;

    /// <summary>Блок попыток задания «найти loglig-id»; null — задание не нужно (id есть, отменено, прошло, рано).</summary>
    public static InboxCheckDto? LogligIdCheck(InboxStatusFacts f, DateOnly today)
    {
        if (f.LogligId is not null || f.Cancelled || today > f.End) return null;
        if (f.Start.DayNumber - today.DayNumber > f.DownloadWindowDays) return null;
        return InboxAttemptRules.Build(LogligIdChecksPerDay, f.LogligIdAttempts, today, f.Sweep.QuietToLocalHour);
    }

    /// <summary>Годится ли значение <see cref="FirstTasksKey"/>: пусто или id заданий через запятую.</summary>
    public static bool IsValidFirstTasks(string? value) => Split(value).All(id => Parse(id) is not null);

    private static List<string> FirstIds(string? value) =>
        Split(value).Select(id => Parse(id)?.Id).OfType<string>().Distinct().ToList();

    private static string[] Split(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Лист просим заново из-за возможных перестановок, а не потому, что прежний забор неполный.</summary>
    private static bool StartListRefresh(InboxStatusFacts f, InboxFileDto file) =>
        file.Status == InboxDownloadRules.Statuses.Redownload && f.LastPullStatus != "partial";

    /// <summary>Список «делать сейчас» в порядке выполнения.</summary>
    public static IReadOnlyList<InboxTaskDto> Build(
        IEnumerable<(InboxStatusFacts Facts, InboxCompetitionStatusDto Status)> competitions,
        IReadOnlyList<InboxCardDto> cards, DateOnly today, DateTime nowUtc, IReadOnlyList<InboxTaskDto>? pages = null,
        string? firstTasks = null)
    {
        var found = new List<(int Group, DateOnly Start, int CompId, InboxTaskDto Task)>();
        foreach (var (f, c) in competitions)
        {
            if (LogligIdCheck(f, today) is { } idCheck && InboxAttemptRules.Due(idCheck, nowUtc))
                found.Add((1, f.Start, f.OrgCompId, new InboxTaskDto(
                    FileId(f.OrgCompId, LogligIdKey), Kinds.LogligId, 0, c.Name,
                    "Найти соревнование на loglig и сообщить его id в отчёте (logligId)",
                    c.IsrUrl, null, null, InboxDownloadRules.Statuses.ToDownload, f.OrgCompId, null, idCheck)));

            foreach (var (sample, check) in InboxSampleRules.Due(f, today, nowUtc))
                found.Add((5, f.Start, f.OrgCompId, new InboxTaskDto(
                    FileId(f.OrgCompId, sample.Key), Kinds.Sample, 0, c.Name, sample.What,
                    sample.Url(f.LogligId!.Value), c.Folder, sample.Filename, InboxDownloadRules.Statuses.ToDownload,
                    f.OrgCompId, f.LogligId, check)));

            foreach (var (key, file) in c.Files)
            {
                if (file.Status is not (InboxDownloadRules.Statuses.ToDownload or InboxDownloadRules.Statuses.Redownload)) continue;
                var (group, kind, what) = key switch
                {
                    InboxDownloadRules.Regulation when today >= f.Start =>
                        (3, Kinds.Regulation, "Таканон — скачать ещё раз перед результатами"),
                    InboxDownloadRules.Regulation => (1, Kinds.Regulation, "Таканон"),
                    InboxDownloadRules.StartListAll when StartListRefresh(f, file)
                        && InboxDownloadRules.EveningFinalsDue(f, today, nowUtc) =>
                        (2, Kinds.StartList, "Стартовый лист (все дни одним PDF) — скачать ещё раз: нужны вечерние финалы"),
                    InboxDownloadRules.StartListAll when StartListRefresh(f, file) =>
                        (2, Kinds.StartList, "Стартовый лист (все дни одним PDF) — скачать ещё раз: посев могли поменять"),
                    InboxDownloadRules.StartListAll => (2, Kinds.StartList, "Стартовый лист (все дни одним PDF)"),
                    InboxDownloadRules.ResultsSplits => (4, Kinds.Results, "Результаты с промежуточными (PDF)"),
                    _ => (4, Kinds.Results, "Результаты (PDF)"),
                };
                // Многодневное: файл просим каждый вечер, один и тот же PDF кладут поверх прежнего.
                var evening = kind == Kinds.Results && InboxDailyRules.IsMultiDay(f) ? InboxDailyRules.LastEvening(f, nowUtc) : null;
                if (evening is { } day)
                    what += string.Create(CultureInfo.InvariantCulture, $" — свежий, после вечера {day:dd.MM}; положить поверх прежнего");
                if (evening is null && file.Status == InboxDownloadRules.Statuses.Redownload && key != InboxDownloadRules.Regulation
                    && !(key == InboxDownloadRules.StartListAll && StartListRefresh(f, file)))
                    what += " — прежний неполный, нужен свежий";
                if (file.Rejected is { } rejected) what += " — файл в папке не подошёл: " + rejected;
                // У таканона номера документа может не быть — тогда даём страницу соревнования с кнопкой «תקנון».
                found.Add((group, f.Start, f.OrgCompId, new InboxTaskDto(
                    FileId(f.OrgCompId, key), kind, 0, c.Name, what,
                    file.Url ?? c.LogligUrl, c.Folder, file.Filename, file.Status, f.OrgCompId, f.LogligId, file.Check)));
            }
        }

        var tasks = found.OrderBy(x => x.Group).ThenBy(x => x.Start).ThenBy(x => x.CompId).Select(x => x.Task).ToList();
        tasks.AddRange(cards
            .Where(c => c.Status is InboxDownloadRules.Statuses.ToDownload or InboxDownloadRules.Statuses.Redownload)
            .Select(c => new InboxTaskDto(
                CardId(c.LogligId), Kinds.Card, 0, c.Name, "Карточка пловца. " + c.Question,
                c.Url, c.Folder, c.Filename, c.Status, null, c.LogligId, c.Check)));

        // Страницы loglig для id пловцов — последними: это догон, на сегодняшние старты он не влияет.
        if (pages is not null) tasks.AddRange(pages);

        // Закреплённые — наверх, в порядке настройки; остальные порядка не меняют (сортировка устойчива).
        // Задания, которого сейчас нет (сделано, ждёт), закрепление не создаёт.
        var first = FirstIds(firstTasks);
        if (first.Count > 0)
            tasks = tasks.OrderBy(t => first.IndexOf(t.Id) is var at and >= 0 ? at : int.MaxValue).ToList();

        for (var i = 0; i < tasks.Count; i++) tasks[i] = tasks[i] with { Priority = i + 1 };
        return tasks;
    }
}
