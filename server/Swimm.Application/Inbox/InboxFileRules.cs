namespace Swimm.Application.Inbox;

/// <summary>
/// Лимиты на файл из папки (docs/plans/azure-inbox-plan.md §1): SAS друга их сам не держит,
/// проверяет обход. Чистые функции, без I/O.
/// </summary>
public static class InboxFileRules
{
    /// <summary>Не больше 20 МБ (включительно).</summary>
    public const long MaxSizeBytes = 20L * 1024 * 1024;

    /// <summary>Сигнатура PDF.</summary>
    public static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();

    /// <summary>Причина отказа по размеру (до чтения файла); null — размер годится.</summary>
    public static string? RejectBySize(long size)
    {
        if (size <= 0) return "пустой файл";
        if (size > MaxSizeBytes) return "больше 20 МБ";
        return null;
    }

    /// <summary>Причина отказа по содержимому; null — похоже на PDF.</summary>
    public static string? RejectByContent(ReadOnlySpan<byte> head)
    {
        if (head.Length == 0) return "пустой файл";
        return head.StartsWith(PdfSignature) ? null : "не PDF";
    }
}
