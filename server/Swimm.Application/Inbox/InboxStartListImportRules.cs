using Swimm.Application.Abstractions;

namespace Swimm.Application.Inbox;

/// <summary>
/// Занесение стартового листа из папки (И2, docs/plans/azure-inbox-plan.md §9): какие файлы берём и что
/// считаем уже сделанным. Чистые функции, без I/O.
/// </summary>
public static class InboxStartListImportRules
{
    /// <summary><c>Sys_InboxFiles.Kind</c> версии, которую занесение уже разобрало (удачно или с отказом).</summary>
    public const string Kind = "start-list";

    /// <summary>Не больше стольких файлов за проход; остальные — в следующий (разбор PDF — память и секунды).</summary>
    public const int MaxPerRun = 5;

    /// <summary>Версию, на которой проход упал не по вине файла (база, сеть), повторяем не раньше чем через столько.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    /// <summary>compID, если файл — стартовый лист папки соревнования; иначе null.</summary>
    public static int? CompIdOf(InboxBlob blob)
    {
        if (InboxPathRules.Parse(blob.Path) is not { OrgCompId: int compId } info) return null;
        return InboxDownloadRules.KeyOf(info.FileName) == InboxDownloadRules.StartListAll ? compId : null;
    }

    /// <summary>Итог занесения годится: заявки записаны (<c>ok</c> / <c>partial</c>). Остальное — отказ файлу.</summary>
    public static bool Accepted(string status) => status is "ok" or "partial";

    /// <summary>Причина отказа одной строкой, не длиннее поля <c>Note</c>.</summary>
    public static string Note(string? text)
    {
        var first = (text ?? "").Split('\n', 2)[0].Trim();
        if (first.Length == 0) first = "файл не принят";
        return first.Length <= 500 ? first : first[..500];
    }
}
