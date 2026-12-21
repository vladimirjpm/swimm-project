using System.Globalization;

namespace Swimm.Application.Sources;

/// <summary>Ключи внешних источников (<c>Sys_SourceCompetitions.SourceKey</c>).</summary>
public static class SourceKeys
{
    /// <summary>Архив https://swim4you.ru/results (Mad Wave Challenge / Classic / Москва…).</summary>
    public const string Swim4You = "swim4you";
}

/// <summary>Вид документа источника. Строки стоят в CHECK <c>CK_Sys_SourceDocuments_Kind</c>.</summary>
public static class SourceDocKinds
{
    public const string FinalProtocol = "final-protocol";

    /// <summary>Ссылка на онлайн-результаты (HTML) — только помним, не качаем.</summary>
    public const string OnlineResults = "online-results";

    /// <summary>
    /// Файл Lenex (<c>.lxf</c>) — результаты Splash Meet Manager в структурном виде. Приходит либо
    /// кнопкой «Файл-Lenex» в архиве, либо находится проверкой рядом с онлайн-результатами
    /// (<see cref="SourceDocRules.LenexUrlFor"/>).
    /// </summary>
    public const string Lenex = "lenex";

    public const string Other = "other";

    // ── Документы со СТРАНИЦЫ соревнования (раздел «Документы»), решение Влада 21.12.2026 ──
    // В архиве источника их нет: задача читает страницу события отдельным запросом.

    /// <summary>Регламент этапа: программа по дням, награждение, очки — самый важный документ.</summary>
    public const string Regulations = "regulations";
    /// <summary>Положение о серии (одно на сезон).</summary>
    public const string Statute = "statute";
    /// <summary>Заявочный протокол: кто заявлен, заявочное время. ⚠ Полные даты рождения — на сайт не выкладывать.</summary>
    public const string EntryList = "entry-list";
    /// <summary>Тайминг дня (расписание сессий) — по умолчанию не качаем.</summary>
    public const string Timing = "timing";
    /// <summary>Прочее со страницы события (тренировки, документы на присвоение) — только помним.</summary>
    public const string EventOther = "event-other";

    /// <summary>Виды, которые приходят со страницы события, а не из архива.</summary>
    public static readonly IReadOnlyList<string> EventPage = [Regulations, Statute, EntryList, Timing, EventOther];

    public static bool IsEventPageKind(string kind) => EventPage.Contains(kind);

    public static readonly IReadOnlyList<string> All =
        [FinalProtocol, OnlineResults, Lenex, Other, Regulations, Statute, EntryList, Timing, EventOther];
}

/// <summary>
/// Есть ли у соревнования файл Lenex (<c>Sys_SourceCompetitions.LenexStatus</c>). Строки стоят в CHECK
/// <c>CK_Sys_SourceCompetitions_LenexStatus</c>.
/// </summary>
public static class SourceLenexStatuses
{
    /// <summary>Ещё не проверяли (или прошлая проверка не удалась).</summary>
    public const string Unknown = "unknown";

    /// <summary>Проверили — файла нет. Перепроверка — через <see cref="SourceDocRules.LenexRecheckDays"/>.</summary>
    public const string Absent = "absent";

    /// <summary>Файл есть у источника, ещё не скачан.</summary>
    public const string Present = "present";

    /// <summary>Файл есть и лежит в папке Azure.</summary>
    public const string Downloaded = "downloaded";

    public static readonly IReadOnlyList<string> All = [Unknown, Absent, Present, Downloaded];
}

/// <summary>Статус документа источника. Строки стоят в CHECK <c>CK_Sys_SourceDocuments_Status</c>.</summary>
public static class SourceDocStatuses
{
    /// <summary>Ссылка есть у источника, файл не скачан (ещё не дошла очередь или этот вид не качаем).</summary>
    public const string Seen = "seen";

    /// <summary>Файл лежит в папке Azure (<c>BlobPath</c>, хэш, размер).</summary>
    public const string Downloaded = "downloaded";

