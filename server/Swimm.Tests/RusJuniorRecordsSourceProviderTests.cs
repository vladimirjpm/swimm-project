using System.Net;
using System.Text;
using Swimm.Application.Dtos;
using Swimm.Infrastructure.Services;
using Swimm.Parsing.RecordSources;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Провайдер юношеских рекордов России (<c>rus-junior</c>) на НАСТОЯЩЕЙ странице федерации от
/// 22.12.2026 (оригинал — <c>!records-sources/rus-junior__fetched-2026-12-22.html</c>).
/// </summary>
public class RusJuniorRecordsSourceProviderTests
{
    private static readonly string Page = File.ReadAllText(Path.Combine(
        AppContext.BaseDirectory, "Fixtures", "RecordSources", "rus-junior.html"));

    private static ParsedRecordDto One(string gender, string pool, string style, string distance) =>
        Assert.Single(RusJuniorRecordsSourceProvider.Parse(Page).Records, r =>
            r.Gender == gender && r.PoolType == pool && r.Style == style && r.Distance == distance);

    [Fact]
    public void Parse_AllRows_CountsByTab_NothingLost()
    {
        var result = RusJuniorRecordsSourceProvider.Parse(Page);

        Assert.Empty(result.Unparsed);
        Assert.Equal(90, result.Records.Count);
        int Count(string gender, string pool) => result.Records.Count(r => r.Gender == gender && r.PoolType == pool);
        Assert.Equal((20, 23, 20, 23), (Count("female", "50m"), Count("female", "25m"), Count("male", "50m"), Count("male", "25m")));
        Assert.Equal((2, 2), (Count("mixed", "50m"), Count("mixed", "25m")));

        // Одна строка на дисциплину: дубль осей означал бы, что бассейн или стиль прочитан неверно.
        Assert.Equal(90, RecordDiffService.DeduplicateByAxes(result.Records).Count);
    }

    [Fact]
    public void Parse_Axes_CountryJunior_BandByGender()
    {
        Assert.All(RusJuniorRecordsSourceProvider.Parse(Page).Records, r =>
        {
            Assert.Equal(("country", "RUS", "junior", "RUS"), (r.RegionType, r.RegionCode, r.Category, r.HolderCountry));
            Assert.Equal(r.Gender == "female" ? "0-17" : "0-18", r.AgeKey);
        });
    }

    [Fact]
    public void Parse_Individual_TimeDateNameAsPrinted()
    {
        var sprint = One("female", "50m", "freestyle", "50m");
        Assert.Equal(("24.87", "Татаринова Дарья", "11/07/2021"), (sprint.Time, sprint.HolderName, sprint.RecordDate));
        Assert.Null(sprint.Club);

        // « 1:57.10» с пробелом и одной цифрой минут; «400 м » с пробелом в конце дисциплины.
        Assert.Equal("01:57.10", One("female", "50m", "freestyle", "200m").Time);
        Assert.Equal("03:44.58", One("male", "50m", "freestyle", "400m").Time);
        Assert.Equal("14:59.56", One("male", "50m", "freestyle", "1500m").Time);
        Assert.Equal("Устинова Дарья К.", One("female", "50m", "backstroke", "200m").HolderName);
        // «брасс 50 м  (бассейн 25 м)» — два пробела перед пометкой.
        Assert.Equal("26.24", One("male", "25m", "breaststroke", "50m").Time);
        Assert.Equal("50.63", One("male", "25m", "individual_medley", "100m").Time);
        Assert.Equal("23.05", One("male", "50m", "butterfly", "50m").Time);
    }

    [Fact]
    public void Parse_Relay_TeamInClub_RosterInHolder()
    {
        var national = One("male", "50m", "individual_medley", "4X100m");
        Assert.Equal(("03:33.19", "Сборная России"), (national.Time, national.Club));
        Assert.Equal("Зуев Николай, Герасименко Владислав, Минаков Андрей, Щёголев Александр", national.HolderName);
        Assert.False(national.HolderIsTeam);

        Assert.Equal("Воронежская область", One("female", "25m", "freestyle", "4X200m").Club);
    }

    [Fact]
    public void Parse_Mixed_PoolFromMark()
    {
        Assert.Equal("01:32.10", One("mixed", "25m", "freestyle", "4X50m").Time);
        Assert.Equal("01:41.23", One("mixed", "25m", "individual_medley", "4X50m").Time);
        Assert.Equal("03:23.96", One("mixed", "50m", "freestyle", "4X100m").Time);
        Assert.Equal("03:46.48", One("mixed", "50m", "individual_medley", "4X100m").Time);
    }

    [Theory]
    [InlineData("id=\"men_25\"", "id=\"men_short\"", "men_25")]      // вкладку переименовали
    [InlineData("table__row", "table__line", "women_50")]            // сменился класс строки
    [InlineData("table__text", "table__value", "women_50")]          // сменился класс ячейки
    public void Parse_LayoutChanged_Throws(string from, string to, string tab)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => RusJuniorRecordsSourceProvider.Parse(Page.Replace(from, to)));
        Assert.Contains(tab, ex.Message);
    }

    [Fact]
    public void Parse_NotTheRecordsPage_Throws() =>
        Assert.Throws<InvalidOperationException>(() => RusJuniorRecordsSourceProvider.Parse("<html><body>403</body></html>"));

    [Theory]
    [InlineData(">24.87<", ">24,8<")]
    [InlineData(">вольный стиль 50 м<", ">подводное плавание 50 м<")]
    [InlineData(">11.07.2021<", ">июль 2021<")]
    [InlineData(">вольный стиль 50 м<", ">вольный стиль 50 м (бассейн 25 м)<")] // спорит с вкладкой 50 м
    public void Parse_OddRow_ReportedNotGuessed(string from, string to)
    {
        // Портим ТОЛЬКО первую строку страницы (ж, 50 м, 50 в/с).
        var at = Page.IndexOf(from, StringComparison.Ordinal);
        var result = RusJuniorRecordsSourceProvider.Parse(Page[..at] + to + Page[(at + from.Length)..]);

        Assert.Contains("Татаринова Дарья", Assert.Single(result.Unparsed));
        Assert.Equal(89, result.Records.Count);
    }

    [Fact]
    public async Task Fetch_GoesToFixedPage_AndFileUploadDoesNot()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        var provider = new RusJuniorRecordsSourceProvider(new StubFactory(handler));

        Assert.Equal(90, (await provider.FetchAsync(new RecordSourceRequest("rus-junior"))).Count);
        Assert.Equal([RusJuniorRecordsSourceProvider.PageUrl], handler.Requests);

        using var file = new MemoryStream(Encoding.UTF8.GetBytes(Page));
        Assert.Equal(90, (await provider.FetchAsync(new RecordSourceRequest("rus-junior", file))).Count);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Fetch_ErrorStatus_Throws()
    {
        var provider = new RusJuniorRecordsSourceProvider(new StubFactory(new StubHandler(HttpStatusCode.Forbidden)));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => provider.FetchAsync(new RecordSourceRequest("rus-junior")));
        Assert.Contains("403", ex.Message);
    }

    [Theory]
    [InlineData("https://russwimming.ru.evil.com/records/junior/")]
    [InlineData("https://example.com/")]
    [InlineData("http://russwimming.ru/records/junior/")]
    [InlineData("not-a-url")]
    public void EnsureWhitelisted_Foreign_Throws(string url) =>
        Assert.Throws<InvalidOperationException>(() => RusJuniorRecordsSourceProvider.EnsureWhitelisted(url));

    private sealed class StubHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes(Page)),
            });
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
