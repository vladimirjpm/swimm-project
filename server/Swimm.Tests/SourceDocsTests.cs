using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Application.Sources;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services.Sources;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Документы внешних источников (задача source-docs, docs/plans/data-sources-plan.md §5): разбор архива
/// swim4you, правила и прогон на InMemory с поддельным источником и складом.
/// </summary>
public class SourceDocsTests
{
    private static readonly DateTime T0 = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7 protocol");
    private static readonly byte[] Lxf = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00];

    // ── Разбор архива ──────────────────────────────────────────────────────────

    /// <summary>Карточка — как на swim4you.ru/results 20.12.2026 (классы кнопок сокращены).</summary>
    private static string Card(string dateLabel, string key, string title, string city, params (string Href, string Label)[] links) =>
        $"""
        <div class="event_results_links content_box p-6 mb-3"><div class="grid lg:grid-cols-12 gap-4">
        <div class="lg:col-span-2 flex items-center"><p class="title_block text-sub mb-0">{dateLabel}</p></div>
        <div class="lg:col-span-5 flex items-center"><a href="/events/{key}" class="me-2 flex-shrink-0"><img src="https://storage.yandexcloud.net/s4y-v3/1/logo.webp" class="championship__logo"></a>
        <div class="font-bold"><p class="text-lg mb-1">{title}</p><p class="text-sub">{city}</p></div></div>
        <div class="lg:col-span-5"><div class="flex flex-wrap gap-2">
        {string.Join("", links.Select(l => $"""<a href="{l.Href}" rel="noopener" target="_blank" class="inline-flex [&amp;_svg]:size-4"><span class="iconify" aria-hidden="true"></span><span>{l.Label}</span></a>"""))}
        </div></div></div></div>
        """;

    private const string SpbPdf = "https://storage.yandexcloud.net/s4y-v3/223489/01M43JAFVK4MD777PTVN19JXSQ.pdf";

    private static string Archive() =>
        "<html><body><a href=\"/events/?cat=6\">Все</a>" +
        Card("3 - 4 окт. 2026", "mad-wave-challenge-2026-sankt-peterburg", "Mad Wave Challenge 2026 Санкт-Петербург", "Санкт-Петербург",
            (SpbPdf, "Итоговый протокол"), ("https://swim4you.ru/mwch_2026_spb/index.html", "Результаты")) +
        Card("13 дек. 2026", "mad-wave-moskva-2026-iv-etap", "Mad Wave Москва 2026, IV этап", "Москва",
            ("https://storage.yandexcloud.net/s4y-v3/236414/A.pdf", "Итоговый протокол")) +
        Card("6 - 8 мая 2016", "mad-wave-challenge-2016-kazan", "Mad Wave Challenge 2016 Казань", "Казань",
            ("https://storage.yandexcloud.net/s4y-v3/145997/B.pdf", "Итоговый протокол"),
            ("https://storage.yandexcloud.net/s4y-v3/145998/C.lxf", "Файл-Lenex")) +
        "</body></html>";

    [Fact]
    public void Parse_ReadsCardsWithDocuments()
    {
        var entries = Swim4YouArchiveParser.Parse(Archive());

        Assert.Equal(3, entries.Count);
        var spb = entries[0];
        Assert.Equal("mad-wave-challenge-2026-sankt-peterburg", spb.ExternalKey);
        Assert.Equal("Mad Wave Challenge 2026 Санкт-Петербург", spb.Title);
        Assert.Equal("Санкт-Петербург", spb.City);
        Assert.Equal("3 - 4 окт. 2026", spb.DateLabel);
        Assert.Equal(new DateOnly(2026, 10, 3), spb.DateStart);
        Assert.Equal("https://swim4you.ru/events/mad-wave-challenge-2026-sankt-peterburg", spb.EventUrl);
        Assert.Equal(
            [(SpbPdf, SourceDocKinds.FinalProtocol), ("https://swim4you.ru/mwch_2026_spb/index.html", SourceDocKinds.OnlineResults)],
            spb.Documents.Select(d => (d.Url, d.Kind)));
        // Кнопка «Файл-Lenex» — свой вид: файл качаем.
        Assert.Equal([SourceDocKinds.FinalProtocol, SourceDocKinds.Lenex], entries[2].Documents.Select(d => d.Kind));
    }

    [Fact]
    public void Parse_NoCards_ReturnsEmpty() =>
        Assert.Empty(Swim4YouArchiveParser.Parse("<html><body><a href=\"/events/x\">x</a></body></html>"));

    [Fact]
    public void Parse_FinalProtocolLabelOnNonPdf_IsOther()
    {
        var html = Card("13 дек. 2026", "x-2026", "X", "Москва", ("https://swim4you.ru/x/index.html", "Итоговый протокол"));
        Assert.Equal(SourceDocKinds.Other, Swim4YouArchiveParser.Parse(html).Single().Documents.Single().Kind);
    }

    [Theory]
    [InlineData("3 - 4 окт. 2026", 2026, 10, 3)]
    [InlineData("31 окт. - 1 нояб. 2026", 2026, 10, 31)]
    [InlineData("13 дек. 2026", 2026, 12, 13)]
    [InlineData("7 - 9 мая 2015", 2015, 5, 7)]
    [InlineData("30 апр. - 2 мая 2022", 2022, 4, 30)]
    [InlineData("30 дек. - 2 янв. 2026", 2025, 12, 30)]
    [InlineData("5 - 6 ДЕК. 2026", 2026, 12, 5)]
    public void ParseStartDate_ReadsFirstDay(string label, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), Swim4YouArchiveParser.ParseStartDate(label));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("скоро")]
    [InlineData("31 фев. 2026")]
    public void ParseStartDate_Unreadable_Null(string? label) =>
        Assert.Null(Swim4YouArchiveParser.ParseStartDate(label));

    // ── Правила ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("mad-wave-challenge-2026-ruza", "mad-wave-challenge", true)]
    [InlineData("mad-wave-moskva-2026-iv-etap", "mad-wave-challenge", false)]
    [InlineData("mad-wave-moskva-2026-iv-etap", "mad-wave-challenge, mad-wave-moskva", true)]
    [InlineData("Mad-Wave-Challenge-2026", "mad-wave-challenge", true)]
    [InlineData("kubok-vita-2013", "*", true)]
    [InlineData("kubok-vita-2013", "", false)]
    public void MatchesFilter(string key, string filter, bool expected) =>
        Assert.Equal(expected, SourceDocRules.MatchesFilter(key, filter));

    [Theory]
    [InlineData("mad-wave-challenge", true)]
    [InlineData("a, b", true)]
    [InlineData("*", true)]
    [InlineData("", false)]
    [InlineData("a,,b", false)]
    public void IsValidFilter(string filter, bool expected) =>
        Assert.Equal(expected, SourceDocRules.IsValidFilter(filter));

    [Fact]
    public void NeedsDownload_OnlyFinalProtocolNotYetDownloaded()
    {
        Assert.True(SourceDocRules.NeedsDownload(SourceDocKinds.FinalProtocol, SourceDocStatuses.Seen));
        Assert.True(SourceDocRules.NeedsDownload(SourceDocKinds.FinalProtocol, SourceDocStatuses.Failed));
        Assert.False(SourceDocRules.NeedsDownload(SourceDocKinds.FinalProtocol, SourceDocStatuses.Downloaded));
        Assert.False(SourceDocRules.NeedsDownload(SourceDocKinds.FinalProtocol, SourceDocStatuses.Gone));
        Assert.False(SourceDocRules.NeedsDownload(SourceDocKinds.OnlineResults, SourceDocStatuses.Seen));
        Assert.False(SourceDocRules.NeedsDownload(SourceDocKinds.Other, SourceDocStatuses.Failed));
        Assert.True(SourceDocRules.NeedsDownload(SourceDocKinds.Lenex, SourceDocStatuses.Seen));
        Assert.False(SourceDocRules.NeedsDownload(SourceDocKinds.Lenex, SourceDocStatuses.Downloaded));
    }

    [Theory]
    [InlineData("https://swim4you.ru/mwch_2026_ruza/index.html", "https://swim4you.ru/mwch_2026_ruza/results.lxf")]
    [InlineData("https://swim4you.ru/mwch_2026_ruza/index.html#", "https://swim4you.ru/mwch_2026_ruza/results.lxf")]
    [InlineData("http://swim4you.ru/mwch_2016_kazan/index.html", "https://swim4you.ru/mwch_2016_kazan/results.lxf")]
    [InlineData("https://swim4you.ru/mwch_2026_ruza/", "https://swim4you.ru/mwch_2026_ruza/results.lxf")]
    [InlineData("https://swim4you.ru/index.html", null)]
    [InlineData("https://swim4you.ru/results/table.php", null)]
    [InlineData("ftp://swim4you.ru/a/index.html", null)]
    [InlineData(null, null)]
    public void LenexUrlFor_SitsNextToOnlineResultsIndex(string? onlineResults, string? expected) =>
        Assert.Equal(expected, SourceDocRules.LenexUrlFor(onlineResults));

    [Fact]
    public void LenexStatusOf_FollowsLenexDocuments()
    {
        // Документов нет: «нет» остаётся, всё остальное — «не проверяли».
        Assert.Equal(SourceLenexStatuses.Unknown, SourceDocRules.LenexStatusOf(SourceLenexStatuses.Unknown, []));
        Assert.Equal(SourceLenexStatuses.Absent, SourceDocRules.LenexStatusOf(SourceLenexStatuses.Absent, []));
        Assert.Equal(SourceLenexStatuses.Unknown, SourceDocRules.LenexStatusOf(SourceLenexStatuses.Present, []));
        Assert.Equal(SourceLenexStatuses.Present, SourceDocRules.LenexStatusOf(SourceLenexStatuses.Absent, [(SourceDocStatuses.Seen, null)]));
        Assert.Equal(SourceLenexStatuses.Present, SourceDocRules.LenexStatusOf(SourceLenexStatuses.Unknown, [(SourceDocStatuses.Failed, null)]));
        Assert.Equal(SourceLenexStatuses.Downloaded, SourceDocRules.LenexStatusOf(SourceLenexStatuses.Present, [(SourceDocStatuses.Downloaded, "RUS/x/lenex.lxf")]));
        // Ссылка пропала, а файл на складе остался — скачан.
        Assert.Equal(SourceLenexStatuses.Downloaded, SourceDocRules.LenexStatusOf(SourceLenexStatuses.Downloaded, [(SourceDocStatuses.Gone, "RUS/x/lenex.lxf")]));
        Assert.Equal(SourceLenexStatuses.Unknown, SourceDocRules.LenexStatusOf(SourceLenexStatuses.Present, [(SourceDocStatuses.Gone, null)]));
    }

    [Fact]
    public void IsLenexCheckDue_RespectsRecheckDays()
    {
        Assert.True(SourceDocRules.IsLenexCheckDue(null, T0, 30));
        Assert.False(SourceDocRules.IsLenexCheckDue(T0.AddDays(-29), T0, 30));
        Assert.True(SourceDocRules.IsLenexCheckDue(T0.AddDays(-30), T0, 30));
    }

    [Fact]
    public void IsCompetitionDue_RespectsGap()
    {
        Assert.True(SourceDocRules.IsCompetitionDue(null, T0, 24));
        Assert.False(SourceDocRules.IsCompetitionDue(T0.AddHours(-23), T0, 24));
        Assert.True(SourceDocRules.IsCompetitionDue(T0.AddHours(-24), T0, 24));
    }

    [Fact]
    public void BlobPath_FollowsInboxLayout()
    {
        Assert.Equal("RUS/20261003_swim4you_mad-wave-challenge-2026-sankt-peterburg/final-protocol.pdf",
            SourceDocRules.BlobPath("rus", new DateOnly(2026, 10, 3), SourceKeys.Swim4You,
                "mad-wave-challenge-2026-sankt-peterburg", SourceDocKinds.FinalProtocol));
        // Даты нет, а в ключе мусор — путь всё равно из трёх безопасных сегментов.
        Assert.Equal("RUS/00000000_swim4you_a-b-..-c/final-protocol.pdf",
            SourceDocRules.BlobPath("RUS", null, SourceKeys.Swim4You, "../a/b\\..\\c", SourceDocKinds.FinalProtocol));
    }

    [Fact]
    public void BlobPath_Lenex_HasOwnExtension() =>
        Assert.Equal("RUS/20160506_swim4you_mad-wave-challenge-2016-kazan/lenex.lxf",
            SourceDocRules.BlobPath("RUS", new DateOnly(2016, 5, 6), SourceKeys.Swim4You,
                "mad-wave-challenge-2016-kazan", SourceDocKinds.Lenex));

    [Fact]
    public void LooksLikeZip_BySignature()
    {
        Assert.True(SourceDocRules.LooksLikeZip(Lxf));
        Assert.False(SourceDocRules.LooksLikeZip(Pdf));
        Assert.False(SourceDocRules.LooksLikeZip("<html>404</html>"u8));
    }

    [Fact]
    public void LooksLikePdf_BySignature()
    {
        Assert.True(SourceDocRules.LooksLikePdf(Pdf));
        Assert.False(SourceDocRules.LooksLikePdf("<html>404</html>"u8));
    }

    [Theory]
    [InlineData("https://storage.yandexcloud.net/s4y-v3/1/a.pdf", true)]
    [InlineData("https://swim4you.ru/files/a.pdf", true)]
    [InlineData("http://storage.yandexcloud.net/s4y-v3/1/a.pdf", false)]
    [InlineData("https://evil.example/a.pdf", false)]
    [InlineData("https://storage.yandexcloud.net.evil.example/a.pdf", false)]
    [InlineData("file:///c:/a.pdf", false)]
    public void DownloadUrl_OnlySourceHostsOverHttps(string url, bool expected) =>
        Assert.Equal(expected, Swim4YouArchiveClient.IsAllowedDownloadUrl(url));

    [Fact]
    public void Job_IsRegisteredOffByDefault()
    {
        var job = JobNames.Get(JobNames.SourceDocs);
        Assert.Equal(("SourceDocsEnabled", false, "SourceDocsIntervalHours", 24),
            (job.EnabledKey, job.EnabledDefault, job.IntervalKey, job.DefaultIntervalHours));
    }

    [Fact]
    public void CalendarJob_OncePerDay_NextToIsraeliCalendar()
    {
        var job = JobNames.Get(JobNames.SourceCalendar);
        Assert.Equal(("SourceCalendarEnabled", true, "SourceCalendarIntervalHours", 24),
            (job.EnabledKey, job.EnabledDefault, job.IntervalKey, job.DefaultIntervalHours));
        Assert.Equal([JobNames.Discovery, JobNames.SourceCalendar], JobNames.All.Take(2).Select(j => j.Name));
    }

    // ── Прогон ─────────────────────────────────────────────────────────────────

    private sealed class FakeClient : ISourceArchiveClient
    {
        public List<SourceArchiveEntry> Entries = [];
        public readonly Dictionary<string, byte[]> Files = new();
        public readonly List<string> Downloads = [];
        public readonly List<string> Probes = [];
        public string? ProbeFailWith;
        public int ListCalls;
        public string SourceKey => SourceKeys.Swim4You;
        public string Country => "RUS";

        public Task<IReadOnlyList<SourceArchiveEntry>> ListAsync(CancellationToken ct)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<SourceArchiveEntry>>(Entries);
        }

        public List<SourceArchiveEntry> Calendar = [Entry("chuzhaya-seriya-2027", new DateOnly(2027, 5, 1))];
        public string? CalendarFailWith;
        public int CalendarCalls;

        public Task<IReadOnlyList<SourceArchiveEntry>> ListCalendarAsync(CancellationToken ct)
        {
            CalendarCalls++;
            if (CalendarFailWith is not null) throw new HttpRequestException(CalendarFailWith);
            return Task.FromResult<IReadOnlyList<SourceArchiveEntry>>(Calendar);
        }

        public Task<bool> ExistsAsync(string url, CancellationToken ct)
        {
            Probes.Add(url);
            if (ProbeFailWith is not null) throw new HttpRequestException(ProbeFailWith);
            return Task.FromResult(Files.ContainsKey(url));
        }

        /// <summary>Документы страниц событий по адресу страницы; страницы нет в словаре — пусто.</summary>
        public readonly Dictionary<string, List<SourceArchiveDocument>> EventPages = new();
        public readonly List<string> PageReads = [];
        public string? PageFailWith;

        public Task<IReadOnlyList<SourceArchiveDocument>> ListEventDocumentsAsync(string eventUrl, CancellationToken ct)
        {
            PageReads.Add(eventUrl);
            if (PageFailWith is not null) throw new HttpRequestException(PageFailWith);
            return Task.FromResult<IReadOnlyList<SourceArchiveDocument>>(
                EventPages.TryGetValue(eventUrl, out var docs) ? docs : []);
        }

        public Task<SourceFile> DownloadAsync(string url, long maxBytes, CancellationToken ct)
        {
            Downloads.Add(url);
            if (!Files.TryGetValue(url, out var content)) throw new HttpRequestException("HTTP 404");
            return Task.FromResult(new SourceFile(content, T0.AddDays(-30)));
        }
    }

    private sealed class FakeStore : ISourceDocumentStore
    {
        public bool Configured = true;
        public string? FailWith;
        public readonly Dictionary<string, byte[]> Saved = new();
        public bool IsConfigured => Configured;
        public string Describe => "тестовый склад";

        public Task SaveAsync(string path, byte[] content, string contentType, CancellationToken ct)
        {
            if (FailWith is not null) throw new InvalidOperationException(FailWith);
            Saved[path] = content;
            return Task.CompletedTask;
        }

        public Task<bool> ExistsAsync(string path, CancellationToken ct) => Task.FromResult(Saved.ContainsKey(path));

        public string? ReadFailWith;
        public Task<byte[]> ReadAsync(string path, CancellationToken ct)
        {
            if (ReadFailWith is not null) throw new InvalidOperationException(ReadFailWith);
            return Task.FromResult(Saved[path]);
        }
    }

    /// <summary>Читалка-заглушка: отказ по ключу соревнования или «протокол из двух дней».</summary>
    private sealed class FakeReader : ISourceProtocolReader
    {
        public readonly Dictionary<string, string> Refusals = new();
        public readonly List<SourceProtocolRequest> Requests = [];

        public SourceProtocolRead Read(byte[] content, SourceProtocolRequest request)
        {
            Requests.Add(request);
            return Refusals.TryGetValue(request.SourceExternalKey, out var why)
                ? new SourceProtocolRead(why, null, 0, 0, [])
                : new SourceProtocolRead(null, "[]", 10, 2, []);
        }
    }

    /// <summary>Импорт-заглушка: помнит вызовы и отвечает заданным итогом.</summary>
    private sealed class FakeImporter : IImportService
    {
        public readonly List<(string? FileName, ImportEventOptions? Options)> Calls = [];
        public ImportResult Result = new() { TotalRows = 10, Created = 10 };

        public Task<ImportResult> ImportAsync(Stream jsonStream, string? fileName = null,
            IReadOnlyCollection<string>? categoryKeys = null, ImportEventOptions? eventOptions = null, int? orgCompId = null)
        {
            Calls.Add((fileName, eventOptions));
            return Task.FromResult(Result);
        }

        public Task<int> EnrichSwimmersFromResultsAsync() => throw new NotSupportedException();
        public Task<ClearResult> ClearDataAsync() => throw new NotSupportedException();
        public Task<DeleteCompetitionResult?> DeleteCompetitionAsync(int competitionId) => throw new NotSupportedException();
        public Task<DeleteCompetitionResult?> DeleteCompetitionEventAsync(int eventId) => throw new NotSupportedException();
        public string[] GetClearableTables() => [];
        public Task<List<ExistingCompetitionMatch>> FindExistingCompetitionsAsync(
            IReadOnlyList<ParsedCompetitionSummary> competitions, int? orgCompId = null, string? chosenCourse = null) =>
            throw new NotSupportedException();
    }

    private sealed class Settings : ISettingsService
    {
        public readonly Dictionary<string, object> Values = new()
        {
            // Пауза — минимальная: тесты не должны ждать по три секунды на файл.
            [SourceDocRules.RequestGapKey] = SourceDocRules.MinRequestGapMs,
            // Документы событий в общих тестах выключены (пауза перед запросом настоящая); свои тесты включают.
            [SourceDocRules.EventDocsPerRunKey] = 0,
            [SourceDocRules.EventDocsGapKey] = SourceDocRules.MinEventDocsGapMs,
        };
        public IReadOnlyList<AdminSetting> GetAll() => [];
        public AdminSetting? Get(string key) => null;
        public T GetValue<T>(string key, T fallback) => Values.TryGetValue(key, out var v) ? (T)v : fallback;
        public bool Update(string key, string newValue) => true;
    }

    private sealed class Clock(DateTime utc) : TimeProvider
    {
        public DateTime Now = utc;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private static SwimmDbContext Db(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>().UseInMemoryDatabase(name).Options);

    private static SourceArchiveEntry Entry(string key, DateOnly date, params (string Url, string Kind)[] docs) =>
        new(key, key, "Город", "дата", date, $"https://swim4you.ru/events/{key}",
            docs.Select(d => new SourceArchiveDocument(d.Url, "подпись", d.Kind)).ToList());

    private const string UrlA = "https://storage.yandexcloud.net/s4y-v3/1/a.pdf";
    private const string UrlB = "https://storage.yandexcloud.net/s4y-v3/2/b.pdf";

    private sealed record World(string DbName, FakeClient Client, FakeStore Store, Settings Settings, Clock Clock)
    {
        public FakeReader Reader { get; } = new();
        public FakeImporter Importer { get; } = new();
        public SourceRequestGate Gate { get; } = new(TimeProvider.System);

        public async Task<SourceCalendarReport> CalendarAsync(bool dryRun = false)
        {
            await using var db = Db(DbName);
            return await new SourceCalendarService(db, Client, Settings, Clock, Gate).RunAsync(dryRun, CancellationToken.None);
        }

        public async Task<SourceDocsReport> RunAsync(bool dryRun = false, bool retryFailedImports = false)
        {
            await using var db = Db(DbName);
            var scopes = new ServiceCollection().AddSingleton<IImportService>(Importer).BuildServiceProvider()
                .GetRequiredService<IServiceScopeFactory>();
            return await new SourceDocsService(db, Client, Store, Settings, Clock, Reader, scopes, Gate)
                .RunAsync(dryRun, CancellationToken.None, retryFailedImports);
        }
    }

    private static World NewWorld()
    {
        var client = new FakeClient
        {
            Entries =
            [
                Entry("mad-wave-challenge-2026-ruza", new DateOnly(2026, 12, 5),
                    (UrlA, SourceDocKinds.FinalProtocol), ("https://swim4you.ru/r/index.html", SourceDocKinds.OnlineResults)),
                Entry("mad-wave-challenge-2025-ruza", new DateOnly(2025, 12, 6), (UrlB, SourceDocKinds.FinalProtocol)),
                Entry("mad-wave-moskva-2026-iv-etap", new DateOnly(2026, 12, 13),
                    ("https://storage.yandexcloud.net/s4y-v3/3/c.pdf", SourceDocKinds.FinalProtocol)),
            ],
        };
        client.Files[UrlA] = Pdf;
        client.Files[UrlB] = Pdf;
        return new World("source-docs-" + Guid.NewGuid(), client, new FakeStore(), new Settings(), new Clock(T0));
    }

    [Fact]
    public async Task Run_ListsByFilter_DownloadsFinalProtocols()
    {
        var w = NewWorld();

        var report = await w.RunAsync();

        Assert.Equal((3, 2, 2, 2, 2, 0, 0),
            (report.Listed, report.Matched, report.NewCompetitions, report.DueCompetitions, report.Downloaded, report.Failed, report.Waiting));
        // От новых к старым; онлайн-результаты и соревнование вне фильтра не качаются.
        Assert.Equal([UrlA, UrlB], w.Client.Downloads);
        Assert.Equal(
            ["RUS/20251206_swim4you_mad-wave-challenge-2025-ruza/final-protocol.pdf",
             "RUS/20261205_swim4you_mad-wave-challenge-2026-ruza/final-protocol.pdf"],
            w.Store.Saved.Keys.Order(StringComparer.Ordinal));

        await using var db = Db(w.DbName);
        Assert.Equal(2, await db.SourceCompetitions.CountAsync());
        var doc = await db.SourceDocuments.SingleAsync(d => d.Url == UrlA);
        Assert.Equal((SourceDocStatuses.Downloaded, (long?)Pdf.Length, 1), (doc.Status, doc.Size, doc.Attempts));
        Assert.Equal(64, doc.ContentHash!.Length);
        Assert.Equal(T0.AddDays(-30), doc.SourceLastModifiedAt);
        Assert.Equal(SourceDocStatuses.Seen,
            (await db.SourceDocuments.SingleAsync(d => d.Kind == SourceDocKinds.OnlineResults)).Status);
        Assert.Equal("источник swim4you: в списке 3, по фильтру 2 (новых 2); пора 2, скачано 2, ошибок 0, ждут 0; Lenex: проверено 1, найдено 0",
            SourceDocRules.Summary(report));
    }

    // ── Lenex ──────────────────────────────────────────────────────────────────

    private const string RuzaLenex = "https://swim4you.ru/r/results.lxf";

    private static async Task<Dictionary<string, string>> LenexStatusesAsync(World w)
    {
        await using var db = Db(w.DbName);
        return await db.SourceCompetitions.ToDictionaryAsync(c => c.ExternalKey, c => c.LenexStatus);
    }

    [Fact]
    public async Task Run_Lenex_NoFile_Absent_RecheckedOnlyAfterRecheckDays()
    {
        var w = NewWorld();

        var report = await w.RunAsync();

        // Проверяем только там, где есть онлайн-результаты; без них — сразу «нет», без запроса.
        Assert.Equal([RuzaLenex], w.Client.Probes);
        Assert.Equal((1, 0), (report.LenexChecked, report.LenexFound));
        var statuses = await LenexStatusesAsync(w);
        Assert.Equal(SourceLenexStatuses.Absent, statuses["mad-wave-challenge-2026-ruza"]);
        Assert.Equal(SourceLenexStatuses.Absent, statuses["mad-wave-challenge-2025-ruza"]);

        w.Clock.Now = T0.AddDays(SourceDocRules.LenexRecheckDays - 1);
        await w.RunAsync();
        Assert.Single(w.Client.Probes);

        // Через срок перепроверки файл появился: найден и скачан тем же прогоном.
        w.Client.Files[RuzaLenex] = Lxf;
        w.Clock.Now = T0.AddDays(SourceDocRules.LenexRecheckDays);
        report = await w.RunAsync();
        Assert.Equal(2, w.Client.Probes.Count);
        Assert.Equal((1, 1, 1), (report.LenexChecked, report.LenexFound, report.Downloaded));
        Assert.Equal(Lxf, w.Store.Saved["RUS/20261205_swim4you_mad-wave-challenge-2026-ruza/lenex.lxf"]);
        Assert.Equal(SourceLenexStatuses.Downloaded, (await LenexStatusesAsync(w))["mad-wave-challenge-2026-ruza"]);

        // Скачанный больше не проверяем, и найденная проверкой строка не уходит в gone.
        w.Clock.Now = T0.AddDays(SourceDocRules.LenexRecheckDays * 3);
        await w.RunAsync();
        Assert.Equal(2, w.Client.Probes.Count);
        await using var db = Db(w.DbName);
        var doc = await db.SourceDocuments.SingleAsync(d => d.Kind == SourceDocKinds.Lenex);
        Assert.Equal((RuzaLenex, SourceDocStatuses.Downloaded), (doc.Url, doc.Status));
    }

    [Fact]
    public async Task Run_Lenex_Found_ButPerRunSpent_StaysPresent()
    {
        var w = NewWorld();
        w.Client.Files[RuzaLenex] = Lxf;
        w.Settings.Values[SourceDocRules.PerRunKey] = 1;

        await w.RunAsync();

        // Лимит ушёл на протокол: Lenex найден, но ждёт следующего захода.
        Assert.Equal([UrlA], w.Client.Downloads);
        Assert.Equal(SourceLenexStatuses.Present, (await LenexStatusesAsync(w))["mad-wave-challenge-2026-ruza"]);
    }

    [Fact]
    public async Task Run_Lenex_ArchiveLink_NoProbe_Downloaded()
    {
        const string lxfUrl = "https://storage.yandexcloud.net/s4y-v3/145998/C.lxf";
        var w = NewWorld();
        w.Client.Entries = [Entry("mad-wave-challenge-2016-kazan", new DateOnly(2016, 5, 6),
            (UrlA, SourceDocKinds.FinalProtocol), (lxfUrl, SourceDocKinds.Lenex))];
        w.Client.Files[lxfUrl] = Lxf;

        var report = await w.RunAsync();

        Assert.Empty(w.Client.Probes);
        Assert.Equal((0, 2), (report.LenexChecked, report.Downloaded));
        Assert.Equal(SourceLenexStatuses.Downloaded, (await LenexStatusesAsync(w))["mad-wave-challenge-2016-kazan"]);
        Assert.Contains("RUS/20160506_swim4you_mad-wave-challenge-2016-kazan/lenex.lxf", w.Store.Saved.Keys);
    }

    [Fact]
    public async Task Run_Lenex_NotZip_IsFailedRow_StatusPresent()
    {
        var w = NewWorld();
        w.Client.Files[RuzaLenex] = Encoding.ASCII.GetBytes("<html>заглушка</html>");

        await w.RunAsync();

        await using var db = Db(w.DbName);
        var doc = await db.SourceDocuments.SingleAsync(d => d.Kind == SourceDocKinds.Lenex);
        Assert.Equal((SourceDocStatuses.Failed, "не Lenex (zip) по сигнатуре"), (doc.Status, doc.Error));
        Assert.Equal(SourceLenexStatuses.Present, (await LenexStatusesAsync(w))["mad-wave-challenge-2026-ruza"]);
    }

    [Fact]
    public async Task Run_Lenex_ProbeFails_StaysUnknown_RetriedNextRun()
    {
        var w = NewWorld();
        w.Client.ProbeFailWith = "HTTP 503";

        var report = await w.RunAsync();

        Assert.Contains("Lenex не проверен: mad-wave-challenge-2026-ruza — HTTP 503", report.Lines);
        Assert.Equal(SourceLenexStatuses.Unknown, (await LenexStatusesAsync(w))["mad-wave-challenge-2026-ruza"]);

        w.Client.ProbeFailWith = null;
        w.Clock.Now = T0.AddHours(1);
        await w.RunAsync();
        Assert.Equal(2, w.Client.Probes.Count);
        Assert.Equal(SourceLenexStatuses.Absent, (await LenexStatusesAsync(w))["mad-wave-challenge-2026-ruza"]);
    }

    [Fact]
    public async Task Run_Again_DownloadsNothing()
    {
        var w = NewWorld();
        await w.RunAsync();
        w.Client.Downloads.Clear();
        w.Clock.Now = T0.AddDays(2);

        var report = await w.RunAsync();

        Assert.Empty(w.Client.Downloads);
        Assert.Equal((0, 0, 0, 0), (report.NewCompetitions, report.DueCompetitions, report.Downloaded, report.Waiting));
    }

    [Fact]
    public async Task Run_PerRunLimit_LeavesRestWaiting()
    {
        var w = NewWorld();
        w.Settings.Values[SourceDocRules.PerRunKey] = 1;

        var first = await w.RunAsync();
        Assert.Equal((1, 1), (first.Downloaded, first.Waiting));
        Assert.Equal([UrlA], w.Client.Downloads);

        // Второе соревнование ещё не трогали — ему пора сразу, срок ждать не надо.
        var second = await w.RunAsync();
        Assert.Equal((1, 0), (second.Downloaded, second.Waiting));
        Assert.Equal([UrlA, UrlB], w.Client.Downloads);
    }

    [Fact]
    public async Task Run_FailedDownload_RetriedOnlyAfterCompetitionGap()
    {
        var w = NewWorld();
        w.Client.Files.Remove(UrlA);

        var first = await w.RunAsync();
        Assert.Equal((1, 1, 1), (first.Downloaded, first.Failed, first.Waiting));
        await using (var db = Db(w.DbName))
        {
            var doc = await db.SourceDocuments.SingleAsync(d => d.Url == UrlA);
            Assert.Equal((SourceDocStatuses.Failed, "HTTP 404", 1), (doc.Status, doc.Error, doc.Attempts));
        }

        // Через час — рано: соревнование трогали меньше SourceDocsCompetitionGapHours назад.
        w.Client.Files[UrlA] = Pdf;
        w.Client.Downloads.Clear();
        w.Clock.Now = T0.AddHours(1);
        var early = await w.RunAsync();
        Assert.Empty(w.Client.Downloads);
        Assert.Equal((0, 1), (early.DueCompetitions, early.Waiting));

        w.Clock.Now = T0.AddHours(25);
        var later = await w.RunAsync();
        Assert.Equal((1, 0, 0), (later.Downloaded, later.Failed, later.Waiting));
        await using (var db = Db(w.DbName))
        {
            var doc = await db.SourceDocuments.SingleAsync(d => d.Url == UrlA);
            Assert.Equal((SourceDocStatuses.Downloaded, 2, null), (doc.Status, doc.Attempts, doc.Error));
        }
    }

    [Fact]
    public async Task Run_NotPdf_OrStoreRefuses_IsFailedRow()
    {
        var w = NewWorld();
        w.Client.Files[UrlA] = Encoding.ASCII.GetBytes("<html>404</html>");
        w.Store.FailWith = "403 нет права записи";

        var report = await w.RunAsync();

        Assert.Equal((0, 2), (report.Downloaded, report.Failed));
        Assert.Empty(w.Store.Saved);
        await using var db = Db(w.DbName);
        Assert.Equal("не PDF по сигнатуре", (await db.SourceDocuments.SingleAsync(d => d.Url == UrlA)).Error);
        Assert.Equal("403 нет права записи", (await db.SourceDocuments.SingleAsync(d => d.Url == UrlB)).Error);
    }

    [Fact]
    public async Task Run_LinkReplaced_OldGoneNewDownloaded()
    {
        var w = NewWorld();
        await w.RunAsync();

        const string urlA2 = "https://storage.yandexcloud.net/s4y-v3/9/a2.pdf";
        w.Client.Entries[0] = Entry("mad-wave-challenge-2026-ruza", new DateOnly(2026, 12, 5), (urlA2, SourceDocKinds.FinalProtocol));
        w.Client.Files[urlA2] = Pdf;
        w.Clock.Now = T0.AddDays(2);

        var report = await w.RunAsync();

        Assert.Equal(1, report.Downloaded);
        await using var db = Db(w.DbName);
        Assert.Equal(SourceDocStatuses.Gone, (await db.SourceDocuments.SingleAsync(d => d.Url == UrlA)).Status);
        Assert.Equal(SourceDocStatuses.Downloaded, (await db.SourceDocuments.SingleAsync(d => d.Url == urlA2)).Status);
    }

    [Fact]
    public async Task Run_DryRun_WritesNothing()
    {
        var w = NewWorld();

        var report = await w.RunAsync(dryRun: true);

        Assert.Equal((2, 2, 0), (report.Matched, report.Downloaded, report.Waiting));
        Assert.Equal(2, report.Lines.Count(l => l.StartsWith("скачала бы: RUS/", StringComparison.Ordinal)));
        Assert.Contains($"проверила бы Lenex: {RuzaLenex}", report.Lines);
        Assert.Empty(w.Client.Probes);
        Assert.Empty(w.Client.Downloads);
        Assert.Empty(w.Store.Saved);
        await using var db = Db(w.DbName);
        Assert.Equal(0, await db.SourceCompetitions.CountAsync());
    }

    [Fact]
    public async Task Run_StoreNotConfigured_SkipsWithoutNetwork()
    {
        var w = NewWorld();
        w.Store.Configured = false;

        var report = await w.RunAsync();

        Assert.NotNull(report.Skipped);
        Assert.Equal(0, w.Client.ListCalls);
    }

    [Fact]
    public async Task Run_EmptyList_Throws()
    {
        var w = NewWorld();
        w.Client.Entries = [];
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.RunAsync());
    }

    // ── Склад: свой ключ адреса ────────────────────────────────────────────────

    private static SourceDocumentStore Store(params (string Key, string Value)[] config) =>
        new(Microsoft.Extensions.Configuration.MemoryConfigurationBuilderExtensions.AddInMemoryCollection(
            new Microsoft.Extensions.Configuration.ConfigurationBuilder(),
            config.Select(c => new KeyValuePair<string, string?>(c.Key, c.Value))).Build());

    [Fact]
    public void Store_OwnKey_Configured_InboxKeyAlone_Not()
    {
        // Адрес входящих задачу НЕ включает: иначе её не развести с обходом входящих в ProdAdmin.
        var inboxOnly = Store(("Inbox:BlobAccountUrl", "https://x.blob.core.windows.net"));
        Assert.False(inboxOnly.IsConfigured);
        Assert.Equal("не задан (SourceDocs:LocalFolder и SourceDocs:BlobAccountUrl пусты)", inboxOnly.Describe);

        var own = Store((SourceDocumentStore.BlobAccountUrlKey, "https://x.blob.core.windows.net/"));
        Assert.True(own.IsConfigured);
        Assert.Equal("https://x.blob.core.windows.net/inbox", own.Describe);

        var ownContainer = Store((SourceDocumentStore.BlobAccountUrlKey, "https://x.blob.core.windows.net"), (SourceDocumentStore.ContainerKey, "docs"));
        Assert.Equal("https://x.blob.core.windows.net/docs", ownContainer.Describe);
    }

    [Fact]
    public void Store_Credential_ManagedIdentityOnProd_AzLoginOtherwise()
    {
        static IConfiguration Cfg(params (string Key, string? Value)[] c) => new ConfigurationBuilder()
            .AddInMemoryCollection(c.Select(x => new KeyValuePair<string, string?>(x.Key, x.Value))).Build();

        Assert.IsType<Azure.Identity.AzureCliCredential>(SourceDocumentStore.Credential(Cfg()));
        Assert.IsType<Azure.Identity.ManagedIdentityCredential>(
            SourceDocumentStore.Credential(Cfg((SourceDocumentStore.ManagedIdentityKey, "true"))));
    }

    // ── Карточка дашборда ──────────────────────────────────────────────────────

    private static async Task<SourceDocsCard> CardAsync(World w)
    {
        await using var db = Db(w.DbName);
        return await new SourceDocsCardService(db, w.Store, w.Settings).GetAsync();
    }

    [Fact]
    public async Task Card_NothingYet_NeutralWhenDisabled()
    {
        var w = NewWorld();

        var card = await CardAsync(w);

        Assert.Equal((false, true, "тестовый склад", SourceDocRules.DefaultFilter), (card.Enabled, card.StoreConfigured, card.Store, card.Filter));
        Assert.Equal(new SourceDocsCardCounts(0, 0, 0, 0, 0, 0, 0), card.Totals);
        Assert.Equal(SourceDocsCardRules.ToneNeutral, card.Tone);
        Assert.Null(card.LastRun);
        Assert.Empty(card.Sources);
    }

    [Fact]
    public async Task Card_CountsFinalProtocolsByStatus()
    {
        var w = NewWorld();
        w.Client.Files.Remove(UrlB);          // 2025 — не скачается
        await w.RunAsync();
        // Ссылку 2026 заменили: старая строка — gone, новая ждёт (соревнованию ещё не пора).
        const string urlA2 = "https://storage.yandexcloud.net/s4y-v3/9/a2.pdf";
        w.Client.Entries[0] = Entry("mad-wave-challenge-2026-ruza", new DateOnly(2026, 12, 5), (urlA2, SourceDocKinds.FinalProtocol));
        w.Clock.Now = T0.AddHours(1);
        await w.RunAsync();
        await using (var db = Db(w.DbName))
        {
            db.JobRunLog.Add(new() { Name = JobNames.SourceDocs, Trigger = JobTriggers.Cli, StartedAt = T0, FinishedAt = T0, Success = true, Summary = "старый" });
            db.JobRunLog.Add(new() { Name = JobNames.SourceDocs, Trigger = JobTriggers.Schedule, StartedAt = T0.AddHours(1), FinishedAt = T0.AddHours(1), Success = true, Summary = "свежий" });
            db.JobRunLog.Add(new() { Name = JobNames.Discovery, Trigger = JobTriggers.Schedule, StartedAt = T0.AddHours(2), FinishedAt = T0.AddHours(2), Success = false, Error = "чужая задача" });
            await db.SaveChangesAsync();
        }

        var card = await CardAsync(w);

        // Онлайн-результаты в счёт не входят; gone — отдельно от «всего».
        Assert.Equal(new SourceDocsCardCounts(Competitions: 2, Total: 2, Downloaded: 0, Waiting: 1, Failed: 1, Gone: 1, DownloadedBytes: 0), card.Totals);
        Assert.Equal(card.Totals, Assert.Single(card.Sources).Counts);
        var failed = Assert.Single(card.RecentFailed);
        Assert.Equal((UrlB, "HTTP 404", 1), (failed.Url, failed.Error, failed.Attempts));
        Assert.Empty(card.RecentDownloaded);
        Assert.Equal("свежий", card.LastRun!.Summary);
        Assert.Equal(SourceDocsCardRules.ToneWarning, card.Tone);
        Assert.Equal(["Не скачалось файлов: 1"], card.Reasons);
    }

    [Fact]
    public async Task Card_AllDownloaded_Ok_WithBytesAndRecent()
    {
        var w = NewWorld();
        await w.RunAsync();

        var card = await CardAsync(w);

        Assert.Equal(new SourceDocsCardCounts(2, 2, 2, 0, 0, 0, Pdf.Length * 2), card.Totals);
        Assert.Equal(SourceDocsCardRules.ToneOk, card.Tone);
        Assert.Equal(2, card.RecentDownloaded.Count);
        Assert.All(card.RecentDownloaded, d => Assert.StartsWith("RUS/", d.BlobPath));
        Assert.Equal(new SourceDocsCardLenex(Unknown: 0, Absent: 2, Present: 0, Downloaded: 0), card.Lenex);
    }

    // ── Внос протоколов ───────────────────────────────────────────────────

    private const string RuzaKey = "mad-wave-challenge-2026-ruza";

    private static World ImportWorld(int perRun = 5)
    {
        var w = NewWorld();
        w.Settings.Values[SourceDocRules.ImportEnabledKey] = true;
        w.Settings.Values[SourceDocRules.ImportPerRunKey] = perRun;
        return w;
    }

    [Fact]
    public async Task Import_Disabled_NothingImported()
    {
        var w = NewWorld();

        var report = await w.RunAsync();

        Assert.Equal((0, 0, 0), (report.Imported, report.ImportFailed, report.ImportWaiting));
        Assert.Empty(w.Importer.Calls);
        Assert.DoesNotContain("внос", SourceDocRules.Summary(report));
    }

    [Fact]
    public async Task Import_Enabled_ImportsDownloadedProtocols_NewestFirst_OncePerDocument()
    {
        var w = ImportWorld(perRun: 1);

        var first = await w.RunAsync();

        // За прогон — один протокол, самый новый; название и ключи — из журнала источника.
        Assert.Equal((1, 0, 1), (first.Imported, first.ImportFailed, first.ImportWaiting));
        var request = Assert.Single(w.Reader.Requests);
        Assert.Equal((RuzaKey, "RUS", new DateOnly(2026, 12, 5), SourceKeys.Swim4You, RuzaKey),
            (request.CompetitionName, request.Country, request.FallbackDate!.Value, request.SourceKey, request.SourceExternalKey));
        // Два дня — многодневное событие с названием соревнования.
        Assert.Equal(("final-protocol.pdf", RuzaKey), (w.Importer.Calls[0].FileName, w.Importer.Calls[0].Options!.NewEventName));
        Assert.Contains("внос: внесено 1, не внесено 0, ждут 1", SourceDocRules.Summary(first));

        var second = await w.RunAsync();
        var third = await w.RunAsync();

        Assert.Equal((1, 0, 0), (second.Imported, second.ImportFailed, second.ImportWaiting));
        Assert.Equal((0, 0, 0), (third.Imported, third.ImportFailed, third.ImportWaiting));
        Assert.Equal(2, w.Importer.Calls.Count);

        await using var db = Db(w.DbName);
        var doc = await db.SourceDocuments.SingleAsync(d => d.Url == UrlA);
        Assert.Equal((SourceImportStatuses.Imported, (int?)10, T0), (doc.ImportStatus, doc.ImportedRows, doc.ImportAttemptAt!.Value));
        Assert.Null(doc.ImportError);
    }

    [Fact]
    public async Task Import_ReaderRefuses_MarkedFailed_NotRetried_UntilFlag()
    {
        var w = ImportWorld();
        w.Reader.Refusals[RuzaKey] = "протокол разобран не чисто: непонятых строк 3";

        var report = await w.RunAsync();

        Assert.Equal((1, 1, 0), (report.Imported, report.ImportFailed, report.ImportWaiting));
        Assert.Single(w.Importer.Calls); // внесён только второй протокол
        await using (var db = Db(w.DbName))
        {
            var doc = await db.SourceDocuments.SingleAsync(d => d.Url == UrlA);
            Assert.Equal((SourceImportStatuses.Failed, "протокол разобран не чисто: непонятых строк 3"), (doc.ImportStatus, doc.ImportError));
        }

        // Сам не повторяется.
        var again = await w.RunAsync();
        Assert.Equal((0, 0, 0), (again.Imported, again.ImportFailed, again.ImportWaiting));

        // Читалку поправили — повтор флагом.
        w.Reader.Refusals.Clear();
        var retried = await w.RunAsync(retryFailedImports: true);
        Assert.Equal((1, 0), (retried.Imported, retried.ImportFailed));
        await using var db2 = Db(w.DbName);
        Assert.Equal(SourceImportStatuses.Imported, (await db2.SourceDocuments.SingleAsync(d => d.Url == UrlA)).ImportStatus);
    }

    [Fact]
    public async Task Import_ImporterReportsErrors_MarkedFailedWithReason()
    {
        var w = ImportWorld(perRun: 1);
        w.Importer.Result = new ImportResult { TotalRows = 10, Created = 0, Errors = 10, ErrorMessages = ["Competition ID 5 already has results"] };

        var report = await w.RunAsync();

        Assert.Equal((0, 1), (report.Imported, report.ImportFailed));
        await using var db = Db(w.DbName);
        var doc = await db.SourceDocuments.SingleAsync(d => d.Url == UrlA);
        Assert.Equal(SourceImportStatuses.Failed, doc.ImportStatus);
        Assert.Contains("already has results", doc.ImportError);
    }

    [Fact]
    public async Task Import_CompetitionAlreadyInBase_MarkedImported_WithoutImport()
    {
        var w = ImportWorld(perRun: 1);
        await using (var seed = Db(w.DbName))
        {
            seed.Competitions.Add(new Swimm.Domain.Entities.Competition
            {
                Name = "Руза", Date = "05/12/2026", PoolType = "25m", SourceKey = SourceKeys.Swim4You, SourceExternalKey = RuzaKey,
            });
            await seed.SaveChangesAsync();
        }

        var report = await w.RunAsync();

        Assert.Equal((1, 0), (report.Imported, report.ImportFailed));
        Assert.Empty(w.Importer.Calls);
        Assert.Empty(w.Reader.Requests);
        await using var db = Db(w.DbName);
        var doc = await db.SourceDocuments.SingleAsync(d => d.Url == UrlA);
        Assert.Equal((SourceImportStatuses.Imported, "соревнование уже было в базе"), (doc.ImportStatus, doc.ImportError));
    }

    [Fact]
    public async Task Import_StoreReadFails_DocumentUntouched_RetriedNextRun()
    {
        var w = ImportWorld();
        w.Store.ReadFailWith = "403";

        var report = await w.RunAsync();

        Assert.Equal((0, 0, 2), (report.Imported, report.ImportFailed, report.ImportWaiting));
        w.Store.ReadFailWith = null;
        Assert.Equal(2, (await w.RunAsync()).Imported);
    }

    [Fact]
    public async Task Import_DryRun_ReadsAndReports_WritesNothing()
    {
        var w = ImportWorld();
        await w.RunAsync();                       // скачали и внесли
        await using (var reset = Db(w.DbName))
        {
            foreach (var d in await reset.SourceDocuments.ToListAsync()) d.ImportStatus = null;
            await reset.SaveChangesAsync();
        }
        w.Importer.Calls.Clear();

        var report = await w.RunAsync(dryRun: true);

        Assert.Equal(2, report.Imported);
        Assert.Contains(report.Lines, l => l.StartsWith("внесла бы: " + RuzaKey));
        Assert.Empty(w.Importer.Calls);
        await using var db = Db(w.DbName);
        Assert.All(await db.SourceDocuments.Where(d => d.Kind == SourceDocKinds.FinalProtocol).ToListAsync(), d => Assert.Null(d.ImportStatus));
    }

    [Fact]
    public void Rules_NeedsImport_OnlyDownloadedFinalProtocolNotTriedYet()
    {
        Assert.True(SourceDocRules.NeedsImport(SourceDocKinds.FinalProtocol, SourceDocStatuses.Downloaded, "p", null));
        Assert.False(SourceDocRules.NeedsImport(SourceDocKinds.Lenex, SourceDocStatuses.Downloaded, "p", null));
        Assert.False(SourceDocRules.NeedsImport(SourceDocKinds.FinalProtocol, SourceDocStatuses.Seen, null, null));
        Assert.False(SourceDocRules.NeedsImport(SourceDocKinds.FinalProtocol, SourceDocStatuses.Downloaded, "p", SourceImportStatuses.Failed));
        Assert.False(SourceDocRules.NeedsImport(SourceDocKinds.FinalProtocol, SourceDocStatuses.Downloaded, "p", SourceImportStatuses.Imported));
        Assert.True(SourceDocRules.IsValidImportPerRun(1) && SourceDocRules.IsValidImportPerRun(20));
        Assert.False(SourceDocRules.IsValidImportPerRun(0) || SourceDocRules.IsValidImportPerRun(21));
    }

    [Fact]
    public async Task Card_Lenex_CountsCompetitionsByStatus_NotAsProtocols()
    {
        var w = NewWorld();
        w.Client.Files[RuzaLenex] = Lxf;
        await w.RunAsync();

        var card = await CardAsync(w);

        Assert.Equal(new SourceDocsCardLenex(Unknown: 0, Absent: 1, Present: 0, Downloaded: 1), card.Lenex);
        // Lenex в счёт итоговых протоколов не входит.
        Assert.Equal(2, card.Totals.Total);
        Assert.Equal(new SourceDocsCardLenex(1, 1, 1, 1), SourceDocsCardRules.CountLenex(
            [SourceLenexStatuses.Unknown, SourceLenexStatuses.Absent, SourceLenexStatuses.Present, SourceLenexStatuses.Downloaded]));
    }

    [Fact]
    public void CardRules_Reasons()
    {
        var clean = new SourceDocsCardCounts(1, 1, 1, 0, 0, 0, 10);
        var failedRun = new SourceDocsCardRun(T0, T0, false, JobTriggers.Schedule, null, "HTTP 503", null);

        // Выключенная задача без склада — не причина; включённая — причина.
        Assert.Empty(SourceDocsCardRules.Reasons(false, false, "не задан", clean, null));
        Assert.Equal(["Задача включена, а склад документов не задан"], SourceDocsCardRules.Reasons(true, false, "не задан", clean, null));
        Assert.Equal(["Последний прогон упал: HTTP 503"], SourceDocsCardRules.Reasons(true, true, "x", clean, failedRun));
        Assert.Equal(SourceDocsCardRules.ToneOk, SourceDocsCardRules.Tone(false, clean, []));
    }

    // ── Документы со страницы соревнования ──────────────────────────────────────

    private const string RegUrl = "https://storage.yandexcloud.net/s4y-v3/10/reg.pdf";
    private const string StatuteUrl = "https://storage.yandexcloud.net/s4y-v3/11/statute.pdf";
    private const string TrainingUrl = "https://storage.yandexcloud.net/s4y-v3/12/training.pdf";
    private const string TimingUrl = "https://storage.yandexcloud.net/s4y-v3/13/timing.pdf";
    private const string RuzaPage = "https://swim4you.ru/events/mad-wave-challenge-2025-ruza";
    private const string RuzaDocs = "RUS/20251206_swim4you_mad-wave-challenge-2025-ruza/docs/";

    /// <summary>Раздел «Документы» — как на странице события swim4you 21.12.2026 (классы сокращены).</summary>
    private static string FileBox(string label, string href) =>
        $"""<div class="col-span-6"><div class="file_box p-3"><div class="file_content"><p class="mb-2">{label}</p><a href="{href}" rel="noopener noreferrer" target="_blank" class="btn"><span class="iconify"></span>Скачать</a></div></div></div>""";

    [Fact]
    public void EventPage_ReadsDocumentsWithKinds()
    {
        var html = "<div id=\"documents_section\">" +
                   FileBox("Положение соревнований", StatuteUrl) + FileBox("Регламент соревнований", RegUrl) +
                   FileBox("Заявочный протокол от 1 декабря", "https://storage.yandexcloud.net/s4y-v3/14/entry.pdf") +
                   FileBox("Расписание тренировок 5 декабря", TrainingUrl) + FileBox("Тайминг на 6 декабря", TimingUrl) +
                   FileBox("Документы на присвоение", "https://storage.yandexcloud.net/s4y-v3/15/rank.pdf") +
                   FileBox("Схема проезда", "https://storage.yandexcloud.net/s4y-v3/16/map.jpg") + "</div>";

        var docs = Swim4YouEventPageParser.Parse(html);

        Assert.Equal(
            [SourceDocKinds.Statute, SourceDocKinds.Regulations, SourceDocKinds.EntryList,
             SourceDocKinds.EventOther, SourceDocKinds.Timing, SourceDocKinds.EventOther],
            docs.Select(d => d.Kind));
        Assert.Equal("Заявочный протокол от 1 декабря", docs[2].Label);
        Assert.Equal(StatuteUrl, docs[0].Url);
    }

    [Fact]
    public void EventDocBlobPath_KindAndLabelInLatin_UniqueWithinCompetition()
    {
        var first = SourceDocRules.EventDocBlobPath("rus", new DateOnly(2026, 12, 5), "swim4you",
            "mad-wave-challenge-2026-ruza", SourceDocKinds.EntryList, "Заявочный протокол на 30.11", []);
        Assert.Equal("RUS/20261205_swim4you_mad-wave-challenge-2026-ruza/docs/entry-list_zayavochnyj-protokol-na-30-11.pdf", first);

        var second = SourceDocRules.EventDocBlobPath("rus", new DateOnly(2026, 12, 5), "swim4you",
            "mad-wave-challenge-2026-ruza", SourceDocKinds.EntryList, "Заявочный протокол на 30.11", [first]);
        Assert.EndsWith("/docs/entry-list_zayavochnyj-protokol-na-30-11-2.pdf", second);

        Assert.Equal("reglament-sorevnovanij", SourceDocRules.Slug("Регламент соревнований"));
        Assert.Equal("doc", SourceDocRules.Slug("  "));
    }

    [Fact]
    public void EventPage_IsDue_OnceForOldCompetition_RepeatedForFreshOne()
    {
        var old = new DateOnly(2025, 12, 6);
        var fresh = new DateOnly(2026, 12, 5);
        Assert.True(SourceDocRules.IsEventPageDue(null, old, T0, 24));
        Assert.False(SourceDocRules.IsEventPageDue(T0.AddDays(-90), old, T0, 24));
        Assert.False(SourceDocRules.IsEventPageDue(T0.AddHours(-2), fresh, T0, 24));
        Assert.True(SourceDocRules.IsEventPageDue(T0.AddHours(-25), fresh, T0, 24));
    }

    [Fact]
    public void EventDocKinds_Setting_AcceptsOnlyEventPageKinds()
    {
        Assert.True(SourceDocRules.IsValidEventDocKinds(SourceDocRules.DefaultEventDocKinds));
        Assert.True(SourceDocRules.IsValidEventDocKinds("regulations, timing"));
        Assert.False(SourceDocRules.IsValidEventDocKinds("regulations,final-protocol"));
        Assert.False(SourceDocRules.IsValidEventDocKinds(""));
    }

    /// <summary>Мир с одним старым соревнованием: меньше запросов — меньше настоящих пауз в тесте.</summary>
    private static World EventDocsWorld(int perRun)
    {
        var w = NewWorld();
        w.Client.Entries = [Entry("mad-wave-challenge-2025-ruza", new DateOnly(2025, 12, 6), (UrlB, SourceDocKinds.FinalProtocol))];
        w.Client.EventPages[RuzaPage] =
        [
            new SourceArchiveDocument(RegUrl, "Регламент соревнований", SourceDocKinds.Regulations),
            new SourceArchiveDocument(StatuteUrl, "Положение соревнований", SourceDocKinds.Statute),
            new SourceArchiveDocument(TrainingUrl, "Расписание тренировок", SourceDocKinds.EventOther),
            new SourceArchiveDocument(TimingUrl, "Тайминг на 6 декабря", SourceDocKinds.Timing),
        ];
        w.Client.Files[RegUrl] = Pdf;
        w.Client.Files[StatuteUrl] = Pdf;
        w.Client.Files[TrainingUrl] = Pdf;
        w.Client.Files[TimingUrl] = Pdf;
        w.Settings.Values[SourceDocRules.EventDocsPerRunKey] = perRun;
        return w;
    }

    [Fact]
    public async Task EventDocs_ImportantKindsGoToDocsFolder_RestStayInJournal()
    {
        var w = EventDocsWorld(perRun: 10);

        var report = await w.RunAsync();

        Assert.Equal((1, 2, 0), (report.EventPages, report.EventDocsDownloaded, report.EventDocsFailed));
        Assert.Equal([RuzaPage], w.Client.PageReads);
        Assert.Contains(RuzaDocs + "regulations_reglament-sorevnovanij.pdf", w.Store.Saved.Keys);
        Assert.Contains(RuzaDocs + "statute_polozhenie-sorevnovanij.pdf", w.Store.Saved.Keys);
        // Тренировки и тайминг не качаем — их нет ни в запросах, ни на складе.
        Assert.DoesNotContain(TrainingUrl, w.Client.Downloads);
        Assert.DoesNotContain(TimingUrl, w.Client.Downloads);

        await using var db = Db(w.DbName);
        var docs = await db.SourceDocuments.ToListAsync();
        Assert.Equal(SourceDocStatuses.Seen, docs.Single(d => d.Url == TrainingUrl).Status);
        Assert.Equal(SourceDocStatuses.Seen, docs.Single(d => d.Url == TimingUrl).Status);
        Assert.Equal(SourceDocStatuses.Downloaded, docs.Single(d => d.Url == RegUrl).Status);

        // Второй прогон: старое соревнование страницу не перечитывает, а архив не гасит её документы.
        var again = await w.RunAsync();
        Assert.Equal((0, 0), (again.EventPages, again.EventDocsDownloaded));
        Assert.Single(w.Client.PageReads);
        await using var db2 = Db(w.DbName);
        Assert.Equal(SourceDocStatuses.Downloaded, (await db2.SourceDocuments.SingleAsync(d => d.Url == RegUrl)).Status);
        Assert.DoesNotContain(await db2.SourceDocuments.ToListAsync(), d => d.Status == SourceDocStatuses.Gone);
    }

    [Fact]
    public async Task EventDocs_RequestBudget_CountsPagesAndFiles()
    {
        var w = EventDocsWorld(perRun: 2);

        var report = await w.RunAsync();

        // Два запроса: страница и один файл; второй файл ждёт следующего прогона.
        Assert.Equal((1, 1, 1), (report.EventPages, report.EventDocsDownloaded, report.EventDocsWaiting));
        Assert.Single(w.Client.Downloads, u => u is RegUrl or StatuteUrl);
    }

    [Fact]
    public async Task EventDocs_FileAlreadyInStore_IsTakenWithoutRequest()
    {
        var w = EventDocsWorld(perRun: 1);
        w.Store.Saved[RuzaDocs + "regulations_reglament-sorevnovanij.pdf"] = Pdf;
        w.Store.Saved[RuzaDocs + "statute_polozhenie-sorevnovanij.pdf"] = Pdf;

        var report = await w.RunAsync();

        // Единственный запрос — страница; оба файла взяты со склада, к источнику за ними не ходили.
        Assert.Equal((1, 2, 0, 0), (report.EventPages, report.EventDocsDownloaded, report.EventDocsFailed, report.EventDocsWaiting));
        Assert.DoesNotContain(RegUrl, w.Client.Downloads);
        Assert.DoesNotContain(StatuteUrl, w.Client.Downloads);
        await using var db = Db(w.DbName);
        var reg = await db.SourceDocuments.SingleAsync(d => d.Url == RegUrl);
        Assert.Equal((SourceDocStatuses.Downloaded, (long?)Pdf.Length), (reg.Status, reg.Size));
    }

    [Fact]
    public async Task EventDocs_PageFails_IsRetriedNextRun()
    {
        var w = EventDocsWorld(perRun: 1);
        w.Client.PageFailWith = "HTTP 503";

        var report = await w.RunAsync();

        Assert.Equal(0, report.EventPages);
        Assert.Contains(report.Lines, l => l.Contains("страница события не прочитана"));
        await using var db = Db(w.DbName);
        Assert.Null((await db.SourceCompetitions.SingleAsync()).EventPageCheckedAt);
    }

    // ── Календарь будущих стартов ───────────────────────────────────────────────

    /// <summary>Карточка — как на swim4you.ru/events 22.12.2026 (атрибуты сокращены).</summary>
    private static string CalendarCard(string date, string key, string title, string city) =>
        $"""<div class="card min-h-full"><img src="https://storage.yandexcloud.net/s4y-v3/1/a.webp" class="card__img"><div class="card__date text-sm" data-v-1><span class="iconify i-ri:calendar-2-line text-sub"></span> {date}</div><div class="card__meta" data-v-1><p class="event_card__prefix mb-0">Серия</p><a href="/events/{key}" class="event_card__title card_title_large" data-v-1>{title}</a><div class="px-2"><span class="iconify i-ri:map-pin-2-line" aria-hidden="true"></span> {city}</div><a href="/order-event/create?id=238" class="btn"> Подать заявку </a></div></div>""";

    [Fact]
    public void Calendar_ReadsFutureStarts()
    {
        var html = "<a href=\"/events/?cat=5\">Mad Wave Classic</a>" +
                   CalendarCard("23 - 24 янв. 2027", "vserossiiskaia-matcevaia-vstreca-2027-sankt-peterburg", "Всероссийская матчевая встреча 2027 Санкт-Петербург", "Санкт-Петербург") +
                   CalendarCard("6 - 7 фев. 2027", KazanKey, "Mad Wave Classic 2027 Казань, 1 этап", "Казань");

        var entries = Swim4YouCalendarParser.Parse(html);

        Assert.Equal(2, entries.Count);
        var kazan = entries[1];
        Assert.Equal((KazanKey, "Mad Wave Classic 2027 Казань, 1 этап", "Казань", "6 - 7 фев. 2027", new DateOnly(2027, 2, 6), KazanPage),
            (kazan.ExternalKey, kazan.Title, kazan.City, kazan.DateLabel, kazan.DateStart!.Value, kazan.EventUrl));
        Assert.Empty(kazan.Documents);
        Assert.Empty(Swim4YouCalendarParser.Parse("<html></html>"));
    }

    [Theory]
    // Старт 6 февраля; проверки — 3, 5 и 6 февраля в 06:00 по Москве (03:00 UTC).
    [InlineData("2027-01-10T10:00", "2027-01-16T10:00", false)] // далеко, недели не прошло
    [InlineData("2027-01-10T10:00", "2027-01-17T10:00", true)]  // раз в неделю
    [InlineData("2027-02-02T10:00", "2027-02-03T02:59", false)]
    [InlineData("2027-02-02T10:00", "2027-02-03T03:00", true)]  // за 3 дня
    [InlineData("2027-02-03T03:05", "2027-02-04T12:00", false)] // за 2 дня проверки нет
    [InlineData("2027-02-03T03:05", "2027-02-05T03:00", true)]  // за 1 день
    [InlineData("2027-02-05T03:05", "2027-02-06T03:00", true)]  // утро старта
    [InlineData("2027-02-06T03:05", "2027-02-06T15:00", false)]
    [InlineData("2027-02-02T10:00", "2027-02-04T12:00", true)]  // проверку «за 3 дня» пропустили — догоняем
    [InlineData("2027-02-06T03:05", "2027-02-07T04:00", true)]  // старт прошёл — раз в gapHours
    public void EventPage_Schedule_FollowsStartDate(string checkedAt, string now, bool expected) =>
        Assert.Equal(expected, SourceDocRules.IsEventPageDue(Utc(checkedAt), new DateOnly(2027, 2, 6), Utc(now), 24));

    private static DateTime Utc(string text) =>
        DateTime.SpecifyKind(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

    private const string KazanKey = "mad-wave-classic-2027-kazan-1-etap";
    private const string KazanPage = "https://swim4you.ru/events/" + KazanKey;

    /// <summary>Архив — одно соревнование с уже прочитанной страницей; в календаре — Казань через полтора месяца.</summary>
    private static World CalendarWorld(int perRun = 10)
    {
        var w = NewWorld();
        w.Client.Entries = [Entry("chuzhoj-kubok-2020", new DateOnly(2020, 1, 1))];
        w.Client.Calendar =
        [
            Entry(KazanKey, new DateOnly(2027, 2, 6)),
            Entry("mad-wave-moskva-2027-i-etap", new DateOnly(2027, 3, 21)),    // серия не наша
            Entry("mad-wave-classic-2026-kazan-1-etap", new DateOnly(2026, 2, 7)), // давно прошёл
        ];
        w.Client.EventPages[KazanPage] = [new SourceArchiveDocument(RegUrl, "Регламент соревнований", SourceDocKinds.Regulations)];
        w.Client.Files[RegUrl] = Pdf;
        w.Settings.Values[SourceDocRules.EventDocsPerRunKey] = perRun;
        return w;
    }

    [Fact]
    public async Task Calendar_JournalsFutureStart_DocsJobTakesItsDocuments()
    {
        var w = CalendarWorld();

        // Календарь файлов не качает и страниц событий не читает, документы не читают календарь.
        var calendar = await w.CalendarAsync();
        Assert.Equal((3, 1, 1, 0), (calendar.Listed, calendar.Matched, calendar.Added, calendar.Moved));
        Assert.Equal("источник swim4you: в календаре 3, наших 1 (новых 1, перенесено 0)", SourceDocRules.CalendarSummary(calendar));
        Assert.Empty(w.Client.PageReads);
        Assert.Equal(0, w.Client.ListCalls);

        var first = await w.RunAsync();
        Assert.Equal((1, 1), (first.EventPages, first.EventDocsDownloaded));
        Assert.Contains($"RUS/20270206_swim4you_{KazanKey}/docs/regulations_reglament-sorevnovanij.pdf", w.Store.Saved.Keys);

        w.Clock.Now = T0.AddHours(1);
        var second = await w.RunAsync();
        Assert.Equal(0, second.EventPages);
        Assert.Equal(1, w.Client.CalendarCalls);

        await using var db = Db(w.DbName);
        // Lenex у будущего старта не проверен: «нет» сейчас отложило бы проверку после старта на месяц.
        Assert.Null((await db.SourceCompetitions.SingleAsync()).LenexCheckedAt);
        Assert.Equal(0, (await CardAsync(w)).Totals.Competitions);
    }

    [Fact]
    public async Task Calendar_NewRegulationBeforeStart_IsDownloadedNextToOld()
    {
        var w = CalendarWorld();
        await w.CalendarAsync();
        await w.RunAsync();
        const string reg2 = "https://storage.yandexcloud.net/s4y-v3/20/reg2.pdf";
        w.Client.EventPages[KazanPage] = [new SourceArchiveDocument(reg2, "Регламент соревнований", SourceDocKinds.Regulations)];
        w.Client.Files[reg2] = Pdf;

        w.Clock.Now = new DateTime(2027, 2, 3, 3, 30, 0, DateTimeKind.Utc);
        var report = await w.RunAsync();

        Assert.Equal((1, 1), (report.EventPages, report.EventDocsDownloaded));
        Assert.Contains($"документы изменились: {KazanKey} — новых 1, убрано 1", report.Lines);
        Assert.Contains($"RUS/20270206_swim4you_{KazanKey}/docs/regulations_reglament-sorevnovanij-2.pdf", w.Store.Saved.Keys);
    }

    [Fact]
    public async Task Calendar_StartReachesArchive_ProtocolDownloaded_ButNotImported()
    {
        var w = CalendarWorld();
        w.Settings.Values[SourceDocRules.ImportEnabledKey] = true;
        await w.CalendarAsync();
        await w.RunAsync();
        // Прошлые этапы серии в архиве есть, но их не берём: в журнале только старт из календаря.
        w.Client.Entries =
        [
            Entry(KazanKey, new DateOnly(2027, 2, 6), (UrlA, SourceDocKinds.FinalProtocol)),
            Entry("mad-wave-classic-2019-moskva", new DateOnly(2019, 3, 1), (UrlB, SourceDocKinds.FinalProtocol)),
        ];

        w.Clock.Now = new DateTime(2027, 2, 7, 18, 0, 0, DateTimeKind.Utc);
        var report = await w.RunAsync();

        Assert.Equal((1, 1), (report.Matched, report.Downloaded));
        Assert.DoesNotContain(UrlB, w.Client.Downloads);
        Assert.Equal((0, 0, 0), (report.Imported, report.ImportFailed, report.ImportWaiting));
        Assert.Empty(w.Importer.Calls);

        // Серию добавили во внос — протокол вносится.
        w.Settings.Values[SourceDocRules.ImportFilterKey] = "mad-wave-challenge,mad-wave-classic";
        Assert.Equal(1, (await w.RunAsync()).Imported);
    }

    [Fact]
    public async Task Calendar_Fails_DocsGoOnWithPreviousList()
    {
        var w = CalendarWorld();
        await w.CalendarAsync();
        await w.RunAsync();
        w.Client.CalendarFailWith = "HTTP 503";

        w.Clock.Now = new DateTime(2027, 2, 3, 3, 30, 0, DateTimeKind.Utc);
        Assert.Equal("HTTP 503", (await Assert.ThrowsAsync<HttpRequestException>(() => w.CalendarAsync())).Message);
        var report = await w.RunAsync();

        Assert.Equal(1, report.EventPages); // Казань известна по прошлому чтению — проверка за 3 дня состоялась
    }

    [Fact]
    public async Task Calendar_RecentStartAlreadyInArchive_TakenWithoutJournal()
    {
        var w = CalendarWorld(perRun: 0);
        w.Client.Entries =
        [
            Entry("mad-wave-classic-2026-moskva-6-etap", new DateOnly(2026, 12, 19), (UrlA, SourceDocKinds.FinalProtocol)),
            Entry("mad-wave-classic-2026-moskva-4-etap", new DateOnly(2026, 5, 30), (UrlB, SourceDocKinds.FinalProtocol)),
        ];

        var report = await w.RunAsync();

        Assert.Equal((1, 1), (report.Matched, report.Downloaded));
        Assert.Equal([UrlA], w.Client.Downloads);
    }

    [Fact]
    public async Task Calendar_CancelledStart_IsNotCheckedAnymore()
    {
        var w = CalendarWorld();
        w.Client.Calendar.Add(Entry("mad-wave-classic-2027-moskva-2-etap", new DateOnly(2027, 3, 6)));
        await w.CalendarAsync();
        await w.RunAsync();
        w.Client.Calendar.RemoveAt(0);

        w.Clock.Now = new DateTime(2027, 2, 3, 3, 30, 0, DateTimeKind.Utc);
        await w.CalendarAsync();
        await w.RunAsync();

        Assert.Single(w.Client.PageReads, KazanPage);
    }

    [Fact]
    public async Task EventDocs_NearestStartFirst()
    {
        var w = CalendarWorld(perRun: 1);
        w.Client.Calendar.Insert(0, Entry("mad-wave-challenge-2027-ruza", new DateOnly(2027, 11, 27)));

        await w.CalendarAsync();
        await w.RunAsync();

        Assert.Equal([KazanPage], w.Client.PageReads);
    }

    [Fact]
    public async Task Calendar_MovedStart_IsReported_AndDateUpdated()
    {
        var w = CalendarWorld();
        await w.CalendarAsync();
        w.Client.Calendar[0] = Entry(KazanKey, new DateOnly(2027, 2, 13));

        var report = await w.CalendarAsync();

        Assert.Equal((1, 0, 1), (report.Matched, report.Added, report.Moved));
        Assert.Contains(report.Lines, l => l.StartsWith("старт перенесён"));
        await using var db = Db(w.DbName);
        Assert.Equal(new DateOnly(2027, 2, 13), (await db.SourceCompetitions.SingleAsync()).DateStart);
    }

    [Fact]
    public async Task Calendar_DryRun_WritesNothing_AndEmptyCalendarThrows()
    {
        var w = CalendarWorld();
        Assert.Equal(1, (await w.CalendarAsync(dryRun: true)).Added);
        await using (var db = Db(w.DbName)) Assert.Empty(await db.SourceCompetitions.ToListAsync());

        w.Client.Calendar = [];
        await Assert.ThrowsAsync<InvalidOperationException>(() => w.CalendarAsync());
    }

    [Fact]
    public async Task Calendar_StartAlreadyInArchive_IsLeftToDocsJob()
    {
        var w = CalendarWorld(perRun: 0);
        w.Client.Entries = [Entry(KazanKey, new DateOnly(2027, 2, 6), (UrlA, SourceDocKinds.FinalProtocol))];
        w.Clock.Now = new DateTime(2027, 2, 7, 18, 0, 0, DateTimeKind.Utc);
        await w.RunAsync();
        w.Client.Calendar = [Entry(KazanKey, new DateOnly(2027, 2, 8))];

        Assert.Equal((0, 0, 0), await w.CalendarAsync() is var r ? (r.Matched, r.Added, r.Moved) : default);

        await using var db = Db(w.DbName);
        Assert.Equal(new DateOnly(2027, 2, 6), (await db.SourceCompetitions.SingleAsync()).DateStart);
    }

    // ── Общая очередь запросов двух задач ──────────────────────────────────────

    [Fact]
    public async Task Gate_ParallelCallers_OneAtATime_PauseAfterPreviousEnds()
    {
        var gate = new SourceRequestGate(TimeProvider.System);
        var gap = TimeSpan.FromMilliseconds(200);
        var spans = new System.Collections.Concurrent.ConcurrentBag<(long Start, long End)>();
        Task<int> Call() => gate.RunAsync(gap, async () =>
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            await Task.Delay(100);
            spans.Add((start, System.Diagnostics.Stopwatch.GetTimestamp()));
            return 0;
        }, CancellationToken.None);

        await Task.WhenAll(Call(), Call(), Call());

        var ordered = spans.OrderBy(s => s.Start).ToList();
        for (var i = 1; i < ordered.Count; i++)
            Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(ordered[i - 1].End, ordered[i].Start) >= gap - TimeSpan.FromMilliseconds(20));
    }

    [Fact]
    public async Task Gate_FailedRequest_ReleasesTurn_AndKeepsPause()
    {
        var gate = new SourceRequestGate(TimeProvider.System);
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            gate.RunAsync<int>(TimeSpan.Zero, () => throw new HttpRequestException("HTTP 503"), CancellationToken.None));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(7, await gate.RunAsync(TimeSpan.FromMilliseconds(200), () => Task.FromResult(7), CancellationToken.None));
        Assert.True(watch.ElapsedMilliseconds >= 170);
    }

    [Fact]
    public async Task Gate_IsSharedByCalendarAndDocs()
    {
        // Календарь только что сходил к источнику — документы ждут свою паузу, хотя это их первый запрос.
        var w = CalendarWorld(perRun: 0);
        await w.CalendarAsync();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        await w.RunAsync();
        Assert.True(watch.ElapsedMilliseconds >= SourceDocRules.MinRequestGapMs - 50);
    }
}
