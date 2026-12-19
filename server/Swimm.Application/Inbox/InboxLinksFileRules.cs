using System.Globalization;
using System.Text.Json;
using Swimm.Application.Dtos;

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

    /// <summary>
    /// Попытки по файлу <paramref name="key"/> (<c>SL_ALL</c>): поля верхнего уровня <c>SL_ALL_checkedAt</c>,
    /// <c>SL_ALL_attemptDate</c>, <c>SL_ALL_attemptsToday</c> (регистр не важен). null — ни одного поля нет.
    /// </summary>
    public static InboxAttempts? Attempts(string? json, string key)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object ? Attempts(doc.RootElement, key + "_") : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Попытки по карточкам пловцов — файл <c>ISR/_cards/links.json</c>: ключ — loglig-id игрока, значение —
    /// объект с <c>checkedAt</c>, <c>attemptDate</c>, <c>attemptsToday</c>.
    /// </summary>
    public static IReadOnlyDictionary<int, InboxAttempts> CardAttempts(string? json)
    {
        var result = new Dictionary<int, InboxAttempts>();
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                if (!int.TryParse(p.Name.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) continue;
                if (Attempts(p.Value, "") is { } a) result[id] = a;
            }
        }
        catch (JsonException)
        {
            // не JSON — попыток нет
        }
        return result;
    }

    private static InboxAttempts? Attempts(JsonElement obj, string prefix)
    {
        DateTimeOffset? checkedAt = null;
        DateOnly? date = null;
        var count = 0;
        var found = false;
        foreach (var p in obj.EnumerateObject())
        {
            var name = p.Name.Trim();
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            switch (name[prefix.Length..].ToLowerInvariant())
            {
                case "checkedat":
                    found = true;
                    if (p.Value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(p.Value.GetString(),
                            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t))
                        checkedAt = t;
                    break;
                case "attemptdate":
                    found = true;
                    if (p.Value.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(p.Value.GetString()?.Trim(),
                            "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        date = d;
                    break;
                case "attemptstoday":
                    found = true;
                    if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt32(out var n))
                        count = Math.Clamp(n, 0, 1000);
                    break;
            }
        }
        return found ? new InboxAttempts(checkedAt, date, count) : null;
    }
}
