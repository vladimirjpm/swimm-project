using Xunit;
using System.Net;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;

namespace Swimm.Tests;

/// <summary>
/// Шаги 1б и 1д плана loglig-week-budget (§14): лимит карточек импорта на уровне 1, шкала очков не читается фоном на
/// уровне 1, страница программы и регламент — один запрос на заход.
/// </summary>
public class Loglig2053Step1dTests
{
    private static AdminSettingsService Settings() => new(new MemoryCache(new MemoryCacheOptions()));

    [Fact]
    public void Import_cards_come_from_the_table_cell_of_the_level()
    {
        var s = Settings();
        Assert.Equal(0, Loglig2053BudgetRules.ImportCardsMax(s));                        // уровень 1 — 0
        Assert.True(s.Update(Loglig2053Table.SettingKey, "import-card=4:5/500/20"));
        Assert.Equal(5, Loglig2053BudgetRules.ImportCardsMax(s));
        Assert.True(s.Update(LogligLevels.SettingKey, "2"));
        Assert.Equal(Loglig2053BudgetRules.ImportCardsHardMax, Loglig2053BudgetRules.ImportCardsMax(s)); // не больше 20
    }

    [Fact]
    public void Scale_pages_are_off_only_for_background_on_level_1()
    {
        var s = Settings();
        Assert.False(Loglig2053BudgetRules.ScalePagesOff(s));                 // ручная работа — читает
        using (BackgroundJobScope.Begin(JobNames.ResultsAuto))
        {
            Assert.True(Loglig2053BudgetRules.ScalePagesOff(s));              // фон, уровень 1
            Assert.True(s.Update(LogligLevels.SettingKey, "2"));
            Assert.False(Loglig2053BudgetRules.ScalePagesOff(s));             // фон, уровень 2
            Assert.True(s.Update(Loglig2053Table.SettingKey, "scale=9:0/0/12"));
            Assert.True(Loglig2053BudgetRules.ScalePagesOff(s));              // выключили в таблице
        }
    }

    private const string Page = """
        <a href="/LeagueTable/AthleticsDisciplineResults/111">x</a>
        <a href="/LeagueTable/ShowLeagueDoc/77" class="btn"> תקנון </a>
        """;

    private const string Standing = "<table><tbody><tr><td>1</td><td>club</td><td>100</td></tr></tbody></table>";

    private static (LogligClient Client, Recorder Net) Client(AdminSettingsService settings)
    {
        var net = new Recorder();
        var client = new LogligClient(new Factory(net), new ConfigurationBuilder().Build(), NullLogger<LogligClient>.Instance,
            new MemoryCache(new MemoryCacheOptions()), settings);
        return (client, net);
    }

    [Fact]
    public async Task One_visit_asks_programme_page_and_regulation_once()
    {
        var (client, net) = Client(Settings());

        var first = await client.GetRegulationAsync(5);
        var second = await client.GetRegulationAsync(5);
        await client.GetCompetitionSeasonIdAsync(5);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Equal(1, net.Count("AthleticsDisciplines/5"));
        Assert.Equal(1, net.Count("ShowLeagueDoc/77"));
    }

    [Fact]
    public async Task Background_on_level_1_reads_standing_without_scale_pages()
    {
        var (client, net) = Client(Settings());

        using (BackgroundJobScope.Begin(JobNames.ResultsAuto))
            await client.GetCompetitionStandingAsync(5);

        Assert.Equal(1, net.Count("LoadClubStandingSwimmingPoints/5"));
        Assert.Equal(0, net.Count("AthleticsDisciplineResults"));
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public int Count(string part) => Paths.Count(p => p.Contains(part, StringComparison.Ordinal));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            Paths.Add(path);
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (path.Contains("ShowLeagueDoc")) response.Content = new ByteArrayContent([1, 2, 3]);
            else if (path.Contains("LoadClubStanding")) response.Content = new StringContent(Standing);
            else response.Content = new StringContent(Page);
            return Task.FromResult(response);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
