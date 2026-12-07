using System.Text.Json;
using System.Text.Json.Nodes;
using Swimm.Application.Mapping;
using Neutral = Swimm.Application.Mapping.DerivedFieldRules.Neutral;

namespace Swimm.API.Hosting;

/// <summary>
/// Урезание готового JSON-ответа ступени 2 «без наших выводов» (З3б, <c>docs/plans/api-scrape-protection-plan.md</c>):
/// значения по путям реестра <see cref="DerivedFieldRules"/> заменяются нейтральными (<c>[]</c>, <c>0</c>,
/// <c>false</c>, <c>null</c>). Работает по тексту ответа — значит, после кэша: кэш хранит полный ответ, урезается
/// копия для клиента.
/// <para>Остальное не трогается: порядок свойств, числа, строки. Экранирование — по умолчанию System.Text.Json
/// (как у <c>CachedJson</c>), иврит и в урезанном ответе <c>\uXXXX</c>. Ничего не поменялось — возвращается исходная
/// строка.</para>
/// </summary>
public static class DerivedFieldStripper
{
    /// <summary>
    /// Урезанная копия <paramref name="json"/> ответа на <paramref name="path"/> и сколько значений заменено (уже
    /// нейтральные не считаются). Не JSON или правил нет — как есть с нулём: урезание не должно ронять ответ.
    /// </summary>
    public static (string Json, int Replaced) Strip(string? path, string json)
    {
        var rules = DerivedFieldRules.For(path);
        if (rules.Count == 0 || string.IsNullOrWhiteSpace(json)) return (json, 0);

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException)
        {
            return (json, 0);
        }
        if (root is null) return (json, 0);

        var replaced = 0;
        foreach (var rule in rules)
        {
            if (rule.Path == "$")
            {
                var neutral = NeutralOf(root, rule.Neutral);
                if (!JsonNode.DeepEquals(root, neutral)) { root = neutral; replaced++; }
                if (root is null) break; // ответ целиком — null, дальше идти некуда
                continue;
            }
            replaced += Apply(root, rule.Path.Split('.'), 0, rule.Neutral);
        }
        return replaced == 0 ? (json, 0) : (root?.ToJsonString() ?? "null", replaced);
    }

    /// <summary>Идёт по пути; <c>x[]</c> — в каждый элемент массива <c>x</c>, <c>[]</c> — в каждый элемент текущего массива.</summary>
    private static int Apply(JsonNode? node, string[] segments, int i, Neutral neutral)
    {
        var segment = segments[i];
        var each = segment.EndsWith("[]", StringComparison.Ordinal);
        var name = each ? segment[..^2] : segment;

        JsonNode? target;
        if (name.Length == 0) target = node; // «[]» — сам текущий массив
        else
        {
            if (node is not JsonObject obj || !obj.TryGetPropertyValue(name, out var value)) return 0;
            if (i == segments.Length - 1 && !each)
            {
                var replacement = NeutralOf(value, neutral);
                if (JsonNode.DeepEquals(value, replacement)) return 0;
                obj[name] = replacement;
                return 1;
            }
            target = value;
        }

        if (!each) return Apply(target, segments, i + 1, neutral);
        if (target is not JsonArray array || i == segments.Length - 1) return 0;
        var replaced = 0;
        foreach (var item in array) replaced += Apply(item, segments, i + 1, neutral);
        return replaced;
    }

    /// <summary>Нейтральное значение того же вида, что <paramref name="value"/>.</summary>
    private static JsonNode? NeutralOf(JsonNode? value, Neutral neutral)
    {
        if (neutral == Neutral.Null || value is null) return null;
        return value switch
        {
            JsonArray => new JsonArray(),
            JsonObject => new JsonObject(),
            JsonValue v => v.GetValueKind() switch
            {
                JsonValueKind.Number => JsonValue.Create(0),
                JsonValueKind.True or JsonValueKind.False => JsonValue.Create(false),
                JsonValueKind.String => JsonValue.Create(""),
                _ => null,
            },
            _ => null,
        };
    }
}
