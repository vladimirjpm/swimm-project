using Microsoft.EntityFrameworkCore;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Пометка «затянуто без loglig.com:2053» (Competitions.Loglig2053SkippedAt, 09.12.2026): импорт при закрытом
/// :2053 ставит, при открытом снимает; повторная пометка время не двигает. И итоги задач при закрытом :2053.
/// </summary>
public class CompetitionLoglig2053MarksTests
{
    private static SwimmDbContext Db(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name).Options);

    [Fact]
    public async Task ImportClosed_Marks_ImportOpen_Clears_MarkKeepsFirstTime()
    {
        await using var db = Db(nameof(ImportClosed_Marks_ImportOpen_Clears_MarkKeepsFirstTime));
        db.Competitions.AddRange(new Competition { Id = 1, Name = "A", Date = "09/12/2026" },
            new Competition { Id = 2, Name = "B", Date = "08/12/2026" });
        await db.SaveChangesAsync();

        await CompetitionLoglig2053Marks.StampAfterImportAsync(db, [1, 2], loglig2053Open: false);
        var first = (await db.Competitions.AsNoTracking().SingleAsync(c => c.Id == 1)).Loglig2053SkippedAt;
        Assert.NotNull(first);

        Assert.Equal(0, await new CompetitionLoglig2053Marks(db).MarkAsync([1]));
        Assert.Equal(first, (await db.Competitions.AsNoTracking().SingleAsync(c => c.Id == 1)).Loglig2053SkippedAt);

        await CompetitionLoglig2053Marks.StampAfterImportAsync(db, [2], loglig2053Open: true);
        var list = await new CompetitionLoglig2053Marks(db).ListAsync();
        Assert.Equal([1], list.Select(c => c.Id));
        Assert.Equal("A", list[0].Name);
    }

    [Fact]
    public void Summaries_SayWhatWasSkipped()
    {
        const string skipped = "пропущено — loglig.com:2053 выключен (Loglig2053JobsEnabled)";

        Assert.Contains(skipped, JobRunSummaries.LogligBatch(new Swimm.Application.Abstractions.LogligBatchReport(0, 0, 0, 0, skipped), 50));
        Assert.Contains("ночь не идёт: " + skipped, JobRunSummaries.LogligRowsNight(
            new LogligNightReport(new(2, 0, 0, 0), skipped, 0, [], null, 2)));
        var sweep = new Swimm.Application.Dtos.StartListSweepReport(0, 0, 5, 0, 2, 1, 0, false, Skipped: skipped);
        Assert.Contains("заборы " + skipped, JobRunSummaries.StartList(sweep, 7));
    }
}