    /// <summary>Последняя попытка не удалась (<c>Error</c>); повтор — когда соревнованию снова пора.</summary>
    public const string Failed = "failed";

    /// <summary>Ссылка пропала со страницы источника (заменили файл — придёт новой строкой).</summary>
    public const string Gone = "gone";

    public static readonly IReadOnlyList<string> All = [Seen, Downloaded, Failed, Gone];
}

/// <summary>
/// Внесён ли протокол в базу (<c>Sys_SourceDocuments.ImportStatus</c>); null — ещё не пробовали.
/// Строки стоят в CHECK <c>CK_Sys_SourceDocuments_ImportStatus</c>.
/// </summary>
public static class SourceImportStatuses
{
    /// <summary>Результаты протокола лежат в базе (или уже лежали — нашли соревнование с ключом источника).</summary>
    public const string Imported = "imported";
    /// <summary>
    /// Внос не удался (<c>ImportError</c>): протокол разобран не чисто или импорт ответил ошибкой.
    /// Сам НЕ повторяется — файл тот же, читалка та же; повтор — флагом <c>--retry-import</c> после правки.
    /// </summary>
    public const string Failed = "failed";

    public static readonly IReadOnlyList<string> All = [Imported, Failed];
}

/// <summary>
/// Правила забора документов внешних источников (задача <c>source-docs</c>, docs/plans/data-sources-plan.md §5).
/// Чистые функции: что качать, кому пора, куда класть. Сеть и база — в <c>SourceDocsService</c>.
/// </summary>
public static class SourceDocRules
{
    /// <summary>Одно соревнование — не чаще раза в столько часов (ключ Admin/Settings).</summary>
    public const string CompetitionGapKey = "SourceDocsCompetitionGapHours";
    public const int DefaultCompetitionGapHours = 24;
    public const int MinCompetitionGapHours = 1;
    public const int MaxCompetitionGapHours = 8760;

    /// <summary>Сколько файлов скачать за один прогон.</summary>
    public const string PerRunKey = "SourceDocsPerRun";
    public const int DefaultPerRun = 5;
    public const int MinPerRun = 1;
    public const int MaxPerRun = 100;

    /// <summary>Пауза между запросами к источнику, мс.</summary>
    public const string RequestGapKey = "SourceDocsRequestGapMs";
    public const int DefaultRequestGapMs = 3000;
    public const int MinRequestGapMs = 500;
    public const int MaxRequestGapMs = 60_000;

    /// <summary>Какие соревнования брать: части ключа через запятую, <c>*</c> — все.</summary>
    public const string FilterKey = "SourceDocsFilter";

    /// <summary>Решение Влада 20.12.2026: пока только Mad Wave Challenge.</summary>
    public const string DefaultFilter = "mad-wave-challenge";
    public const int MaxFilterLength = 500;

    /// <summary>
    /// Какие БУДУЩИЕ старты брать из календаря источника (решение Влада 22.12.2026: три серии). Отдельно от
    /// <see cref="FilterKey"/>: тот отбирает архив, и расширить его — значит скачать всю историю серии
    /// с 2013 года. Соревнование, пришедшее из календаря, дальше живёт и в архиве — за протоколом.
    /// </summary>
    public const string CalendarFilterKey = "SourceDocsCalendarFilter";
    public const string DefaultCalendarFilter = "mad-wave-challenge,mad-wave-classic,vserossiiskaia-matcevaia-vstreca";

    /// <summary>
    /// У каких соревнований протокол вносить в базу. Остальные только скачиваются: протоколы новой
    /// серии сначала проверяют читалкой без записи (решение Влада 22.12.2026).
    /// </summary>
    public const string ImportFilterKey = "SourceDocsImportFilter";
    public const string DefaultImportFilter = "mad-wave-challenge";

    /// <summary>Как часто читать календарь источника, часов: старты появляются за месяцы.</summary>
    public const int CalendarGapHours = 24;

