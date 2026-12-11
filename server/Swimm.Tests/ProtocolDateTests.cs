using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Validation;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Р141 (docs/data-integrity.md): у заплывов однодневного протокола напечатан не тот день, а
/// календарь федерации и старт-лист сходятся на другом. Живой случай — «גביע קרן טנדלר»
/// (compID 16929): шапка, календарь и старт-лист — 10/12/2026, у каждого заплыва — 09/12/2026;
/// соревнование легло на 9 декабря и пропало со страницы 10-го.
/// </summary>
public class ProtocolDateTests
{
    private const int CompId = 16929;
    private static readonly DateTime Dec10 = new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);

    // ── правило ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Tendler_CalendarAndStartListAgree_FileDateIsCorrected()
    {
        var f = ProtocolDateRule.Detect(["09/12/2026"], Dec10, Dec10, [Dec10.AddHours(9), Dec10.AddHours(11)]);

        Assert.NotNull(f);
        Assert.Equal("09/12/2026", f.FileDate);
        Assert.Equal("10/12/2026", f.WitnessDate);
        Assert.StartsWith(ProtocolDateRule.Marker, f.Message);
    }

    [Fact]
    public void NoFinding_WhenFileDateMatches() =>
        Assert.Null(ProtocolDateRule.Detect(["10/12/2026"], Dec10, Dec10, [Dec10.AddHours(9)]));

    [Fact]
    public void NoFinding_WhenFileHasSeveralDates() =>
        Assert.Null(ProtocolDateRule.Detect(["09/12/2026", "10/12/2026"], Dec10, Dec10, [Dec10.AddHours(9)]));

    [Fact]
    public void NoFinding_WhenCalendarIsMultiDay() =>
        // Многодневка: дата заплыва — единственный способ разложить события по дням.
        Assert.Null(ProtocolDateRule.Detect(["09/12/2026"], Dec10, Dec10.AddDays(1), [Dec10.AddHours(9)]));

    [Fact]
    public void NoFinding_WhenNoStartList() =>
        // Один календарь — не свидетель: у перенесённого старта он держит старую дату.
        Assert.Null(ProtocolDateRule.Detect(["13/11/2026"], Dec10, Dec10, []));

    [Fact]
    public void NoFinding_WhenStartListDisagreesWithCalendar() =>
        // #1891: календарь 20/11, старт-лист и протокол 21/11 — прав протокол.
        Assert.Null(ProtocolDateRule.Detect(["21/11/2026"],
            new DateTime(2026, 11, 20), new DateTime(2026, 11, 20), [new DateTime(2026, 11, 21, 9, 0, 0)]));

    [Fact]
    public void NoFinding_WhenStartListSpansTwoDays() =>
        Assert.Null(ProtocolDateRule.Detect(["09/12/2026"], Dec10, Dec10, [Dec10.AddHours(9), Dec10.AddDays(1)]));

    [Fact]
    public void NoFinding_WhenNotInCalendar() =>
        Assert.Null(ProtocolDateRule.Detect(["09/12/2026"], null, null, [Dec10.AddHours(9)]));

    // ── база: превью и импорт ────────────────────────────────────────────────────

    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private sealed class NullCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveAsync(string key) => Task.CompletedTask;
        public Task InvalidateAllAsync() => Task.CompletedTask;
    }

    private const string Name = "גביע קרן טנדלר";

    private static Stream File(string date, int count = 10) =>
        new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            Enumerable.Range(0, count).Select(i => (object)new
            {
                country = "ISR",
                competition = Name,
                date,
                event_style_name = "Freestyle",
                event_style_len = "50",
                event_style_gender = "male",
                pool_type = "25m",
                position = i + 1,
                heat = i / 8 + 1,
                lane = i % 8 + 1,
                last_name = $"a{i}",
                first_name = "Tal",
                birth_year = 2012,
                club = "Club",
                time = $"00:{30 + i:00}.00"
            }).ToList())));

    /// <summary>Свидетели: строка календаря на 10/12 и заплывы старт-листа в 10:34 и 23:30 местного.</summary>
    private static async Task SeedWitnessesAsync(SwimmDbContext db, bool startList = true)
    {
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition
        {
            OrgCompId = CompId, Name = $"{Name} - 10/12/2026", DateStart = Dec10, DateEnd = Dec10
        });
        if (startList)
        {
            // 21:30 UTC — это 23:30 по Израилю, всё ещё 10-е: день считается по местным часам.
            foreach (var (lane, at) in new[] { (1, Dec10.AddHours(8).AddMinutes(34)), (2, Dec10.AddHours(21).AddMinutes(30)) })
                db.CompetitionEntries.Add(new CompetitionEntry
                {
                    OrgCompId = CompId, CompDate = new DateTime(2026, 12, 10), CompName = Name,
                    SwimmerId = lane, ClubId = 1, StyleId = 1, Distance = "50", Gender = "male",
                    OrgDisciplineId = -1, Heat = 1, Lane = lane, HeatStartAt = at
                });
        }
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Import_Tendler_LandsOnCalendarDay()
    {
        await using var db = CreateDb(nameof(Import_Tendler_LandsOnCalendarDay));
        await SeedWitnessesAsync(db);

        var r = await new JsonImportService(db, new NullCache()).ImportAsync(
            File("09/12/2026"), "isrorg-16929-loglig-16322-he.pdf", null, null, CompId);

        Assert.Equal(10, r.Created);
        Assert.Equal("10/12/2026", (await db.Competitions.SingleAsync()).Date);
        Assert.All(await db.Results.ToListAsync(), x => Assert.Equal(new DateTime(2026, 12, 10), x.CompetitionDate));
        Assert.Contains(r.DiagnosticLog, l => l.StartsWith(ProtocolDateRule.Marker));
    }

    [Fact]
    public async Task Import_WithoutStartList_KeepsFileDate()
    {
        await using var db = CreateDb(nameof(Import_WithoutStartList_KeepsFileDate));
        await SeedWitnessesAsync(db, startList: false);

        var r = await new JsonImportService(db, new NullCache()).ImportAsync(
            File("09/12/2026"), "x.pdf", null, null, CompId);

        Assert.Equal(10, r.Created);
        Assert.Equal("09/12/2026", (await db.Competitions.SingleAsync()).Date);
    }

    [Fact]
    public async Task Preview_FindsCorrectedDay_AndKeepsFileDateInAnswer()
    {
        // Перезабор: день уже лежит датой 10/12, файл по-прежнему печатает 09/12. Превью обязано
        // узнать свой день (иначе «Перезатянуть» не взведёт перезапись) и сказать, что дату поправило.
        await using var db = CreateDb(nameof(Preview_FindsCorrectedDay_AndKeepsFileDateInAnswer));
        await SeedWitnessesAsync(db);
        var svc = new JsonImportService(db, new NullCache());
        await svc.ImportAsync(File("09/12/2026"), "x.pdf", null, null, CompId);
        var day = await db.Competitions.SingleAsync();

        var match = Assert.Single(await svc.FindExistingCompetitionsAsync(
            [new ParsedCompetitionSummary(Name, "09/12/2026", 10, "25m")], CompId));

        Assert.Equal(day.Id, match.ExistingCompetitionId);
        Assert.Equal("09/12/2026", match.Date);
        Assert.StartsWith(ProtocolDateRule.Marker, match.MatchWarning);
    }
}
