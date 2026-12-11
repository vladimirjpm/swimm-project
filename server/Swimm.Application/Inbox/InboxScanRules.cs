using Swimm.Application.Abstractions;

namespace Swimm.Application.Inbox;

/// <summary>
/// Обход папки Azure (docs/plans/azure-inbox-plan.md §9, И1): выключатель, потолок и хвост в строку итога
/// задачи. Чистые функции — решение «звать ли обход» проверяется без фоновой службы.
/// </summary>
public static class InboxScanRules
{
    /// <summary>Выключатель обхода (/Admin/Settings), умолчание false.</summary>
    public const string EnabledKey = "AzureInboxScanEnabled";

    /// <summary>Не больше стольких новых записей за обход; остальное — в следующий заход.</summary>
    public const int MaxNewPerScan = 50;

    /// <summary>Выключатель включён в настройках.</summary>
    public static bool IsEnabled(ISettingsService settings) => settings.GetValue(EnabledKey, false);

    /// <summary>
    /// Хвост слота: выключено — пусто, обход (и Blob) не вызывается вовсе; включено — обход и его хвост.
    /// Сбой обхода слот не роняет (хвост «сбой — …»); отмена идёт наверх. <paramref name="onFailure"/> — для лога.
    /// </summary>
    public static async Task<string> RunTailAsync(
        bool enabled, Func<CancellationToken, Task<InboxScanReport>> scan, CancellationToken ct, Action<Exception>? onFailure = null)
    {
        if (!enabled) return "";
        try
        {
            return Tail(await scan(ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            onFailure?.Invoke(ex);
            return FailureTail(ex);
        }
    }

    /// <summary>Хвост строки итога: <c> | папка: новых 2, дублей 1, отказов 0</c>; пусто — нечего писать.</summary>
    public static string Tail(InboxScanReport report)
    {
        if (!report.Configured) return " | папка: не настроена";
        var text = $" | папка: новых {report.New}, дублей {report.Duplicates}, отказов {report.Failed}";
        if (report.Deferred > 0) text += $", ещё ждут {report.Deferred}";
        return text;
    }

    /// <summary>Хвост при сбое обхода: первая строка текста ошибки.</summary>
    public static string FailureTail(Exception ex)
    {
        var first = (ex.Message ?? "").Split('\n', 2)[0].Trim();
        return $" | папка: сбой — {first}";
    }
}