    /// <summary>
    /// Календарь пора читать. <paramref name="lastReadAt"/> — самый поздний <c>LastSeenAt</c> среди строк,
    /// которых нет в архиве: их обновляет только календарь, поэтому отдельная отметка не нужна.
    /// </summary>
    public static bool IsCalendarDue(DateTime? lastReadAt, DateTime nowUtc) =>
        lastReadAt is not { } at || nowUtc - at >= TimeSpan.FromHours(CalendarGapHours);

    /// <summary>Старт из календаря берём: подходит под фильтр, дата известна и не старше <see cref="EventPageFreshDays"/> дней.</summary>
    public static bool IsCalendarEntryWanted(SourceArchiveEntry entry, string? filter, DateTime nowUtc) =>
        MatchesFilter(entry.ExternalKey, filter)
        && entry.DateStart is { } start && start >= SourceDay(nowUtc).AddDays(-EventPageFreshDays);

    /// <summary>
    /// Вносить ли скачанные итоговые протоколы в базу (решение Влада 21.12.2026). Выключено по
    /// умолчанию: внос пишет в ту базу, где идёт задача, — в ProdAdmin это прод.
    /// </summary>
    public const string ImportEnabledKey = "SourceDocsImportEnabled";

    /// <summary>Сколько протоколов внести за один прогон.</summary>
    public const string ImportPerRunKey = "SourceDocsImportPerRun";
    public const int DefaultImportPerRun = 1;
    public const int MinImportPerRun = 1;
    public const int MaxImportPerRun = 20;

    public static bool IsValidImportPerRun(int count) => count is >= MinImportPerRun and <= MaxImportPerRun;

    /// <summary>Протокол ждёт вноса: итоговый, лежит на складе, ещё не пробовали.</summary>
    public static bool NeedsImport(string kind, string status, string? blobPath, string? importStatus) =>
        kind == SourceDocKinds.FinalProtocol && status == SourceDocStatuses.Downloaded
        && blobPath is not null && importStatus is null;

    // ── Документы со страницы соревнования ────────────────────────────────────────────────

    /// <summary>Какие виды документов страницы события качать (через запятую); остальные — только в журнале.</summary>
    public const string EventDocKindsKey = "SourceDocsEventDocKinds";
    public const string DefaultEventDocKinds = "regulations,statute,entry-list";

    /// <summary>Пауза перед каждым запросом за документами события (страница или файл), мс. Решение Влада: минута.</summary>
    public const string EventDocsGapKey = "SourceDocsEventDocsGapMs";
    public const int DefaultEventDocsGapMs = 60_000;
    public const int MinEventDocsGapMs = 1_000;
    public const int MaxEventDocsGapMs = 600_000;

    /// <summary>Сколько запросов за документами события сделать за прогон (страницы + файлы); 0 — не ходить.</summary>
    public const string EventDocsPerRunKey = "SourceDocsEventDocsPerRun";
    public const int DefaultEventDocsPerRun = 10;
    public const int MinEventDocsPerRun = 0;
    public const int MaxEventDocsPerRun = 60;

    /// <summary>После стольких неудач файл события больше не пробуем (ссылка битая — не долбим источник).</summary>
    public const int EventDocMaxAttempts = 5;

    /// <summary>Сколько дней после старта страницу события перечитываем (документы появляются и меняются к старту).</summary>
    public const int EventPageFreshDays = 30;

    public static bool IsValidEventDocsGap(int ms) => ms is >= MinEventDocsGapMs and <= MaxEventDocsGapMs;
    public static bool IsValidEventDocsPerRun(int count) => count is >= MinEventDocsPerRun and <= MaxEventDocsPerRun;

    /// <summary>Список видов не пуст и каждый — вид страницы события.</summary>
    public static bool IsValidEventDocKinds(string? kinds) =>
        !string.IsNullOrWhiteSpace(kinds) && kinds.Split(',').All(k => SourceDocKinds.IsEventPageKind(k.Trim()));

