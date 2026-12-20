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

    public const string Other = "other";

    public static readonly IReadOnlyList<string> All = [FinalProtocol, OnlineResults, Other];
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
    public static bool IsDownloadableKind(string kind) => kind == SourceDocKinds.FinalProtocol;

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
        return $"{country.ToUpperInvariant()}/{date}_{sourceKey}_{SafeSegment(externalKey)}/{kind}.pdf";
    }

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
        return $"источник {r.SourceKey}: в списке {r.Listed}, по фильтру {r.Matched} (новых {r.NewCompetitions}); " +
               $"пора {r.DueCompetitions}, скачано {r.Downloaded}, ошибок {r.Failed}, ждут {r.Waiting}";
    }
}

/// <summary>
/// Итог прогона задачи <c>source-docs</c>. <paramref name="Waiting"/> — документов нужного вида, которые
/// ещё не скачаны после прогона (лимит за прогон или соревнованию не пора). <paramref name="Skipped"/> —
/// прогон не ходил в сеть (причина текстом), остальные поля нули.
/// </summary>
public sealed record SourceDocsReport(
    string SourceKey, int Listed, int Matched, int NewCompetitions, int DueCompetitions,
    int Downloaded, int Failed, int Waiting, IReadOnlyList<string> Lines, string? Skipped = null);
