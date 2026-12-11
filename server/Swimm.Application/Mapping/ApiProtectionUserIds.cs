using System.Globalization;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Id вошедших клиентов страницы /Admin/ApiProtection — из всех трёх таблиц (клиенты, подозрительные, ступени),
/// чтобы одним запросом достать их имена. Id в записях сайта — текст с прода: не число — пропускаем.
/// </summary>
public static class ApiProtectionUserIds
{
    public static IReadOnlyCollection<int> Collect(ApiProtectionOverview overview)
    {
        var ids = new HashSet<int>();
        foreach (var c in overview.Clients) Add(ids, c.UserId);
        foreach (var s in overview.Suspects) Add(ids, s.UserId);
        foreach (var d in overview.Degrades) Add(ids, d.UserId);
        return ids;
    }

    /// <summary>Имена под те же текстовые ключи, какими id пришли в записях.</summary>
    public static IReadOnlyDictionary<string, string> ToKeys(IReadOnlyDictionary<int, string> names) =>
        names.ToDictionary(p => p.Key.ToString(CultureInfo.InvariantCulture), p => p.Value);

    private static void Add(HashSet<int> ids, string? text)
    {
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id)) ids.Add(id);
    }
}