    public static IReadOnlySet<string> ParseEventDocKinds(string? kinds) =>
        (kinds ?? "").Split(',').Select(k => k.Trim()).Where(SourceDocKinds.IsEventPageKind).ToHashSet(StringComparer.Ordinal);

    /// <summary>Часовой пояс источника — Москва, UTC+3 без перехода на летнее время.</summary>
    private static readonly TimeSpan SourceOffset = TimeSpan.FromHours(3);

    /// <summary>Сегодняшний день у источника (по Москве).</summary>
    public static DateOnly SourceDay(DateTime nowUtc) => DateOnly.FromDateTime(nowUtc + SourceOffset);

    /// <summary>За сколько дней до старта перечитать страницу события (0 — день старта).</summary>
    public static readonly IReadOnlyList<int> EventPageDaysBefore = [3, 1, 0];

    /// <summary>В котором часу по Москве наступает проверка дня из <see cref="EventPageDaysBefore"/>.</summary>
    public const int EventPageCheckHour = 6;

    /// <summary>Пока до старта далеко, страницу перечитываем раз в столько дней.</summary>
    public const int EventPageFarDays = 7;

    /// <summary>
    /// Страницу события пора читать (расписание по дате старта, решение Влада 22.12.2026):
    /// <list type="bullet">
    /// <item>ни разу не читали — сразу;</item>
    /// <item>старт впереди — раз в <see cref="EventPageFarDays"/> дней, а за 3 дня, за 1 день и утром
    ///   дня старта обязательно. Проверку пропустили (задача не работала) — догоняем при первом прогоне;</item>
    /// <item>старт прошёл не больше <see cref="EventPageFreshDays"/> дней назад — раз в <paramref name="gapHours"/>;</item>
    /// <item>старое соревнование или без даты — один раз: его документы не меняются.</item>
    /// </list>
    /// </summary>
    public static bool IsEventPageDue(DateTime? checkedAt, DateOnly? dateStart, DateTime nowUtc, int gapHours)
    {
        if (checkedAt is not { } at) return true;
        if (dateStart is not { } start) return false;
        var today = SourceDay(nowUtc);
        if (start < today) return start >= today.AddDays(-EventPageFreshDays) && nowUtc - at >= TimeSpan.FromHours(gapHours);

        var missedCheck = EventPageDaysBefore
            .Select(days => start.AddDays(-days).ToDateTime(new TimeOnly(EventPageCheckHour, 0)) - SourceOffset)
            .Any(check => check <= nowUtc && check > at);
        return missedCheck || nowUtc - at >= TimeSpan.FromDays(EventPageFarDays);
    }

    /// <summary>Документ события ждёт скачивания: вид разрешён настройкой, файл не скачан, попытки не исчерпаны.</summary>
    public static bool NeedsEventDownload(string kind, string status, int attempts, IReadOnlySet<string> kinds) =>
        kinds.Contains(kind) && SourceDocKinds.IsEventPageKind(kind)
        && (status == SourceDocStatuses.Seen || (status == SourceDocStatuses.Failed && attempts < EventDocMaxAttempts));

    /// <summary>
    /// Путь документа события: подпапка <c>docs</c> папки соревнования, имя — вид и подпись латиницей:
    /// <c>RUS/20261114_swim4you_…-moskva/docs/regulations_reglament-sorevnovanij.pdf</c>. Подпись, а не
    /// порядковый номер: порядок на странице меняется, когда организатор добавляет файл.
    /// <paramref name="taken"/> — пути, уже занятые другими документами соревнования (тогда «-2», «-3»).
    /// </summary>
    public static string EventDocBlobPath(
        string country, DateOnly? dateStart, string sourceKey, string externalKey, string kind, string? label,
        IReadOnlyCollection<string> taken)
    {
        var date = dateStart?.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ?? "00000000";
        var folder = $"{country.ToUpperInvariant()}/{date}_{sourceKey}_{SafeSegment(externalKey)}/docs/";
        var name = $"{kind}_{Slug(label)}";
        var path = $"{folder}{name}.pdf";
        for (var n = 2; taken.Contains(path); n++) path = $"{folder}{name}-{n}.pdf";
        return path;
    }

