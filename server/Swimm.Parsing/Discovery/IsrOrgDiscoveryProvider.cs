using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Swimm.Application.Constants;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Parsing.Discovery;

/// <summary>
/// Автозабор соревнований с isr.org.il (фаза 6): список competitions.asp, детальная comp.asp
/// (площадка + loglig-id результатов), PDF-протокол через loglig ExportSwimmingCompetitionResults.
/// PDF-ов на самом isr.org.il больше нет — результаты публикуются в iframe loglig.com,
/// а экспорт оттуда отдаёт тот же PDF-протокол, который понимает IsrOrgParser (проверено
/// вживую 2026-07-15: /Leagues/ExportSwimmingCompetitionResults?competitionId=… → PDF 1.4).
/// Вежливость: пауза между запросами; сеть только здесь, парсинг — чистые статические методы
/// (тесты гоняют их на HTML-снапшотах из Fixtures/Discovery, в сеть не ходят).
/// При 0 распознанных строк — ЯВНАЯ ошибка «вёрстка изменилась», не тихий ноль (B4).
/// </summary>
public partial class IsrOrgDiscoveryProvider : ICompetitionDiscoveryProvider
{
    private const string ListUrl = "https://isr.org.il/competitions.asp";
    private const string DetailsUrl = "https://isr.org.il/comp.asp?compID=";
    /// <summary>
    /// Страница событий соревнования у loglig (в comp.asp она зашита в iframe), ВСЕ дни.
    ///
    /// <c>dateFilter=הכל</c> обязателен: без него loglig сам выбирает в фильтре СЕГОДНЯШНЕЕ
    /// число, если в программе есть заплыв на сегодня, и отдаёт только этот день. Поймано
    /// 10.10.2026 на 16849 (loglig 15687): заготовка заплыва стояла на 10.10, страница по
    /// умолчанию показала 1 заплыв из 4. В день многодневного старта то же самое спрятало бы
    /// остальные дни от забора заявок и от импорта. С фильтром приходит частичная вьюха —
    /// одна таблица, без шапки и скриптов страницы; обоим разборам (сетка, id событий) её
    /// хватает. <c>seasonId</c> и регламент берутся с полной страницы в <c>LogligClient</c>.
    /// </summary>
    private const string EventListUrlTemplate =
        "https://loglig.com:2053/LeagueTable/AthleticsDisciplines/{0}?dateFilter=%D7%94%D7%9B%D7%9C";

    /// <summary>Полная страница соревнования — с заголовком (Р123, <see cref="FetchCompetitionSummaryAsync"/>).</summary>
    private const string CompetitionPageUrlTemplate = "https://loglig.com:2053/LeagueTable/AthleticsDisciplines/{0}";

    /// <summary>Результаты одного события. showCategories=True добавляет подзаголовки секций
    /// («גמר ישיר - בנות 14»), из которых берётся раунд и категория.</summary>
    private const string EventResultsUrlTemplate =
        "https://loglig.com:2053/LeagueTable/AthleticsDisciplineResults/{0}?isModal=True&showCategories=True";

    /// <summary>
    /// Та же страница события целиком (без <c>isModal</c>) — запасной источник ссылок на игроков
    /// (Р122): печатная версия одно время печатала имена без ссылок.
    /// </summary>
    private const string EventResultsFullPageUrlTemplate =
        "https://loglig.com:2053/LeagueTable/AthleticsDisciplineResults/{0}?showCategories=True";

    /// <summary>Стартовый протокол одного заплыва. Языка у вьюхи нет: <c>culture</c> и
    /// <c>Accept-Language</c> она игнорирует, имена всегда на иврите (проверено 27.08.2026).</summary>
    private const string StartListUrlTemplate =
        "https://loglig.com:2053/LeagueTable/StartList/{0}?isModal=True";

