namespace Swimm.Application.Sources;

/// <summary>
/// Карточка «Документы источников» дашборда /Admin (docs/admin-pages/index.md п. 13): что задача
/// <c>source-docs</c> знает про итоговые протоколы внешних источников и что с ними сделано.
/// Считаются только документы вида <see cref="SourceDocKinds.FinalProtocol"/> — остальное задача не качает.
/// </summary>
/// <param name="Enabled">Расписание включено (<c>SourceDocsEnabled</c>).</param>
/// <param name="StoreConfigured">Склад задан (адрес хранилища или локальная папка).</param>
/// <param name="Store">Куда пишет — <c>ISourceDocumentStore.Describe</c>.</param>
/// <param name="Filter">Какие соревнования берёт (<c>SourceDocsFilter</c>).</param>
/// <param name="Tone"><c>ok</c> / <c>warning</c> / <c>neutral</c> — <see cref="SourceDocsCardRules.Tone"/>.</param>
/// <param name="Reasons">Почему жёлтая; пусто — причин нет.</param>
/// <param name="Totals">Сумма по всем источникам.</param>
/// <param name="LastRun">Последний прогон по журналу; null — ещё не запускалась.</param>
/// <param name="RecentFailed">До <see cref="SourceDocsCardRules.FailedShown"/> последних неудач.</param>
/// <param name="RecentDownloaded">До <see cref="SourceDocsCardRules.DownloadedShown"/> последних скачанных.</param>
/// <param name="Lenex">Счёт соревнований по статусу файла Lenex.</param>
public sealed record SourceDocsCard(
    bool Enabled, bool StoreConfigured, string Store, string Filter,
    string Tone, IReadOnlyList<string> Reasons,
    SourceDocsCardCounts Totals, IReadOnlyList<SourceDocsCardSource> Sources,
    SourceDocsCardRun? LastRun,
    IReadOnlyList<SourceDocsCardFailed> RecentFailed,
    IReadOnlyList<SourceDocsCardDownloaded> RecentDownloaded,
    SourceDocsCardLenex Lenex);

/// <summary>
/// Файлы Lenex по соревнованиям (<c>Sys_SourceCompetitions.LenexStatus</c>): сколько ещё не проверено,
/// где файла нет, где есть и не скачан, где скачан.
/// </summary>
public sealed record SourceDocsCardLenex(int Unknown, int Absent, int Present, int Downloaded);

/// <summary>
/// Счёт итоговых протоколов. <paramref name="Total"/> — живые ссылки (скачано + ждут + ошибок);
/// <paramref name="Gone"/> — пропавшие со страницы источника, в <paramref name="Total"/> не входят.
/// </summary>
public sealed record SourceDocsCardCounts(
    int Competitions, int Total, int Downloaded, int Waiting, int Failed, int Gone, long DownloadedBytes);

public sealed record SourceDocsCardSource(string SourceKey, SourceDocsCardCounts Counts);

/// <summary>Последний прогон задачи (UTC): итог строкой или ошибка, кем запущен и откуда.</summary>
public sealed record SourceDocsCardRun(
    DateTime StartedAt, DateTime FinishedAt, bool Success, string Trigger, string? Summary, string? Error, string? RunBy);

public sealed record SourceDocsCardFailed(
    string SourceKey, string Competition, string Url, string? Error, int Attempts, DateTime? LastAttemptAt);

public sealed record SourceDocsCardDownloaded(
    string SourceKey, string Competition, string? BlobPath, long? Size, DateTime? DownloadedAt);

/// <summary>Правила карточки: счёт по статусам и цвет. Чистые функции; чтение базы — в сервисе сводки.</summary>
public static class SourceDocsCardRules
{
    public const int FailedShown = 10;
    public const int DownloadedShown = 5;

    public const string ToneOk = "ok";
    public const string ToneWarning = "warning";
    public const string ToneNeutral = "neutral";

    /// <summary>Счёт по статусам документов нужного вида (<paramref name="docs"/> — статус и размер).</summary>
    public static SourceDocsCardCounts Count(int competitions, IEnumerable<(string Status, long? Size)> docs)
    {
        int downloaded = 0, waiting = 0, failed = 0, gone = 0;
        long bytes = 0;
        foreach (var (status, size) in docs)
        {
            switch (status)
            {
                case SourceDocStatuses.Downloaded: downloaded++; bytes += size ?? 0; break;
                case SourceDocStatuses.Seen: waiting++; break;
                case SourceDocStatuses.Failed: failed++; break;
                case SourceDocStatuses.Gone: gone++; break;
            }
        }
        return new SourceDocsCardCounts(competitions, downloaded + waiting + failed, downloaded, waiting, failed, gone, bytes);
    }

    /// <summary>Счёт соревнований по статусу Lenex.</summary>
    public static SourceDocsCardLenex CountLenex(IEnumerable<string> statuses)
    {
        int unknown = 0, absent = 0, present = 0, downloaded = 0;
        foreach (var status in statuses)
        {
            switch (status)
            {
                case SourceLenexStatuses.Absent: absent++; break;
                case SourceLenexStatuses.Present: present++; break;
                case SourceLenexStatuses.Downloaded: downloaded++; break;
                default: unknown++; break;
            }
        }
        return new SourceDocsCardLenex(unknown, absent, present, downloaded);
    }

    /// <summary>
    /// Причины жёлтого: есть неудачные файлы, последний прогон упал, задача включена без склада.
    /// Выключенная задача без склада — не причина: так выглядит любая база, где задачу не запускали.
    /// </summary>
    public static IReadOnlyList<string> Reasons(bool enabled, bool storeConfigured, string store, SourceDocsCardCounts totals, SourceDocsCardRun? lastRun)
    {
        var reasons = new List<string>();
        if (totals.Failed > 0) reasons.Add($"Не скачалось файлов: {totals.Failed}");
        if (lastRun is { Success: false }) reasons.Add($"Последний прогон упал: {lastRun.Error ?? "причина не записана"}");
        if (enabled && !storeConfigured) reasons.Add($"Задача включена, а склад документов {store}");
        return reasons;
    }

    /// <summary>Жёлтая — есть причины; серая — задача выключена и ни одного протокола ещё не видела; иначе зелёная.</summary>
    public static string Tone(bool enabled, SourceDocsCardCounts totals, IReadOnlyList<string> reasons) =>
        reasons.Count > 0 ? ToneWarning
        : !enabled && totals.Total == 0 ? ToneNeutral
        : ToneOk;
}
