using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Реестр наших выводов (З3б): пути совпадают с настоящими полями DTO, протокольное в реестр не попадает.</summary>
public class DerivedFieldRulesTests
{
    public static TheoryData<string, string, string> Rules()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var r in DerivedFieldRules.All) data.Add(r.Route, r.Path, r.Root.FullName!);
        return data;
    }

    /// <summary>Каждый путь проходит по JSON-именам типа ответа: опечатка или переименованное поле — красный тест.</summary>
    [Theory]
    [MemberData(nameof(Rules))]
    public void Path_resolves_against_response_type(string route, string path, string rootName)
    {
        var rule = DerivedFieldRules.All.Single(r => r.Route == route && r.Path == path && r.Root.FullName == rootName);
        Assert.True(Resolves(rule.Root, rule.Path), $"{route}: путь «{path}» не найден в {rule.Root.Name}");
    }

    [Fact]
    public void No_duplicate_rules()
    {
        var dupes = DerivedFieldRules.All.GroupBy(r => (r.Route.ToLowerInvariant(), r.Path)).Where(g => g.Count() > 1)
            .Select(g => g.Key).ToList();
        Assert.Empty(dupes);
    }

    /// <summary>Р76: напечатанное в протоколе не урезается никогда — ни у строки, ни у карточки заплыва.</summary>
    [Theory]
    [InlineData("time")]
    [InlineData("time_ms")]
    [InlineData("position")]
    [InlineData("place")]
    [InlineData("points")]
    [InlineData("international_points")]
    [InlineData("club_points")]
    [InlineData("first_name")]
    [InlineData("last_name")]
    [InlineData("club")]
    [InlineData("heat")]
    [InlineData("lane")]
    [InlineData("time_split")]
    [InlineData("suspect_reason")]
    [InlineData("medals")]
    [InlineData("top_clubs")]
    public void Protocol_fields_are_never_stripped(string field)
    {
        Assert.DoesNotContain(DerivedFieldRules.All, r => r.Path.Split('.')[^1] == field);
    }

    [Theory]
    [InlineData("/api/results", 5)]
    [InlineData("/API/Results", 5)]
    [InlineData("/api/results/123", 5)]
    [InlineData("/api/swimmers/42/swims", 2)]
    [InlineData("/api/swimmers/42", 2)]
    [InlineData("/api/normative-standards", 1)]
    [InlineData("/api/hub-groups/dolphins/results", 5)]
    [InlineData("/api/hub-groups/dolphins", 15)]
    [InlineData("/api/records", 1)]   // только наш флаг pending_update, сам справочник — данные федерации
    [InlineData("/api/clubs/7/roster", 0)]
    [InlineData("/api/start-list/1", 0)]
    [InlineData("/swimmers/42", 0)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    public void For_matches_route_template(string? path, int count)
    {
        Assert.Equal(count, DerivedFieldRules.For(path).Count);
    }

    /// <summary>Уровень и SB-бейдж клиент считает сам — их входы обязаны быть в реестре, иначе урезание мимо.</summary>
    [Fact]
    public void Client_side_level_and_sb_inputs_are_covered()
    {
        Assert.Contains(DerivedFieldRules.For("/api/normative-standards"), r => r.Path == "$");
        Assert.Contains(DerivedFieldRules.For("/api/season-best/table"), r => r.Path == "data");
    }

    // ---- Обход типа по пути ----

    private static bool Resolves(Type type, string path)
    {
        if (path == "$") return true;
        var current = type;
        foreach (var raw in path.Split('.'))
        {
            var each = raw.EndsWith("[]", StringComparison.Ordinal);
            var name = each ? raw[..^2] : raw;
            if (name.Length > 0)
            {
                var prop = JsonProperty(current, name);
                if (prop is null) return false;
                current = Unwrap(prop.PropertyType);
            }
            if (each)
            {
                var element = ElementType(current);
                if (element is null) return false;
                current = element;
            }
        }
        return true;
    }

    private static PropertyInfo? JsonProperty(Type type, string jsonName) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always })
            .FirstOrDefault(p => (p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? p.Name) == jsonName);

    private static Type Unwrap(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    private static Type? ElementType(Type t)
    {
        if (t.IsArray) return t.GetElementType();
        if (t == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(t)) return null;
        var enumerable = t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? t
            : t.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerable?.GetGenericArguments()[0];
    }

    /// <summary>Сам тест обхода: пустой путь к несуществующему полю не проходит.</summary>
    [Fact]
    public void Resolver_rejects_unknown_fields()
    {
        Assert.False(Resolves(typeof(ResultsPageDto), "data[].no_such_field"));
        Assert.False(Resolves(typeof(ResultsPageDto), "total[].record"));
        Assert.True(Resolves(typeof(ResultsPageDto), "data[].record"));
    }
}