    // Общий стартовый лист дня — кнопка «SL» (выяснено 08.12.2026 по разметке: a.js-all-startlist):
    // LogligUrls.StartListSheet. Посева нет — 200 с пустым телом (16322, 10.12.2026); есть — PDF всего
    // дня (16134: 20 страниц, ~68 КБ). PDF результатов — LogligUrls.ResultsPdf.

    /// <summary>
    /// PDF промежуточных одной дисциплины: форма «זמני ביניים» на странице результатов события,
    /// POST с <c>DisciplineCompetitionId</c> (выяснено 19.09.2026 по разметке кнопки).
    /// </summary>
    private const string DisciplineSplitPdfUrlTemplate =
        "https://loglig.com:2053/LeagueTable/ExportSwimmingDisciplineResults?leagueId={0}&IsSplitResults=True";

    /// <summary>Пауза между последовательными запросами к чужому проду.</summary>
    private static readonly TimeSpan PoliteDelay = TimeSpan.FromSeconds(2);
    private static DateTime _lastRequestUtc = DateTime.MinValue;
    private static readonly SemaphoreSlim ThrottleLock = new(1, 1);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;

    public IsrOrgDiscoveryProvider(IHttpClientFactory httpClientFactory, IConfiguration configuration)
    {
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
    }

    public async Task<IReadOnlyList<DiscoveredListItem>> FetchListAsync(
        bool finished, int? year = null, CancellationToken ct = default)
    {
        // Без cYear сайт отдаёт текущий сезон; cYear=<год> — прошлый (2025 = сезон 24/25 и т.д.).
        // isFinish разделяет прошедшие/будущие.
        var yearPart = year.HasValue ? $"cYear={year.Value.ToString(CultureInfo.InvariantCulture)}&" : "";
        var url = $"{ListUrl}?{yearPart}cMonth=0&cType=0&cMode=0&isFinish={(finished ? "true" : "false")}";
        var suffix = year.HasValue ? $"-{year.Value}" : "";
        var html = await GetStringAsync(url, $"list-{(finished ? "finished" : "upcoming")}{suffix}", ct);
        var items = ParseList(html);
        if (items.Count == 0 && finished)
            throw new InvalidOperationException(
                $"isr.org.il/competitions.asp{(year.HasValue ? $"?cYear={year}" : "")}: не распознано ни одной " +
                "строки — вёрстка сайта изменилась (или в этом сезоне нет завершённых соревнований)? " +
                "Проверь снапшот (Discovery:SnapshotDir) и регэкспы IsrOrgDiscoveryProvider.");
        return items;
    }

    public async Task<DiscoveredDetails> FetchDetailsAsync(int orgCompId, CancellationToken ct = default)
    {
        var html = await GetStringAsync(DetailsUrl + orgCompId, $"comp-{orgCompId}", ct);
        return ParseDetails(html);
    }

    public async Task<byte[]> FetchResultsPdfAsync(int logligId, string culture = "he-IL", CancellationToken ct = default)
    {
        var url = LogligUrls.ResultsPdf(logligId, culture);
        // loglig игнорирует culture в query string — язык протокола выбирается ТОЛЬКО
        // по куке _culture (классическая ASP.NET MVC culture-кука; выяснено 2026-07-18:
        // curl без куки отдаёт иврит на любой culture=, браузер Влада с кукой — английский).
        var bytes = await GetBytesAsync(url, $"results-{logligId}-{culture}.pdf", ct, cookie: $"_culture={culture}");
        // PDF начинается с %PDF — HTML-страница ошибки loglig не должна уйти в парсер молча.
        if (bytes.Length < 4 || bytes[0] != '%' || bytes[1] != 'P' || bytes[2] != 'D' || bytes[3] != 'F')
            throw new InvalidOperationException(
                $"loglig вернул не PDF для competitionId={logligId} (результаты ещё не опубликованы или экспорт изменился).");
        return bytes;
    }

