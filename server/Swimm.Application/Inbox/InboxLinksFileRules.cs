using System.Globalization;
using System.Text.Json;

namespace Swimm.Application.Inbox;

/// <summary>
/// Разбор служебного файла папки <c>links.json</c> (<see cref="InboxPathRules.LinksFile"/>). Пока из него
/// берём одно: loglig-id соревнования (Влад, 19.12.2026) — если он там появился, а в базе его нет, записываем.
/// Чистые функции, без I/O.
/// </summary>
public static class InboxLinksFileRules
{
    /// <summary>Больше — не наш файл, не читаем.</summary>
    public const long MaxSizeBytes = 64 * 1024;

    /// <summary>Имена ключа без учёта регистра: <c>logligId</c>, <c>loglig_id</c>, <c>loglig</c>.</summary>
    private static readonly string[] Keys = ["logligid", "loglig_id", "loglig"];

    /// <summary>
    /// loglig-id из содержимого файла: ключ верхнего уровня, значение — число или строка из цифр
    /// (<c>{"logligId": 16175}</c>). null — ключа нет, значение не число, файл не JSON-объект.
    /// </summary>
    public static int? LogligId(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!Keys.Contains(p.Name.Trim().ToLowerInvariant())) continue;
                var id = p.Value.ValueKind switch
                {
                    JsonValueKind.Number when p.Value.TryGetInt32(out var n) => n,
                    JsonValueKind.String when int.TryParse(p.Value.GetString()?.Trim(), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var n) => n,
                    _ => 0,
                };
                if (id is > 0 and < 10_000_000) return id;
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
