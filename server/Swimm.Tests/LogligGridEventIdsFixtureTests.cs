using Microsoft.Extensions.Configuration;
using Swimm.Parsing.Discovery;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Этап 2б, П2 (спецификация §6, ⚠): план страниц строится по сетке (<c>FetchDisciplineGridAsync</c>, номера
/// <c>DisciplineId</c>), а читаются страницы по номерам, которые знает <c>FetchEventIdsAsync</c> и принимает
/// <c>FetchEventResultsAsync</c>. Проверено на снимках страницы <c>AthleticsDisciplines</c> из Fixtures: у каждой дисциплины
/// с опубликованными результатами номер сетки — тот же, что ссылка на результаты, и порядок программы общий.
/// Сеть — фейк с телом снимка; к loglig никто не ходит.
/// </summary>
public class LogligGridEventIdsFixtureTests
{
    [Theory]
    [InlineData("Parsing/loglig/disciplines-14208.html")]
    [InlineData("Parsing/loglig/disciplines-11586-masters-winter-2025.html")]
    [InlineData("Parsing/loglig/disciplines-13805-masters-winter-2026.html")]
    [InlineData("Parsing/loglig/disciplines-14032-openwater.html")]
    [InlineData("Loglig/loglig-disciplines-14668.html")]
    public async Task GridDisciplineIds_AreEventResultIds_InProgrammeOrder(string fixture)
    {
        var html = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture));
        var provider = new IsrOrgDiscoveryProvider(new BodyClientFactory(html), new ConfigurationBuilder().Build());

        var grid = await provider.FetchDisciplineGridAsync(1);
        var eventIds = await provider.FetchEventIdsAsync(1);

        var gridIds = grid.Select(g => g.DisciplineId).ToList();
        Assert.NotEmpty(eventIds);
        Assert.All(eventIds, id => Assert.Contains(id, gridIds));                     // каждая страница результатов есть в сетке
        Assert.Equal(eventIds, gridIds.Where(eventIds.Contains).ToList());            // и в том же порядке программы
    }

    private sealed class BodyHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
    }

    private sealed class BodyClientFactory(string body) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new BodyHandler(body), disposeHandler: true);
    }
}