    public async Task<byte[]> FetchDisciplineSplitPdfAsync(int logligId, int disciplineId, CancellationToken ct = default)
    {
        var url = string.Format(CultureInfo.InvariantCulture, DisciplineSplitPdfUrlTemplate, logligId);
        var form = new Dictionary<string, string>
        {
            ["DisciplineCompetitionId"] = disciplineId.ToString(CultureInfo.InvariantCulture),
        };
        var bytes = await PostFormBytesAsync(url, form, $"splits-{logligId}-{disciplineId}.pdf", ct);
        if (bytes.Length < 4 || bytes[0] != '%' || bytes[1] != 'P' || bytes[2] != 'D' || bytes[3] != 'F')
            throw new LogligSplitPdfMissingException(logligId, disciplineId);
        return bytes;
    }

    public async Task<IReadOnlyList<int>> FetchEventIdsAsync(int logligId, CancellationToken ct = default)
    {
        var html = await GetStringAsync(
            string.Format(CultureInfo.InvariantCulture, EventListUrlTemplate, logligId),
            $"loglig-events-{logligId}", ct);

        // Порядок программы сохраняем, дубли убираем: одна и та же ссылка на событие
        // печатается несколько раз (кнопки «תוצאות», «תוצאות מקצים», «Start list»).
        var ids = new List<int>();
        foreach (Match m in EventResultsIdRx().Matches(html))
        {
            var id = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!ids.Contains(id)) ids.Add(id);
        }

