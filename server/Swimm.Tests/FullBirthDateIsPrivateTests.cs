using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Полная дата рождения не выходит наружу (Влад, 23.12.2026: «не выведем его, проверим DTO»; Р147). На сайте и
/// в API — только год. Упал тест — не расширяй список исключений, а убери дату из ответа.
/// </summary>
public class FullBirthDateIsPrivateTests
{
    private static readonly Assembly[] Answers = [typeof(DataCheckItem).Assembly, typeof(Swimm.API.Controllers.SwimmersAdminController).Assembly];

    private static IEnumerable<Type> Types => Answers.SelectMany(a => a.GetTypes())
        .Where(t => t.GetCustomAttribute<CompilerGeneratedAttribute>() is null);

    [Fact]
    public void NoAnswerTypeCarriesAFullBirthDate()
    {
        var leaks = Types.SelectMany(t => t.GetProperties().Select(p => (Type: t, p.Name, Kind: Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType)))
            .Where(p => p.Name.Contains("Birth", StringComparison.OrdinalIgnoreCase)
                        && (p.Kind == typeof(DateOnly) || p.Kind == typeof(DateTime) || p.Kind == typeof(DateTimeOffset)
                            || p.Name.Contains("Date", StringComparison.OrdinalIgnoreCase)))
            .Select(p => $"{p.Type.Name}.{p.Name}").ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public void NoDtoExposesTheSwimmerEntity()
    {
        Type[] entities = [typeof(Swimmer), typeof(ResultRecord), typeof(RelayMember)];
        var leaks = Types.Where(t => t.Namespace?.StartsWith("Swimm.Application.Dtos", StringComparison.Ordinal) == true)
            .SelectMany(t => t.GetProperties().Select(p => (Type: t, Property: p)))
            .Where(p => Flatten(p.Property.PropertyType).Any(entities.Contains))
            .Select(p => $"{p.Type.Name}.{p.Property.Name}").ToList();

        Assert.Empty(leaks);
    }

    [Fact]
    public void SwimmerEntity_SerializedByMistake_HidesTheDate()
    {
        var json = JsonSerializer.Serialize(new Swimmer { BirthYear = 2015, FullBirthDate = new DateOnly(2015, 3, 14) });

        Assert.Contains("2015", json);
        Assert.DoesNotContain("FullBirthDate", json);
        Assert.DoesNotContain("03-14", json);
    }

    /// <summary>Анонимные ответы контроллеров отражением не поймать — смотрим, что слой ответов поле не называет.</summary>
    [Fact]
    public void ApiAndRepositories_NeverNameTheField()
    {
        var server = Path.GetDirectoryName(Path.GetDirectoryName(Here()))!;
        string[] folders = ["Swimm.API/Controllers", "Swimm.API/Pages", "Swimm.API/Services", "Swimm.Application/Dtos", "Swimm.Infrastructure/Repositories"];
        var leaks = folders.Select(f => Path.Combine(server, f))
            .SelectMany(f => Directory.EnumerateFiles(f, "*.cs*", SearchOption.AllDirectories))
            .Where(f => File.ReadAllText(f).Contains("FullBirthDate", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToList();

        Assert.Empty(leaks);
    }

    private static string Here([CallerFilePath] string path = "") => path;

    private static IEnumerable<Type> Flatten(Type t) =>
        t.IsArray ? Flatten(t.GetElementType()!) : t.GetGenericArguments().SelectMany(Flatten).Prepend(t);
}
