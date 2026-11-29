using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Xunit;
using Record = Swimm.Domain.Entities.Record;

namespace Swimm.Tests;

/// <summary>
/// Поле <c>record</c> у строк /api/results (вариант A, решение Влада 29.11.2026): бейдж «рекорд
/// побит здесь» считает сервер по ВСЕМУ соревнованию тем же детектором, что карточку New
/// records. Правила сверки — CompetitionRecordsDetectorTests; здесь — что страница выдачи
/// получает и откуда. Правила — docs/competition-overview-cards.md, «Бейдж рекорда в строке».
/// </summary>
public class ResultRecordMarksPageTests
{
    /// <summary>Национальный рекорд: 100 в/с, 50-метровый бассейн, 50.00.</summary>
    private static Record OpenRecord() => new()
    {
        RegionType = "country", RegionCode = "ISR", Category = "open", AgeKey = "",
        Gender = "male", PoolType = "50m", Style = "freestyle", Distance = "100m", Time = "0:50.00"
    };

    private static async Task<(OverviewTestKit Kit, Competition Comp, ResultRecord Fast, ResultRecord Slow, ResultRecord Suspect)>
        SeedAsync(string name)
    {
        var kit = await OverviewTestKit.CreateAsync(name);
        kit.Db.Add(OpenRecord());
        await kit.Db.SaveChangesAsync();
        var comp = await kit.AddCompetitionAsync();

        var fast = kit.Row(comp, await kit.AddSwimmerAsync("Fast"), position: 1, timeMs: 49_000);
        var slow = kit.Row(comp, await kit.AddSwimmerAsync("Slow"), position: 2, timeMs: 49_500);
        var suspect = kit.Row(comp, await kit.AddSwimmerAsync("Typo"), position: 3, timeMs: 32_590);
        suspect.SuspectReason = "time_vs_distance";
        await kit.AddRowsAsync(fast, slow, suspect);
        return (kit, comp, fast, slow, suspect);
    }

    /// <summary>
    /// «Самый быстрый» — по всему соревнованию, а не по странице: на второй странице из одной
    /// строки 49.50 один, но рекорд у 49.00 с первой — бейджа у него нет.
    /// </summary>
    [Fact]
    public async Task Badge_ComputedOverWholeCompetition_NotThePage()
    {
        var (kit, comp, fast, slow, _) = await SeedAsync(nameof(Badge_ComputedOverWholeCompetition_NotThePage));
        await using var _k = kit;
        var filter = new ResultFilter { CompetitionId = comp.Id };

        var first = Assert.Single(await kit.PageAsync(filter, page: 1, pageSize: 1));
        var second = Assert.Single(await kit.PageAsync(filter, page: 2, pageSize: 1));

        Assert.Equal(fast.Id, first.Id);
        Assert.Equal("national", first.Record?.Kind);
        Assert.Null(first.Record?.Scope);
        Assert.Equal(slow.Id, second.Id);
        Assert.Null(second.Record);
    }

    /// <summary>Помеченная ошибка протокола (32.59) быстрее всех, но бейджа не получает (Р76).</summary>
    [Fact]
    public async Task SuspectRow_NoBadge()
    {
        var (kit, comp, _, _, suspect) = await SeedAsync(nameof(SuspectRow_NoBadge));
        await using var _k = kit;

        var rows = await kit.PageAsync(new ResultFilter { CompetitionId = comp.Id });

        Assert.Null(Assert.Single(rows, r => r.Id == suspect.Id).Record);
        Assert.Single(rows, r => r.Record != null);
    }

    /// <summary>Выдача без привязки к соревнованию (поиск по всем стартам) рекордов не считает.</summary>
    [Fact]
    public async Task UnscopedQuery_NoBadges()
    {
        var (kit, _, fast, _, _) = await SeedAsync(nameof(UnscopedQuery_NoBadges));
        await using var _k = kit;

        var rows = await kit.PageAsync(new ResultFilter { SwimmerIds = [fast.SwimmerId] });

        Assert.Null(Assert.Single(rows).Record);
    }
}