    private static readonly Dictionary<char, string> Translit = new()
    {
        ['а'] = "a", ['б'] = "b", ['в'] = "v", ['г'] = "g", ['д'] = "d", ['е'] = "e", ['ё'] = "e", ['ж'] = "zh",
        ['з'] = "z", ['и'] = "i", ['й'] = "j", ['к'] = "k", ['л'] = "l", ['м'] = "m", ['н'] = "n", ['о'] = "o",
        ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['у'] = "u", ['ф'] = "f", ['х'] = "h", ['ц'] = "c",
        ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "sch", ['ъ'] = "", ['ы'] = "y", ['ь'] = "", ['э'] = "e", ['ю'] = "yu", ['я'] = "ya",
    };

    /// <summary>Подпись → сегмент имени файла: кириллица латиницей, всё прочее — дефис, не длиннее 80.</summary>
    public static string Slug(string? label)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in (label ?? "").ToLowerInvariant())
        {
            if (Translit.TryGetValue(c, out var latin)) sb.Append(latin);
            else if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        var slug = sb.ToString().Trim('-');
        if (slug.Length > 80) slug = slug[..80].TrimEnd('-');
        return slug.Length == 0 ? "doc" : slug;
    }

    /// <summary>Потолок размера одного файла: самый большой протокол архива — единицы мегабайт.</summary>
    public const long MaxFileBytes = 60L * 1024 * 1024;

    public static bool IsValidCompetitionGap(int hours) => hours is >= MinCompetitionGapHours and <= MaxCompetitionGapHours;
    public static bool IsValidPerRun(int count) => count is >= MinPerRun and <= MaxPerRun;
    public static bool IsValidRequestGap(int ms) => ms is >= MinRequestGapMs and <= MaxRequestGapMs;

    /// <summary>Фильтр не пуст, не длиннее колонки и без пустых частей («a,,b» — опечатка).</summary>
    public static bool IsValidFilter(string? filter) =>
        !string.IsNullOrWhiteSpace(filter) && filter.Length <= MaxFilterLength
        && filter.Split(',').All(p => p.Trim().Length > 0);

    /// <summary>Ключ соревнования подходит под фильтр: содержит любую из частей (без регистра) или фильтр — <c>*</c>.</summary>
    public static bool MatchesFilter(string externalKey, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return false;
        foreach (var raw in filter.Split(','))
        {
            var part = raw.Trim();
            if (part.Length == 0) continue;
            if (part == "*" || externalKey.Contains(part, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>Какие виды качаем. Остальные остаются в журнале со статусом <c>seen</c>.</summary>
    public static bool IsDownloadableKind(string kind) => kind is SourceDocKinds.FinalProtocol or SourceDocKinds.Lenex;

    /// <summary>Документ ждёт скачивания: нужного вида и ещё не скачан (или прошлая попытка не удалась).</summary>
    public static bool NeedsDownload(string kind, string status) =>
        IsDownloadableKind(kind) && status is SourceDocStatuses.Seen or SourceDocStatuses.Failed;

    /// <summary>К соревнованию можно идти: ни разу не ходили или с прошлого захода прошло <paramref name="gapHours"/>.</summary>
    public static bool IsCompetitionDue(DateTime? lastPulledAt, DateTime nowUtc, int gapHours) =>
        lastPulledAt is not { } at || nowUtc - at >= TimeSpan.FromHours(gapHours);

    /// <summary>
    /// Путь в контейнере — по раскладке папки Azure (страна / папка соревнования / файл):
    /// <c>RUS/20261003_swim4you_mad-wave-challenge-2026-sankt-peterburg/final-protocol.pdf</c>.
    /// Даты нет — <c>00000000</c>. Обход входящих смотрит только <c>ISR/</c>, сюда не заходит.
    /// </summary>
    public static string BlobPath(string country, DateOnly? dateStart, string sourceKey, string externalKey, string kind)
    {
        var date = dateStart?.ToString("yyyyMMdd", CultureInfo.InvariantCulture) ?? "00000000";
        var extension = kind == SourceDocKinds.Lenex ? "lxf" : "pdf";
        return $"{country.ToUpperInvariant()}/{date}_{sourceKey}_{SafeSegment(externalKey)}/{kind}.{extension}";
    }

    /// <summary>Сколько проверок «есть ли Lenex» за один прогон: каждая — запрос к источнику с паузой.</summary>
    public const int LenexChecksPerRun = 20;

    /// <summary>
    /// Через сколько дней перепроверять соревнование, у которого Lenex не нашли. Организаторы
    /// выкладывают файл и задним числом: у Казани 2016 он датирован 2023 годом.
    /// </summary>
    public const int LenexRecheckDays = 30;

    /// <summary>Имя файла Lenex рядом с оглавлением онлайн-результатов Splash Meet Manager.</summary>
    public const string LenexFileName = "results.lxf";

    /// <summary>
    /// Адрес Lenex по адресу онлайн-результатов: оглавление Splash (<c>…/mwch_2026_ruza/index.html</c>)
    /// ссылается на <c>results.lxf</c> в той же папке. Ссылку программа ставит всегда, а файл
    /// организаторы выкладывают не всегда — поэтому адрес надо проверять. null — адрес не похож на
    /// оглавление. Схема — всегда https: старые ссылки архива бывают http.
    /// </summary>
    public static string? LenexUrlFor(string? onlineResultsUrl)
    {
        if (!Uri.TryCreate(onlineResultsUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return null;
        var path = uri.AbsolutePath;
        if (path.EndsWith("/index.html", StringComparison.OrdinalIgnoreCase)) path = path[..^"index.html".Length];
        else if (!path.EndsWith('/')) return null;
        return path.Length <= 1 ? null : $"https://{uri.Host}{path}{LenexFileName}";
    }

    /// <summary>Наличие Lenex пора проверить: ни разу не проверяли или с прошлой проверки прошло <paramref name="recheckDays"/>.</summary>
    public static bool IsLenexCheckDue(DateTime? checkedAt, DateTime nowUtc, int recheckDays) =>
        checkedAt is not { } at || nowUtc - at >= TimeSpan.FromDays(recheckDays);

    /// <summary>
    /// Статус Lenex соревнования по его документам вида <c>lenex</c> (<paramref name="lenexDocs"/> — статус
    /// и путь на складе). Скачанный остаётся скачанным, даже если ссылка пропала. Документов нет —
    /// прежний «нет» / «не проверяли» сохраняется, а прежний «есть» сбрасывается в «не проверяли».
    /// </summary>
    public static string LenexStatusOf(string current, IEnumerable<(string Status, string? BlobPath)> lenexDocs)
    {
        var present = false;
        foreach (var (status, blobPath) in lenexDocs)
        {
            if (status == SourceDocStatuses.Downloaded || blobPath is not null) return SourceLenexStatuses.Downloaded;
            if (status != SourceDocStatuses.Gone) present = true;
        }
        if (present) return SourceLenexStatuses.Present;
        return current is SourceLenexStatuses.Absent ? SourceLenexStatuses.Absent : SourceLenexStatuses.Unknown;
    }

    /// <summary>Файл начинается с подписи zip (<c>PK\x03\x04</c>): Lenex <c>.lxf</c> — это zip с одним XML.</summary>
    public static bool LooksLikeZip(ReadOnlySpan<byte> content) => content.StartsWith("PK\u0003\u0004"u8);

    /// <summary>Сегмент пути: латиница, цифры, дефис, точка, подчёркивание; остальное — дефис.</summary>
    private static string SafeSegment(string value)
    {
        var chars = value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' ? c : '-').ToArray();
        var safe = new string(chars).Trim('-', '.');
        return safe.Length == 0 ? "unknown" : safe.Length > 150 ? safe[..150] : safe;
    }

    /// <summary>Файл начинается с <c>%PDF-</c>: страница ошибки с кодом 200 не должна лечь в папку протоколом.</summary>
    public static bool LooksLikePdf(ReadOnlySpan<byte> content) => content.StartsWith("%PDF-"u8);

    /// <summary>«источник swim4you: в списке 177, по фильтру 47 (новых 4); пора 6, скачано 5, ошибок 0, ждут 12».</summary>
    public static string Summary(SourceDocsReport r)
    {
        if (r.Skipped is { } skipped) return skipped;
        var lenex = r.LenexChecked > 0 ? $"; Lenex: проверено {r.LenexChecked}, найдено {r.LenexFound}" : "";
        var import = r.Imported + r.ImportFailed + r.ImportWaiting > 0
            ? $"; внос: внесено {r.Imported}, не внесено {r.ImportFailed}, ждут {r.ImportWaiting}" : "";
        var eventDocs = r.EventPages + r.EventDocsDownloaded + r.EventDocsFailed + r.EventDocsWaiting > 0
            ? $"; документы событий: страниц {r.EventPages}, скачано {r.EventDocsDownloaded}, ошибок {r.EventDocsFailed}, ждут {r.EventDocsWaiting}" : "";
        var calendar = r.CalendarError is { } error ? $"; календарь не прочитан: {error}"
            : r.CalendarListed > 0 ? $"; календарь: в списке {r.CalendarListed}, наших {r.CalendarMatched} (новых {r.CalendarNew})" : "";
        return $"источник {r.SourceKey}: в списке {r.Listed}, по фильтру {r.Matched} (новых {r.NewCompetitions}); " +
               $"пора {r.DueCompetitions}, скачано {r.Downloaded}, ошибок {r.Failed}, ждут {r.Waiting}{calendar}{lenex}{eventDocs}{import}";
    }
}

/// <summary>
/// Итог прогона задачи <c>source-docs</c>. <paramref name="Waiting"/> — документов нужного вида, которые
/// ещё не скачаны после прогона (лимит за прогон или соревнованию не пора). <paramref name="Skipped"/> —
/// прогон не ходил в сеть (причина текстом), остальные поля нули. <paramref name="LenexChecked"/> /
/// <paramref name="LenexFound"/> — сколько соревнований проверили на файл Lenex и у скольких он нашёлся.
/// <paramref name="Imported"/> / <paramref name="ImportFailed"/> — протоколов внесено в базу и не внесено
/// за прогон, <paramref name="ImportWaiting"/> — скачанных протоколов, которые внос ещё не пробовал
/// (все три — нули, пока внос выключен). <paramref name="EventPages"/> — прочитано страниц событий,
/// <paramref name="EventDocsDownloaded"/> / <paramref name="EventDocsFailed"/> — документов событий
/// легло на склад (скачано или найдено там) и не скачалось, <paramref name="EventDocsWaiting"/> —
/// ещё ждут (страниц непрочитанных + файлов нескачанных). <paramref name="CalendarListed"/> — стартов в
/// календаре источника (0 — в этом прогоне не читали), <paramref name="CalendarMatched"/> — подошло,
/// <paramref name="CalendarNew"/> — из них новых, <paramref name="CalendarError"/> — почему не прочитан.
/// </summary>
public sealed record SourceDocsReport(
    string SourceKey, int Listed, int Matched, int NewCompetitions, int DueCompetitions,
    int Downloaded, int Failed, int Waiting, IReadOnlyList<string> Lines, string? Skipped = null,
    int LenexChecked = 0, int LenexFound = 0,
    int Imported = 0, int ImportFailed = 0, int ImportWaiting = 0,
    int EventPages = 0, int EventDocsDownloaded = 0, int EventDocsFailed = 0, int EventDocsWaiting = 0,
    int CalendarListed = 0, int CalendarMatched = 0, int CalendarNew = 0, string? CalendarError = null);