        if (ids.Count == 0)
            throw new InvalidOperationException(
                $"loglig: у соревнования {logligId} не нашлось ни одного события — " +
                "вёрстка страницы AthleticsDisciplines изменилась или зачёт ещё не опубликован.");
        return ids;
    }

    public Task<LogligEventResultsDto> FetchEventResultsAsync(int eventId, CancellationToken ct = default) =>
        FetchEventResultsAsync(EventResultsUrlTemplate, eventId, $"loglig-event-{eventId}", ct);

    public Task<LogligEventResultsDto> FetchEventResultsFullPageAsync(int eventId, CancellationToken ct = default) =>
        FetchEventResultsAsync(EventResultsFullPageUrlTemplate, eventId, $"loglig-event-full-{eventId}", ct);

    private async Task<LogligEventResultsDto> FetchEventResultsAsync(
        string urlTemplate, int eventId, string snapshotName, CancellationToken ct)
    {
        var html = await GetStringAsync(
            string.Format(CultureInfo.InvariantCulture, urlTemplate, eventId), snapshotName, ct);

        return ParseEventResults(html);
    }

    /// <inheritdoc />
    public LogligEventResultsDto ParseEventResults(string html)
    {
        var ev = Parsers.Loglig.LogligEventResultsParser.Parse(html);
        return new LogligEventResultsDto(
            ev.CompetitionName, ev.Date, ev.StyleName, ev.Distance, ev.Gender, ev.AgeBand, ev.IsRelay,
            ev.Rows.Select(r => new LogligResultRowDto(
                r.Position, r.Round, r.Category, r.FullName, r.BirthYear, r.Club, r.Heat, r.Lane,
                r.Time, r.FailNote, r.InternationalPoints, r.PersonalPoints, r.ClubPoints,
                r.Legs?.Select(l => new LogligRelayLegDto(l.LogligId, l.FullName)).ToList(),
                r.PlayerId)).ToList());
    }

    public async Task<IReadOnlyList<LogligDisciplineGridRowDto>> FetchDisciplineGridAsync(
        int logligId, CancellationToken ct = default)
    {
        var html = await GetStringAsync(
            string.Format(CultureInfo.InvariantCulture, EventListUrlTemplate, logligId),
            $"loglig-grid-{logligId}", ct);

        var rows = ParseDisciplineGrid(html);
        if (rows.Count == 0)
            throw new InvalidOperationException(
                $"loglig: в сетке заплывов соревнования {logligId} не распознано ни одной строки — " +
                "вёрстка страницы AthleticsDisciplines изменилась или программа ещё не опубликована.");
        return rows;
    }

    /// <inheritdoc />
    public IReadOnlyList<LogligDisciplineGridRowDto> ParseDisciplineGrid(string html)
    {
        return Parsers.Loglig.LogligStartListParser.ParseDisciplineGrid(html).Select(r => new LogligDisciplineGridRowDto(
            r.DisciplineId, r.EventNumber, r.DisciplineRaw, r.Category, r.StyleName, r.Distance,
            r.Gender, r.AgeBand, r.IsRelay, r.MinTime, r.StartAtLocal, r.Registered, r.Participants))
            .ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Полная страница без фильтра дат: заголовок есть только на ней. Сетка там может быть урезана
    /// фильтром loglig по умолчанию — для поиска соседа хватает и одной даты; запасная дата —
    /// хвост заголовка («… - 07/12/2024»), его разбирает правило в Application.
    /// </remarks>
    public async Task<LogligCompetitionSummaryDto?> FetchCompetitionSummaryAsync(int logligId, CancellationToken ct = default)
    {
        var html = await GetStringAsync(
            string.Format(CultureInfo.InvariantCulture, CompetitionPageUrlTemplate, logligId),
            $"loglig-summary-{logligId}", ct);
        var title = Parsers.Loglig.LogligStartListParser.ParseCompetitionTitle(html);
        if (title == null) return null;
        var dates = Parsers.Loglig.LogligStartListParser.ParseDisciplineGrid(html)
            .Where(r => r.StartAtLocal != null)
            .Select(r => DateOnly.FromDateTime(r.StartAtLocal!.Value))
            .Distinct().Order().ToList();
        return new LogligCompetitionSummaryDto(logligId, title, dates);
    }

    public async Task<LogligStartListSheetDto> FetchStartListSheetAsync(int logligId, DateOnly day, CancellationToken ct = default)
    {
        var url = LogligUrls.StartListSheet(logligId, day);
        var bytes = await GetBytesAsync(url, $"loglig-sl-{logligId}-{day:yyyyMMdd}.pdf", ct);
        return Parsers.Loglig.LogligStartListSheet.Read(day, bytes);
    }

    public async Task<LogligStartListSheetDto> FetchStartListSheetAllAsync(int logligId, DateOnly firstDay, CancellationToken ct = default)
    {
        var bytes = await GetBytesAsync(LogligUrls.StartListAll(logligId), $"loglig-sl-{logligId}-all.pdf", ct);
        return Parsers.Loglig.LogligStartListSheet.Read(firstDay, bytes);
    }

    public async Task<LogligStartListDto> FetchStartListAsync(int disciplineId, CancellationToken ct = default)
    {
        var html = await GetStringAsync(
            string.Format(CultureInfo.InvariantCulture, StartListUrlTemplate, disciplineId),
            $"loglig-startlist-{disciplineId}", ct);

        var sl = Parsers.Loglig.LogligStartListParser.ParseStartList(html);

        // Ноль строк — законно (в заплыв никто не записался), а вот пустая шапка значит,
        // что разобрать не удалось вовсе: это уже сломанная вёрстка, и молчать про неё нельзя.
        if (string.IsNullOrWhiteSpace(sl.DisciplineRaw))
            throw new InvalidOperationException(
                $"loglig: у стартового протокола заплыва {disciplineId} не распознана шапка — " +
                "вёрстка страницы StartList изменилась.");

        return new LogligStartListDto(
            sl.CompetitionName, sl.Date, sl.DisciplineRaw, sl.StyleName, sl.Distance, sl.IsRelay,
            sl.Rows.Select(r => new LogligStartListRowDto(
                r.Heat, r.Lane, r.LogligId, r.FullName, r.BirthYear, r.Club, r.SeedTime, r.Round,
                r.HeatStartAt?.ToString("HH:mm", CultureInfo.InvariantCulture))).ToList());
    }

    // ── Парсинг (чистые функции, тестируются на снапшотах) ──────────────────

    [GeneratedRegex(
        """<td class="c-date">([^<]+)</td>\s*<td class="rr c-name"><a[^>]*href="comp\.asp\?compID=(\d+)"[^>]*>([^<]*)</a>""",
        RegexOptions.Singleline)]
    private static partial Regex ListRowRx();

    [GeneratedRegex("""<h1 class="comp_title">(.*?)</h1>""", RegexOptions.Singleline)]
    private static partial Regex TitleRx();

    [GeneratedRegex("""alt="מקום התחרות"\s*/>\s*<br\s*/>([^<]*)<""", RegexOptions.Singleline)]
    private static partial Regex VenueRx();

    /// <summary>Ссылка на результаты одного события; ByHeat-вариант даёт тот же id и
    /// отсеивается дедупликацией.</summary>
    [GeneratedRegex("""AthleticsDisciplineResults(?:ByHeat)?/(\d+)""")]
    private static partial Regex EventResultsIdRx();

    /// <summary>loglig-id из iframe на comp.asp. Адресов два: прежний LeagueTable/AthleticsDisciplines
    /// и новый Swimming/Competition (с 22.12.2026, compID 16923); федерация отдаёт оба.</summary>
    [GeneratedRegex("""loglig\.com(?::\d+)?/(?:LeagueTable/AthleticsDisciplines|Swimming/Competition)/(\d+)""", RegexOptions.IgnoreCase)]
    private static partial Regex LogligRx();

    [GeneratedRegex("""href="#day-\d+""")]
    private static partial Regex DayTabRx();

    public static IReadOnlyList<DiscoveredListItem> ParseList(string html)
    {
        var items = new List<DiscoveredListItem>();
        foreach (Match m in ListRowRx().Matches(html))
        {
            if (!TryParseDateRange(m.Groups[1].Value.Trim(), out var start, out var end))
                continue; // строка с нераспознанной датой не валит весь список — её видно по счётчику
            var name = WebUtility.HtmlDecode(m.Groups[3].Value).Trim();
            if (name.Length == 0) continue;
            items.Add(new DiscoveredListItem(int.Parse(m.Groups[2].Value), name, start, end));
        }
        return items;
    }

    public static DiscoveredDetails ParseDetails(string html)
    {
        var title = TitleRx().Match(html);
        if (!title.Success)
            throw new InvalidOperationException(
                "isr.org.il/comp.asp: заголовок comp_title не найден — вёрстка изменилась?");

        var venueMatch = VenueRx().Match(html);
        var venue = venueMatch.Success ? WebUtility.HtmlDecode(venueMatch.Groups[1].Value).Trim() : null;
        var loglig = LogligRx().Match(html);
        var dayCount = DayTabRx().Matches(html).Count;

        return new DiscoveredDetails(
            WebUtility.HtmlDecode(title.Groups[1].Value).Trim(),
            string.IsNullOrEmpty(venue) ? null : venue,
            loglig.Success ? int.Parse(loglig.Groups[1].Value) : null,
            Math.Max(dayCount, 1));
    }

    /// <summary>
    /// Даты списка: «10.10.2025», «5.6.2026», диапазоны «19-20.6.2026» и «28.6-2.7.2026».
    /// Недостающие месяц/год начала берутся из конца диапазона.
    /// </summary>
    public static bool TryParseDateRange(string raw, out DateTime start, out DateTime end)
    {
        start = end = default;
        var parts = raw.Split('-', StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2) return false;

        if (!TryParseDayMonthYear(parts[^1], out var endDay, out var endMonth, out var endYear))
            return false;
        end = new DateTime(endYear, endMonth, endDay, 0, 0, 0, DateTimeKind.Utc);

        if (parts.Length == 1)
        {
            start = end;
            return true;
        }

        var seg = parts[0].Split('.', StringSplitOptions.TrimEntries);
        try
        {
            start = seg.Length switch
            {
                1 => new DateTime(endYear, endMonth, int.Parse(seg[0]), 0, 0, 0, DateTimeKind.Utc),
                2 => new DateTime(endYear, int.Parse(seg[1]), int.Parse(seg[0]), 0, 0, 0, DateTimeKind.Utc),
                3 => new DateTime(int.Parse(seg[2]), int.Parse(seg[1]), int.Parse(seg[0]), 0, 0, 0, DateTimeKind.Utc),
                _ => default
            };
        }
        catch (FormatException) { return false; }
        catch (ArgumentOutOfRangeException) { return false; }

        return start != default && start <= end;
    }

    private static bool TryParseDayMonthYear(string s, out int day, out int month, out int year)
    {
        day = month = year = 0;
        var seg = s.Split('.', StringSplitOptions.TrimEntries);
        return seg.Length == 3
            && int.TryParse(seg[0], out day) && int.TryParse(seg[1], out month) && int.TryParse(seg[2], out year)
            && day is >= 1 and <= 31 && month is >= 1 and <= 12 && year is >= 2000 and <= 2100;
    }

    // ── Сеть ─────────────────────────────────────────────────────────────────

    private async Task<string> GetStringAsync(string url, string snapshotName, CancellationToken ct)
    {
        var bytes = await GetBytesAsync(url, snapshotName + ".html", ct);
        return System.Text.Encoding.UTF8.GetString(bytes);
    }

    private async Task<byte[]> GetBytesAsync(string url, string snapshotName, CancellationToken ct, string? cookie = null)
    {
        var uri = new Uri(url);
        if (!IsAllowedHost(uri.Host))
            throw new InvalidOperationException($"Домен '{uri.Host}' не в whitelist автозабора.");

        await ThrottleAsync(ct);

        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);
        // §6 prod-auto-pull-plan: ответ разбирает публичный процесс — предел размера.
        client.MaxResponseContentBufferSize = Swimm.Application.Constants.OutboundLimits.MaxResponseBytes;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SwimmBot/1.0 (+swimm-project discovery)");
        if (cookie != null)
            client.DefaultRequestHeaders.Add("Cookie", cookie);

        var response = await client.GetAsync(uri, ct);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);

        SaveSnapshot(snapshotName, bytes);
        return bytes;
    }

    /// <summary>POST формы — тот же вежливый режим (whitelist, пауза, снапшот), что у GET.</summary>
    private async Task<byte[]> PostFormBytesAsync(
        string url, IReadOnlyDictionary<string, string> form, string snapshotName, CancellationToken ct)
    {
        var uri = new Uri(url);
        if (!IsAllowedHost(uri.Host))
            throw new InvalidOperationException($"Домен '{uri.Host}' не в whitelist автозабора.");

        await ThrottleAsync(ct);

        var client = _httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);
        // §6 prod-auto-pull-plan: ответ разбирает публичный процесс — предел размера.
        client.MaxResponseContentBufferSize = Swimm.Application.Constants.OutboundLimits.MaxResponseBytes;
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SwimmBot/1.0 (+swimm-project discovery)");

        using var content = new FormUrlEncodedContent(form);
        var response = await client.PostAsync(uri, content, ct);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);

        SaveSnapshot(snapshotName, bytes);
        return bytes;
    }

    private static bool IsAllowedHost(string host) =>
        string.Equals(host, "isr.org.il", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith(".isr.org.il", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "loglig.com", StringComparison.OrdinalIgnoreCase);

    private static async Task ThrottleAsync(CancellationToken ct)
    {
        await ThrottleLock.WaitAsync(ct);
        try
        {
            var wait = _lastRequestUtc + PoliteDelay - DateTime.UtcNow;
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, ct);
            _lastRequestUtc = DateTime.UtcNow;
        }
        finally
        {
            ThrottleLock.Release();
        }
    }

    /// <summary>Снапшот скачанного на диск для отладки (B4). Пусто в конфиге — не сохраняем.</summary>
    private void SaveSnapshot(string name, byte[] bytes)
    {
        var dir = _configuration["Discovery:SnapshotDir"];
        if (string.IsNullOrWhiteSpace(dir)) return;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{name}"), bytes);
        }
        catch
        {
            // Снапшот — best-effort диагностика, сбой записи не должен ломать забор.
        }
    }
}
