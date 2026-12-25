using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Swimm.API.Hosting;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Repositories;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Открытие для поиска (A10): тексты голов (SeoText), разбор пути и вставка в html (SeoPages),
/// состав sitemap.xml (SeoRepository) — скрытые из поиска, пловцы групп, псевдо- и склеенные
/// клубы в него не попадают.
/// </summary>
public class SeoPagesTests
{
    // ── SeoText ──────────────────────────────────────────────────────────────

    private static SeoSwimmerFacts Swimmer(string he = "נועה", string heLast = "כהן",
        string? club = "מכבי חיפה", bool hidden = false, int swims = 12, int comps = 4, int birthYear = 1990) =>
        new(7, he, heLast, "Noa", "Cohen", club, "Maccabi Haifa", hidden, birthYear, swims, comps);

    [Fact]
    public void Swimmer_HebrewNameByDefault_NoBirthYear()
    {
        var head = SeoText.Swimmer(Swimmer(), Year);

        Assert.Equal("נועה כהן — swimming results · SwimHub", head.Title);
        Assert.Contains("נועה כהן (מכבי חיפה)", head.Description);
        Assert.Contains("12 swims at 4 competitions", head.Description);
        Assert.Equal("/swimmers/7", head.CanonicalPath);
        Assert.False(head.NoIndex);
    }

    [Fact]
    public void Swimmer_NoHebrewName_FallsBackToEnglish()
    {
        var head = SeoText.Swimmer(Swimmer(he: "", heLast: " "), Year);
        Assert.StartsWith("Noa Cohen —", head.Title);
    }

    [Fact]
    public void Swimmer_HiddenFromSearch_IsNoIndex()
    {
        Assert.True(SeoText.Swimmer(Swimmer(hidden: true), Year).NoIndex);
    }

    // ── Дети не индексируются (решение Влада 14.10.2026) ─────────────────────

    private const int Year = 2026;

    [Theory]
    [InlineData(2007, true)]   // 2026 − 2007 = 19 → 18 исполнилось наверняка
    [InlineData(2008, false)]  // в 2026 может быть ещё 17 — до дня рождения
    [InlineData(2014, false)]
    [InlineData(0, false)]     // год неизвестен — считаем ребёнком
    public void IsCertainlyAdult_ByBirthYearOnly(int birthYear, bool adult)
    {
        Assert.Equal(adult, SeoText.IsCertainlyAdult(birthYear, Year));
        Assert.Equal(!adult, SeoText.Swimmer(Swimmer(birthYear: birthYear), Year).NoIndex);
    }

    [Fact]
    public void Swimmer_MinorPage_KeepsTitleButNoIndex()
    {
        var head = SeoText.Swimmer(Swimmer(birthYear: 2014), Year);
        Assert.True(head.NoIndex);
        Assert.DoesNotContain("2014", head.Title + head.Description);
    }

    [Fact]
    public void Swimmer_Singular_AndNoClub()
    {
        var head = SeoText.Swimmer(Swimmer(club: null, swims: 1, comps: 1) with { ClubNameEn = null }, Year);
        Assert.Contains("נועה כהן: 1 swim at 1 competition.", head.Description);
    }

    [Fact]
    public void Club_MergedOrPseudo_NoIndexAndCanonicalToTarget()
    {
        var merged = SeoText.Club(new SeoClubFacts(5, "הפועל", "Hapoel", false, 9, 30));
        Assert.True(merged.NoIndex);
        Assert.Equal("/clubs/9", merged.CanonicalPath);

        var pseudo = SeoText.Club(new SeoClubFacts(6, "MIX", "MIX", true, null, 0));
        Assert.True(pseudo.NoIndex);

        var live = SeoText.Club(new SeoClubFacts(7, "מכבי חיפה", "Maccabi Haifa", false, null, 120));
        Assert.False(live.NoIndex);
        Assert.Equal("מכבי חיפה — swimming club · SwimHub", live.Title);
        Assert.Contains("120 swimmers", live.Description);
    }

    [Fact]
    public void Competition_TitleWithDate_DescriptionWithCounts()
    {
        var head = SeoText.Competition(new SeoCompetitionFacts(1768, "ליגה אזורית", null, "09/10/2026", "25m", 1530, 412));

        Assert.Equal("ליגה אזורית 09/10/2026 — results · SwimHub", head.Title);
        Assert.Contains("412 swimmers, 1,530 swims", head.Description);
        Assert.Contains("(25m pool)", head.Description);
    }

    [Theory]
    [InlineData("גביע - 23/10/2026", "גביע", "גביע - 23/10/2026")]          // подзаголовок уже в названии
    [InlineData("אליפות קיץ", "יום ב", "אליפות קיץ — יום ב")]
    [InlineData(" אליפות ", null, "אליפות")]
    public void CompetitionName_SubNameNotRepeated(string name, string? subName, string expected)
    {
        Assert.Equal(expected, SeoText.CompetitionName(name, subName));
    }

    [Fact]
    public void Description_IsClippedForSnippets()
    {
        var head = SeoText.Club(new SeoClubFacts(1, new string('א', 300), "", false, null, 1));
        Assert.True(head.Description.Length <= SeoText.MaxDescriptionLength);
        Assert.EndsWith("…", head.Description);
    }

    // ── SeoPages.Match ───────────────────────────────────────────────────────

    [Theory]
    [InlineData("/swimmers/42", SeoPages.Kind.Swimmer, 42)]
    [InlineData("/clubs/7/", SeoPages.Kind.Club, 7)]
    [InlineData("/competitions/1768", SeoPages.Kind.Competition, 1768)]
    [InlineData("/competitions/last", SeoPages.Kind.NoIndexOnly, 0)]
    [InlineData("/competitions/upcoming/555", SeoPages.Kind.NoIndexOnly, 0)]
    [InlineData("/groups/dolphins", SeoPages.Kind.NoIndexOnly, 0)]
    [InlineData("/groups/dolphins/results", SeoPages.Kind.NoIndexOnly, 0)]
    [InlineData("/", SeoPages.Kind.Home, 0)]
    [InlineData("/competitions", SeoPages.Kind.CompetitionsIndex, 0)]
    [InlineData("/competitions/", SeoPages.Kind.CompetitionsIndex, 0)]
    public void Match_KnownPages(string path, SeoPages.Kind kind, int id)
    {
        Assert.Equal(new SeoPages.Target(kind, id), SeoPages.Match(path));
    }

    [Theory]
    [InlineData("/swimmers")]
    [InlineData("/swimmers/abc")]
    [InlineData("/swimmers/0")]
    [InlineData("/help/unknown")]
    [InlineData("/my-media")]
    public void Match_OtherPages_Null(string path)
    {
        Assert.Null(SeoPages.Match(path));
    }

    // ── Статичные страницы и старые .html-адреса (Search Console 03.12.2026) ──

    [Theory]
    [InlineData("/records", "/records")]
    [InlineData("/normatives", "/normatives")]
    [InlineData("/records/", "/records")]
    [InlineData("/season-best", "/season-best")]
    [InlineData("/privacy", "/privacy")]
    [InlineData("/help/groups", "/help/groups")]
    [InlineData("/records/compare", "/records")] // переадресация на /records?tab=h2h — та же страница
    public void Match_StaticPages_CanonicalPathWithoutSlash(string path, string canonical)
    {
        Assert.Equal(new SeoPages.Target(SeoPages.Kind.Static, Path: canonical), SeoPages.Match(path));
    }

    [Theory]
    [InlineData("/results")]
    [InlineData("/results/")]
    public void Results_AnyQuery_CanonicalWithoutQuery_NotInSitemap(string path)
    {
        // Диплинки /results?eventId=…&tab=swims&swimmerId=… — одна страница для поиска.
        var target = SeoPages.Match(path, key => key == "eventId" ? "64" : key == "tab" ? "swims" : null);
        Assert.Equal(SeoPages.Kind.Static, target!.Kind);
        Assert.Equal("/results", target.Path);
        var head = SeoText.StaticHead("/results")!;
        Assert.Equal("/results", head.CanonicalPath);
        Assert.False(head.NoIndex);
        Assert.DoesNotContain("/results", SeoPages.StaticSitemapPaths);
    }

    [Fact]
    public void StaticHead_EverySitemapPage_HasOwnTitleDescriptionAndCanonical()
    {
        var heads = SeoPages.StaticSitemapPaths.Select(p => (Path: p, Head: SeoText.StaticHead(p))).ToList();

        Assert.All(heads, h =>
        {
            Assert.NotNull(h.Head);
            Assert.Equal(h.Path, h.Head!.CanonicalPath);
            Assert.False(h.Head.NoIndex);
            Assert.Contains(SeoText.SiteName, h.Head.Title);
            Assert.InRange(h.Head.Description.Length, 20, SeoText.MaxDescriptionLength);
        });
        Assert.Equal(heads.Count, heads.Select(h => h.Head!.Title).Distinct().Count());
        Assert.Null(SeoText.StaticHead("/my-media"));
    }

    [Fact]
    public async Task BuildPage_Static_HeadNoBodyIndexable()
    {
        var page = await SeoPages.BuildPageAsync(SeoPages.Match("/season-best")!, repo: null!, CancellationToken.None);

        Assert.Equal("/season-best", page.Head!.CanonicalPath);
        Assert.Null(page.Body);
        Assert.False(page.NoIndex);
    }

    // ── Страницы дисциплин рекордов ──────────────────────────────────────────

    private static Func<string, string?> Query(string query) =>
        key => Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(query).TryGetValue(key, out var v) ? v.ToString() : null;

    private static readonly SeoDiscipline Free200 = new("freestyle", "200m", "male", "50m");

    [Theory]
    [InlineData("?stroke=freestyle&distance=200m&gender=male&pool=50m")]
    [InlineData("?stroke=Freestyle&distance=200M&gender=MALE&pool=50M&country=ISR")] // страна только подсвечивает
    [InlineData("?tab=countries&stroke=freestyle&distance=200m&gender=male&pool=50m")]
    public void Match_RecordsWithDiscipline_IsItsOwnPage(string query)
    {
        Assert.Equal(new SeoPages.Target(SeoPages.Kind.RecordsDiscipline, Discipline: Free200),
            SeoPages.Match("/records", Query(query)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?stroke=freestyle&distance=200m&gender=male")]                    // бассейна нет
    [InlineData("?stroke=freestyle&distance=200m&gender=male&pool=33m")]
    [InlineData("?stroke=freestyle&distance=200m&gender=kids&pool=50m")]
    [InlineData("?tab=world&stroke=freestyle&distance=200m&gender=male&pool=50m")]  // другой таб — другая страница
    [InlineData("?tab=h2h&a=ISR")]                                                  // пары нет — не страница пары (с 25.12.2026 пара — своя страница)
    public void Match_RecordsWithoutFullDiscipline_StaysRecords(string query)
    {
        Assert.Equal(new SeoPages.Target(SeoPages.Kind.Static, Path: "/records"), SeoPages.Match("/records", Query(query)));
    }

    [Fact]
    public void Match_QueryOnOtherPages_Ignored()
    {
        var query = Query("?stroke=freestyle&distance=200m&gender=male&pool=50m");
        Assert.Equal(new SeoPages.Target(SeoPages.Kind.Static, Path: "/season-best"), SeoPages.Match("/season-best", query));
        Assert.Equal(new SeoPages.Target(SeoPages.Kind.Swimmer, 5), SeoPages.Match("/swimmers/5", query));
    }

    [Fact]
    public void ParseDiscipline_RelayDistance_InDatabaseForm()
    {
        Assert.Equal(new SeoDiscipline("individual_medley", "4X100m", "mixed", "25m"),
            SeoPages.ParseDiscipline("individual_medley", "4x100M", "mixed", "25m", null));
    }

    private static SeoRecordRanking Ranking() => new("1:42.00", false,
    [
        new(1, "USA", "United States", "1:42.96", "2008-08-12", 960, null, "Michael Phelps"),
        new(2, "GER", null, "1:42.00", "2009-07-28", 0, "implausible", "Paul Biedermann"),
        new(25, "ISR", "Israel", "1:46.50", null, 4500, null, "Denis Loktev", "דניס לוקטב"),
        new(26, "XXX", " ", "1:41.50", "", -500, null),
    ], WorldHolder: "Paul Biedermann");

    [Fact]
    public void RecordsDiscipline_Head_OwnTitleCanonicalAndFactsInDescription()
    {
        var head = SeoText.RecordsDiscipline(Free200, Ranking());

        Assert.Equal("200m freestyle men, 50m pool — national records ranking · SwimHub", head.Title);
        Assert.Equal("/records?stroke=freestyle&distance=200m&gender=male&pool=50m", head.CanonicalPath);
        Assert.Equal("200m freestyle men, 50m pool: national records of 4 countries. " +
                     "World record 1:42.00 (Paul Biedermann). Israel: 1:46.50 (דניס לוקטב), rank 25.", head.Description);

        // Длинные имена не выталкивают место Израиля за 160 знаков: сначала уходит мировой держатель.
        var longNames = Ranking() with
        {
            WorldHolder = "Alexander Maximilian Longname",
            Rows = [new(25, "ISR", "Israel", "1:46.50", null, 4500, null, "Bartholomew Longersurname Jr")],
        };
        var tight = SeoText.RecordsDiscipline(new("individual_medley", "400m", "female", "25m"), longNames).Description;
        Assert.EndsWith("World record 1:42.00. Israel: 1:46.50 (Bartholomew Longersurname Jr), rank 25.", tight);
        Assert.True(tight.Length <= SeoText.MaxDescriptionLength);
        Assert.False(head.NoIndex);
    }

    [Fact]
    public void RecordsDiscipline_NoWorldNoIsrael_ShortDescription_RelayName()
    {
        var d = new SeoDiscipline("individual_medley", "4X100m", "mixed", "25m");
        var head = SeoText.RecordsDiscipline(d, new SeoRecordRanking(null, false, [new(1, "USA", null, "3:30.00", null, null, null)]));

        Assert.StartsWith("4×100m medley relay mixed, 25m pool —", head.Title);
        // Состав эстафеты в описание не идёт — только в таблицу.
        var relay = SeoText.RecordsDiscipline(d, new SeoRecordRanking("3:19.00", false,
            [new(1, "ISR", "Israel", "3:30.00", null, null, null, "Swimmer One, Swimmer Two, Swimmer Three, Swimmer Four")],
            WorldHolder: "A. One, B. Two, C. Three, D. Four of Team"));
        Assert.Equal("4×100m medley relay mixed, 25m pool: national records of 1 country. " +
                     "World record 3:19.00. Israel: 3:30.00, rank 1.", relay.Description);
        Assert.Equal("4×100m medley relay mixed, 25m pool: national records of 1 country.", head.Description);
        Assert.Equal("/records?stroke=individual_medley&distance=4X100m&gender=mixed&pool=25m", head.CanonicalPath);
    }

    [Fact]
    public void RecordsDisciplineBody_RankingTable_WithHolders_LinksToSiblings()
    {
        SeoDiscipline[] all =
        [
            Free200, new("freestyle", "200m", "female", "50m"), new("freestyle", "200m", "male", "25m"),
            new("freestyle", "50m", "male", "50m"), new("butterfly", "100m", "male", "50m"),
            new("butterfly", "100m", "female", "25m"),
        ];
        var ranking = Ranking();

        var body = SeoText.RecordsDisciplineBody(Free200, SeoText.RecordsDiscipline(Free200, ranking), ranking, all);

        var table = Assert.Single(body.Tables!);
        Assert.Equal(["Rank", "Country", "Holder", "Time", "Date", "Behind world record"], table.Headers);
        Assert.Equal(
        [
            "1|United States (USA)|Michael Phelps|1:42.96|2008-08-12|+0.96",
            "2|GER|Paul Biedermann|1:42.00 (under review)|2009-07-28|0.00",
            "25|Israel (ISR)|דניס לוקטב (Denis Loktev)|1:46.50||+4.50",
            "26|XXX||1:41.50||−0.50",
        ], table.Rows.Select(r => string.Join('|', r.Select(c => c.Text))));
        Assert.Equal(
            ["/records?stroke=freestyle&distance=200m&gender=female&pool=50m", "/records?stroke=freestyle&distance=200m&gender=male&pool=25m"],
            body.Sections[0].Links.Select(l => l.Path));
        Assert.Equal("More events: men, 50m pool", body.Sections[1].Title);
        Assert.Equal(["50m freestyle", "100m butterfly"], body.Sections[1].Links.Select(l => l.Text));
    }

    [Theory]
    [InlineData("Denis Loktev", "דניס לוקטב", "דניס לוקטב (Denis Loktev)")]
    [InlineData("אניה גוסטומלסקי", "אניה גוסטומלסקי", "אניה גוסטומלסקי")]          // латинского имени не нашлось
    [InlineData("A One, B Two", "דריה גולובטי, יובל סגל", "דריה גולובטי, יובל סגל")]   // состав эстафеты — без дубля
    [InlineData("Michael Phelps", null, "Michael Phelps")]
    [InlineData(null, "דניס לוקטב", "דניס לוקטב")]
    [InlineData(null, null, "")]
    public void HolderLabel_HebrewFirst_LatinInBrackets(string? latin, string? local, string expected)
    {
        Assert.Equal(expected, SeoText.HolderLabel(new SeoRecordRow(1, "ISR", "Israel", "1:00.00", null, null, null, latin, local)));
    }

    [Fact]
    public void RecordsBody_AllDisciplines_ByPoolAndGender_LongCourseFirst()
    {
        var body = SeoText.RecordsBody(
        [
            new("butterfly", "100m", "female", "25m"), Free200, new("freestyle", "50m", "male", "50m"),
            new("freestyle", "4X100m", "mixed", "50m"),
        ]);

        Assert.Equal(["Men, 50m pool", "Mixed, 50m pool", "Women, 25m pool"], body.Sections.Select(s => s.Title));
        Assert.Equal(["50m freestyle", "200m freestyle"], body.Sections[0].Links.Select(l => l.Text));
        Assert.Equal("4×100m freestyle relay", body.Sections[1].Links[0].Text);
    }

    [Fact]
    public void BuildSitemap_DisciplineAddress_AmpersandEscaped()
    {
        var xml = SeoPages.BuildSitemap([new(SeoText.DisciplinePath(Free200), null)], "https://swimhub.co.il", Today);
        Assert.Contains("<loc>https://swimhub.co.il/records?stroke=freestyle&amp;distance=200m&amp;gender=male&amp;pool=50m</loc>", xml);
    }

    [Fact]
    public void Inject_DisciplineCanonical_AmpersandEncodedInAttribute()
    {
        var html = SeoPages.Inject(Html, SeoText.RecordsDiscipline(Free200, Ranking()), noIndex: false, "https://swimhub.co.il");
        Assert.Contains("<link rel=\"canonical\" href=\"https://swimhub.co.il/records?stroke=freestyle&amp;distance=200m&amp;gender=male&amp;pool=50m\" />", html);
    }

    [Fact]
    public async Task BuildPage_RecordsDiscipline_FromDatabase_UnknownDisciplineIsPlainRecords()
    {
        await using var db = CreateDb(nameof(BuildPage_RecordsDiscipline_FromDatabase_UnknownDisciplineIsPlainRecords));
        Swimm.Domain.Entities.Record Rec(string region, string type, string time) => new()
        {
            RegionType = type, RegionCode = region, Category = "open", AgeKey = "open", Gender = "male",
            PoolType = "50m", Style = "freestyle", Distance = "200m", Time = time, HolderName = "Holder Name",
        };
        db.AddRange(Rec("ISR", "country", "1:46.50"), Rec("USA", "country", "1:42.96"), Rec("WORLD", "world", "1:42.00"),
            new Country { CountryCode = "ISR", CountryName = "Israel" });
        await db.SaveChangesAsync();
        var repo = new SeoRepository(db, new NullCacheService());

        Assert.Equal([Free200], await repo.GetRecordDisciplinesAsync());
        Assert.Contains(await repo.GetSitemapAsync(), e => e.Path == SeoText.DisciplinePath(Free200) && e.LastModified == null);

        var known = await SeoPages.BuildPageAsync(new(SeoPages.Kind.RecordsDiscipline, Discipline: Free200), repo, default);
        Assert.Equal(SeoText.DisciplinePath(Free200), known.Head!.CanonicalPath);
        // Строк рейтинга здесь нет: TimeMs — вычисляемая колонка Postgres, в памяти она пуста.
        // Таблицу с держателями проверяет RecordsDisciplineBody_RankingTable_WithHolders_LinksToSiblings.

        var unknown = await SeoPages.BuildPageAsync(
            new(SeoPages.Kind.RecordsDiscipline, Discipline: new("breaststroke", "800m", "male", "50m")), repo, default);
        Assert.Equal("/records", unknown.Head!.CanonicalPath);
        Assert.Contains(unknown.Body!.Sections, s => s.Links.Any(l => l.Path == SeoText.DisciplinePath(Free200)));

        var plain = await SeoPages.BuildPageAsync(SeoPages.Match("/records")!, repo, default);
        Assert.Equal("/records", plain.Head!.CanonicalPath);
        Assert.NotNull(plain.Body);

        // Пара без общих дисциплин (в памяти TimeMs пуст — сравнивать нечего) — это просто /records.
        var emptyPair = await SeoPages.BuildPageAsync(
            SeoPages.Match("/records", Query("?tab=h2h&a=ISR&b=USA"))!, repo, default);
        Assert.Equal("/records", emptyPair.Head!.CanonicalPath);
        Assert.False(emptyPair.NoIndex);
    }

    // ── Страницы пар стран H2H (25.12.2026) ──────────────────────────────────

    [Theory]
    [InlineData("ISR", "GRE", "ISR", "GRE")]
    [InlineData("gre", " isr ", "ISR", "GRE")]   // Израиль первым, регистр и пробелы не важны
    [InlineData("USA", "AUS", "AUS", "USA")]     // без Израиля — по алфавиту
    [InlineData("AUS", "USA", "AUS", "USA")]
    public void Pair_CanonicalOrder_IsraelFirstElseAlphabetical(string a, string b, string first, string second)
    {
        Assert.Equal(new SeoCountryPair(first, second), SeoText.Pair(a, b));
    }

    [Theory]
    [InlineData("ISR", "ISR")]
    [InlineData("ISR", null)]
    [InlineData("ISR", "GR")]
    [InlineData("ISR", "GR1")]
    [InlineData("ISR", "GREECE")]
    public void Pair_BadCodesOrSameCountry_Null(string? a, string? b) => Assert.Null(SeoText.Pair(a, b));

    [Fact]
    public void Match_RecordsH2hWithTwoCountries_IsPairPage_BothOrdersSamePage()
    {
        var expected = new SeoPages.Target(SeoPages.Kind.RecordsCompare, Pair: new SeoCountryPair("ISR", "GRE"));
        Assert.Equal(expected, SeoPages.Match("/records", Query("?tab=h2h&a=ISR&b=GRE")));
        Assert.Equal(expected, SeoPages.Match("/records", Query("?tab=h2h&a=GRE&b=ISR&pool=50m&gender=male")));
        Assert.Equal(expected, SeoPages.Match("/records/compare", Query("?tab=h2h&a=gre&b=isr")));

        // Одна страна или таб без пары — обычная /records.
        Assert.Equal(SeoPages.Kind.Static, SeoPages.Match("/records", Query("?tab=h2h&a=ISR"))!.Kind);
        Assert.Equal(SeoPages.Kind.Static, SeoPages.Match("/records", Query("?tab=h2h"))!.Kind);
        Assert.Equal(SeoPages.Kind.Static, SeoPages.Match("/records", Query("?a=ISR&b=GRE"))!.Kind);
    }

    [Fact]
    public void IsIndexablePair_IsraelOrTwoWorldRecordNations_WithEnoughCommonEvents()
    {
        var nations = new HashSet<string> { "USA", "AUS" };
        var min = SeoText.MinComparedForIndex;

        Assert.True(SeoText.IsIndexablePair(new("ISR", "GRE"), min, nations));
        Assert.True(SeoText.IsIndexablePair(new("AUS", "USA"), min, nations));
        Assert.False(SeoText.IsIndexablePair(new("ISR", "GRE"), min - 1, nations));  // мало общих дисциплин
        Assert.False(SeoText.IsIndexablePair(new("GRE", "USA"), 90, nations));       // одна из стран не держит мировых
        Assert.False(SeoText.IsIndexablePair(new("FRA", "GRE"), 90, nations));
    }

    private static SeoRecordCompare Compare() => new(new("ISR", "GRE"), "Israel", "Greece", 2, 1, 1, 0,
    [
        new("freestyle", "100m", "male", "50m", new("48.50", "מירון חרותי (Meiron Cheruti)", "2021", null),
            new("48.10", "Apostolos Christou", "2023", null), "b", 400),
        new("freestyle", "50m", "male", "50m", new("21.50", "Meiron Cheruti", "2022", "doubtful"),
            new("21.90", "Kristian Gkolomeev", "2019", null), "a", 400),
        new("butterfly", "200m", "female", "25m", new("2:10.00", null, null, null), null, "no_data", null),
    ]);

    [Fact]
    public void RecordsCompare_Head_OwnTitleCanonical_ScoreInDescription_NoIndexWhenNotSelected()
    {
        var head = SeoText.RecordsCompare(Compare(), indexable: true);

        Assert.Equal("Israel vs Greece — national swimming records head to head · SwimHub", head.Title);
        Assert.Equal("Israel vs Greece: national swimming records compared in 2 events. Israel is faster in 1, Greece in 1.",
            head.Description);
        Assert.Equal("/records?tab=h2h&a=ISR&b=GRE", head.CanonicalPath);
        Assert.False(head.NoIndex);
        Assert.True(SeoText.RecordsCompare(Compare(), indexable: false).NoIndex);

        // Названия страны в справочнике нет — код; ничьи — в описании.
        var codes = SeoText.RecordsCompare(Compare() with { NameA = null, NameB = " ", Ties = 3 }, true);
        Assert.StartsWith("ISR vs GRE —", codes.Title);
        Assert.EndsWith("GRE in 1, 3 tied.", codes.Description);
    }

    [Fact]
    public void RecordsCompareBody_TablePerCut_LongCourseFirst_MissingSideDash_LinksToOtherPairs()
    {
        var compare = Compare();
        var pairs = new List<SeoComparePairRef>
        {
            new(new("ISR", "GRE"), "Israel", "Greece", 70),
            new(new("ISR", "USA"), "Israel", "United States", 85),
            new(new("ISR", "CYP"), "Israel", "Cyprus", 60),
            new(new("AUS", "USA"), "Australia", "United States", 90),
        };
        var body = SeoText.RecordsCompareBody(compare, SeoText.RecordsCompare(compare, true), pairs);

        Assert.Equal("Israel vs Greece — national swimming records head to head", body.Heading);
        Assert.Equal(["Men, 50m pool", "Women, 25m pool"], body.Tables!.Select(t => t.Title));
        var men = body.Tables![0];
        Assert.Equal(["Event", "Israel", "Israel holder", "Israel date", "Greece", "Greece holder", "Greece date", "Faster", "Gap"], men.Headers);
        // Порядок дисциплин — по метрам; помеченная запись видна с пометкой.
        Assert.Equal(["50m freestyle", "21.50 (under review)", "Meiron Cheruti", "2022", "21.90", "Kristian Gkolomeev", "2019", "Israel", "0.40"],
            men.Rows[0].Select(c => c.Text));
        Assert.Equal(SeoText.DisciplinePath(new("freestyle", "50m", "male", "50m")), men.Rows[0][0].Path);
        Assert.Equal("Greece", men.Rows[1][7].Text);
        // Рекорда у Греции нет — прочерк, победителя и разницы нет.
        Assert.Equal(["200m butterfly", "2:10.00", "", "", "—", "", "", "", ""], body.Tables[1].Rows[0].Select(c => c.Text));

        // Другие пары Израиля — по числу общих дисциплин; своя пара и чужие в список не идут.
        var israel = body.Sections.Single(s => s.Title == "Israel vs other countries");
        Assert.Equal(["/records?tab=h2h&a=ISR&b=USA", "/records?tab=h2h&a=ISR&b=CYP"], israel.Links.Select(l => l.Path));
        Assert.Equal("Israel vs United States", israel.Links[0].Text);
        Assert.Equal("85 events", israel.Links[0].Note);

        // /records ведёт к парам первым разделом; без пар раздела нет.
        var records = SeoText.RecordsBody([Free200], pairs);
        Assert.Equal("Head-to-head: national records of two countries", records.Sections[0].Title);
        Assert.Equal("/records?tab=h2h&a=AUS&b=USA", records.Sections[0].Links[0].Path);
        Assert.DoesNotContain(SeoText.RecordsBody([Free200]).Sections, s => s.Title.StartsWith("Head-to-head"));
    }

    [Fact]
    public void Inject_PairPage_NoIndexKeepsBody_SitemapEscapesAmpersand()
    {
        var compare = Compare();
        var head = SeoText.RecordsCompare(compare, indexable: false);
        var html = SeoPages.Inject(Html, head, head.NoIndex, "https://swimhub.co.il",
            SeoText.RecordsCompareBody(compare, head, []));

        Assert.Contains("<meta name=\"robots\" content=\"noindex, follow\" />", html);
        Assert.Contains("href=\"https://swimhub.co.il/records?tab=h2h&amp;a=ISR&amp;b=GRE\"", html);
        Assert.Contains("<h2>Men, 50m pool</h2>", html);
        Assert.Contains("מירון חרותי (Meiron Cheruti)", html);

        var xml = SeoPages.BuildSitemap([new(SeoText.ComparePath(compare.Pair), null)], "https://swimhub.co.il", Today);
        Assert.Contains("<loc>https://swimhub.co.il/records?tab=h2h&amp;a=ISR&amp;b=GRE</loc>", xml);
    }

    [Theory]
    [InlineData("/swimmer.html", true)]
    [InlineData("/results_main.html", true)]
    [InlineData("/HOME.HTML", true)]
    [InlineData("/swimmers/5", false)]
    [InlineData("/", false)]
    [InlineData("/assets/app.js", false)]
    [InlineData("/admin/x.html", false)]
    public void IsLegacyHtmlRequest_OnlyDirectHtmlFiles(string path, bool legacy)
    {
        Assert.Equal(legacy, SeoPages.IsLegacyHtmlRequest(path));
    }

    // ── SeoPages.Inject ──────────────────────────────────────────────────────

    private const string Html =
        "<!doctype html><html><head><meta charset=\"utf-8\" />\n" +
        "<meta name=\"robots\" content=\"noindex, nofollow\" />\n<title>Swimmer</title>\n</head><body><div id=\"root\"></div></body></html>";

    [Fact]
    public void Inject_ReplacesTitle_AddsMeta_DropsStaticRobots()
    {
        var head = new SeoHead("A — swimming results · SwimHub", "desc", "/swimmers/1", false);
        var html = SeoPages.Inject(Html, head, noIndex: false, "https://swimhub.co.il/");

        Assert.Contains("<title>A — swimming results · SwimHub</title>", html);
        Assert.DoesNotContain("<title>Swimmer</title>", html);
        Assert.Contains("<link rel=\"canonical\" href=\"https://swimhub.co.il/swimmers/1\" />", html);
        Assert.Contains("<meta name=\"description\" content=\"desc\" />", html);
        Assert.Contains("og:title", html);
        Assert.DoesNotContain("name=\"robots\"", html);
        Assert.True(html.IndexOf("canonical", StringComparison.Ordinal) < html.IndexOf("</head>", StringComparison.Ordinal));
    }

    [Fact]
    public void Inject_EncodesDataFromProtocols()
    {
        var head = new SeoHead("<script>alert(1)</script>", "\"><img src=x>", "/swimmers/1", false);
        var html = SeoPages.Inject(Html, head, noIndex: false, "https://swimhub.co.il");

        Assert.DoesNotContain("<script>alert", html);
        Assert.DoesNotContain("\"><img", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public void Inject_DollarInName_IsNotRegexSubstitution()
    {
        var head = new SeoHead("Club $1 $0", "d", "/clubs/1", false);
        var html = SeoPages.Inject(Html, head, noIndex: false, "https://swimhub.co.il");
        Assert.Contains("<title>Club $1 $0</title>", html);
    }

    [Fact]
    public void Inject_NoIndexOnly_KeepsTitle_AddsRobots()
    {
        var html = SeoPages.Inject(Html, head: null, noIndex: true, "https://swimhub.co.il");

        Assert.Contains("<title>Swimmer</title>", html);
        Assert.Contains("<meta name=\"robots\" content=\"noindex, follow\" />", html);
        Assert.DoesNotContain("canonical", html);
    }

    // ── schema.org и строка фактов (ИИ-поиск, 25.12.2026) ────────────────────

    [Fact]
    public void Inject_Schema_JsonLdInHead_AbsoluteUrls_HebrewReadable_NoBirthYear()
    {
        var s = Swimmer();
        var head = SeoText.Swimmer(s, Year);
        var schema = SeoText.SwimmerSchema(s, head, new SeoClubRef(3, "מכבי חיפה", "Maccabi Haifa"));
        var html = SeoPages.Inject(Html, head, noIndex: false, "https://swimhub.co.il/", schema: schema);

        var at = html.IndexOf("<script type=\"application/ld+json\">", StringComparison.Ordinal);
        Assert.InRange(at, 0, html.IndexOf("</head>", StringComparison.Ordinal));
        var json = html[(html.IndexOf('>', at) + 1)..html.IndexOf("</script>", at, StringComparison.Ordinal)];
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("Person", root.GetProperty("@type").GetString());
        Assert.Equal("נועה כהן", root.GetProperty("name").GetString());
        Assert.Equal("Noa Cohen", root.GetProperty("alternateName").GetString());
        Assert.Equal("https://swimhub.co.il/swimmers/7", root.GetProperty("url").GetString());
        Assert.Equal("https://swimhub.co.il/clubs/3", root.GetProperty("memberOf").GetProperty("url").GetString());
        Assert.Contains("נועה כהן", json);       // иврит не превращён в \uXXXX
        Assert.DoesNotContain("1990", json);     // года рождения в разметке нет
    }

    [Fact]
    public void Inject_Schema_NameCannotCloseScript_AndNoIndexPageHasNone()
    {
        var facts = new SeoClubFacts(1, "</script><script>alert(1)</script>", "", false, null, 0);
        var head = SeoText.Club(facts);
        var schema = SeoText.ClubSchema(facts, head);

        var html = SeoPages.Inject(Html, head, noIndex: false, "https://swimhub.co.il", schema: schema);
        Assert.DoesNotContain("<script>alert", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "</script>"));

        Assert.DoesNotContain("ld+json", SeoPages.Inject(Html, head, noIndex: true, "https://swimhub.co.il", schema: schema));
    }

    [Fact]
    public void CompetitionSchema_SportsEvent_IsoDate_DayInName()
    {
        var facts = new SeoCompetitionFacts(5, "אליפות ישראל", null, "23/10/2026", "50m", 100, 40, Day: 2, Days: 3);
        var schema = SeoText.CompetitionSchema(facts, SeoText.Competition(facts));

        Assert.Equal("SportsEvent", schema["@type"]);
        Assert.Equal("אליפות ישראל, day 2 of 3", schema["name"]);
        Assert.Equal("2026-10-23", schema["startDate"]);
        Assert.Equal("/competitions/5", schema["url"]);
        Assert.False(SeoText.CompetitionSchema(facts with { Date = "soon" }, SeoText.Competition(facts)).ContainsKey("startDate"));
    }

    [Fact]
    public void Summary_FactsInOneLine_RenderedAsSecondParagraph()
    {
        var comps = new List<SeoCompetitionRef> { new(1, "Old", null, "01/02/2024"), new(2, "New", null, "05/03/2026") };
        Assert.Equal("Results at 2 competitions. Latest competition: New, 05/03/2026.",
            SeoText.ClubSummary(new SeoClubLinks([], comps)));

        var swims = new List<SeoSwim>
        {
            new("freestyle", "100", "25m", 60000, new DateOnly(2024, 2, 1), comps[0]),
            new("freestyle", "100", "50m", 61000, new DateOnly(2026, 3, 5), comps[1]),
        };
        Assert.Equal("Personal bests in 1 event. Results on record: 2024–2026. Latest competition: New, 05/03/2026.",
            SeoText.SwimmerSummary(new SeoSwimmerLinks(null, comps), swims));

        var links = new SeoCompetitionLinks([new(1, "א", "A"), new(2, "ב", "B")], []);
        var standings = SeoText.ClubStandings(new SeoStandings(
            [new(1, "א", 120, 1, 0, 0, 5), new(2, "ב", 80, 0, 1, 0, 4)], false, true), new HashSet<int> { 1, 2 });
        Assert.Equal("2 clubs. Top clubs by points: א (120), ב (80).", SeoText.CompetitionSummary(links, null, standings));
        Assert.Null(SeoText.CompetitionSummary(new SeoCompetitionLinks([], []), null, null));

        var html = SeoPages.RenderBody(new SeoBody("H", "Lead", [], Summary: "Facts <b>"));
        Assert.Contains("<p dir=\"auto\">Lead</p>\n<p dir=\"auto\">Facts &lt;b&gt;</p>", html);
    }

    [Theory]
    [InlineData("Mozilla/5.0 AppleWebKit/537.36 (KHTML, like Gecko); compatible; ChatGPT-User/1.0; +https://openai.com/bot")]
    [InlineData("Mozilla/5.0 (compatible; OAI-SearchBot/1.0; +https://openai.com/searchbot)")]
    [InlineData("Mozilla/5.0 (compatible; Claude-User/1.0; +Claude-User@anthropic.com)")]
    [InlineData("Mozilla/5.0 (compatible; Perplexity-User/1.0; +https://perplexity.ai/perplexity-user)")]
    public void StripsBody_AiAgents_AreBots_KeepSeoBody(string userAgent)
    {
        Assert.False(SeoPages.StripsBody(stageStrips: true, userAgent, keepForBots: true));
    }

    [Theory]
    [InlineData("www.swimhub.co.il", "/swimmers/5", "/swimmers/5?tab=h2h", "https://swimhub.co.il/swimmers/5?tab=h2h")]
    [InlineData("WWW.SwimHub.co.il", "/", "/", "https://swimhub.co.il/")]
    [InlineData("swimhub.azurewebsites.net", "/clubs/7", "/clubs/7?x=1", "https://swimhub.co.il/clubs/7?x=1")]
    [InlineData("swimhub.azurewebsites.net", "/auth/login/google", "/auth/login/google", "https://swimhub.co.il/auth/login/google")]
    [InlineData("swimhub.co.il", "/", "/", null)]
    [InlineData("localhost", "/", "/", null)]
    // Служебные пути — на любом хосте без перенаправления: их ждут health check и проверка деплоя.
    [InlineData("swimhub.azurewebsites.net", "/healthz", "/healthz", null)]
    [InlineData("swimhub.azurewebsites.net", "/readyz", "/readyz", null)]
    [InlineData("swimhub.azurewebsites.net", "/version", "/version", null)]
    [InlineData("www.swimhub.co.il", "/healthz", "/healthz", null)]
    public void CanonicalRedirect_WwwAndAzureDefaultHost_ExceptServicePaths(
        string host, string path, string pathAndQuery, string? expected)
    {
        Assert.Equal(expected, SeoPages.CanonicalRedirect(host, path, pathAndQuery, "https://swimhub.co.il"));
    }

    private static readonly DateOnly Today = new(2026, 11, 1);

    [Fact]
    public void BuildSitemap_AbsoluteUrlsOnCanonicalHost_WithLastmod()
    {
        var xml = SeoPages.BuildSitemap(
            [new("/", null), new("/swimmers/5", new DateOnly(2026, 10, 9))], "https://swimhub.co.il/", Today);

        Assert.Contains("<url><loc>https://swimhub.co.il/</loc></url>", xml);
        Assert.Contains("<loc>https://swimhub.co.il/swimmers/5</loc><lastmod>2026-10-09</lastmod>", xml);
        Assert.StartsWith("<?xml", xml);
    }

    [Fact]
    public void BuildSitemap_FutureDate_NoLastmod()
    {
        var xml = SeoPages.BuildSitemap([new("/competitions/9", Today.AddDays(1))], "https://swimhub.co.il", Today);
        Assert.DoesNotContain("<lastmod>", xml);
    }

    [Fact]
    public void SitemapEntries_HomeAndCompetitionsGetLatestDate_OtherStaticNone()
    {
        var entries = SeoPages.SitemapEntries(
        [
            new("/competitions/1", new DateOnly(2026, 9, 1)),
            new("/clubs/2", new DateOnly(2026, 10, 9)),
            new("/swimmers/3", null),
        ]).ToList();

        Assert.Equal(new DateOnly(2026, 10, 9), entries.Single(e => e.Path == "/").LastModified);
        Assert.Equal(new DateOnly(2026, 10, 9), entries.Single(e => e.Path == "/competitions").LastModified);
        Assert.Null(entries.Single(e => e.Path == "/about").LastModified);
        Assert.Contains(entries, e => e.Path == "/swimmers/3");
    }

    // ── Тело страницы в голом HTML (Search Console 01.11.2026) ──────────────

    private static SeoCompetitionRef Comp(int id, string date, string name = "ליגה") => new(id, name, null, date);
    private static SeoSwimmerRef SwimmerRef(int id, string he, string en = "En") => new(id, he, "", en, "");

    [Fact]
    public void CompetitionsBody_NewestFirstByDate_NotByDateString()
    {
        // Строкой «09/10/2026» < «30/09/2026», датой — наоборот.
        var body = SeoText.CompetitionsBody([Comp(1, "30/09/2026"), Comp(2, "09/10/2026"), Comp(3, "01/01/2025")]);

        Assert.Equal(["/competitions/2", "/competitions/1", "/competitions/3"],
            body.Sections.Single().Links.Select(l => l.Path));
        Assert.Equal("09/10/2026", body.Sections.Single().Links[0].Note);
    }

    [Fact]
    public void HomeBody_OnlyLatestCompetitions()
    {
        var comps = Enumerable.Range(1, 30).Select(i => Comp(i, $"{i:00}/10/2026")).ToList();
        var links = SeoText.HomeBody(comps).Sections.Single().Links;

        Assert.Equal(SeoText.HomeLatestCompetitions, links.Count);
        Assert.Equal("/competitions/30", links[0].Path);
    }

    [Fact]
    public void ClubBody_SwimmersByName_CappedWithMoreCount_EnglishFallback()
    {
        var swimmers = Enumerable.Range(1, SeoText.MaxSwimmerLinks + 5).Select(i => SwimmerRef(i, $"שם {i:0000}")).ToList();
        swimmers.Add(SwimmerRef(9999, " ", "Noa Cohen"));
        var facts = new SeoClubFacts(7, "מכבי חיפה", "Maccabi Haifa", false, null, 400);

        var body = SeoText.ClubBody(facts, SeoText.Club(facts), new SeoClubLinks(swimmers, []));
        var section = body.Sections.Single(s => s.Title == "Swimmers");

        Assert.Equal("מכבי חיפה", body.Heading);
        Assert.Equal(SeoText.MaxSwimmerLinks, section.Links.Count);
        Assert.Equal(6, section.More);
        Assert.Equal("Noa Cohen", section.Links[0].Text); // латиница раньше иврита при Ordinal
    }

    private static readonly SeoBody SampleBody = new("נועה <כהן>", "lead",
    [
        new SeoSection("Competitions", [new SeoLink("/competitions/5", "A & B", "09/10/2026")], More: 1234),
        new SeoSection("Empty", []),
    ]);

    [Fact]
    public void RenderBody_LinksEncodedMoreCountNav_EmptySectionsSkipped()
    {
        var html = SeoPages.RenderBody(SampleBody);

        Assert.Contains("<h1 dir=\"auto\">נועה &lt;כהן&gt;</h1>", html);
        Assert.Contains("<li><a href=\"/competitions/5\" dir=\"auto\">A &amp; B</a> · 09/10/2026</li>", html);
        Assert.Contains("and 1,234 more", html);
        Assert.Contains("<a href=\"/competitions\">Competitions</a>", html);
        Assert.DoesNotContain("<h2>Empty</h2>", html);
        Assert.StartsWith("\n<div class=\"seo-static\">", html);
    }

    [Fact]
    public void Inject_Body_GoesIntoEmptyRoot_StyleHidesItWhileScriptRuns()
    {
        var html = SeoPages.Inject(Html, head: null, noIndex: false, "https://swimhub.co.il", SampleBody);

        Assert.Contains("<div id=\"root\">\n<div class=\"seo-static\">", html);
        Assert.Contains(SeoPages.BodyStyle, html);
        Assert.True(html.IndexOf(SeoPages.BodyStyle, StringComparison.Ordinal) < html.IndexOf("</head>", StringComparison.Ordinal));
        Assert.Contains("<title>Swimmer</title>", html);
    }

    [Fact]
    public void Inject_NoEmptyRoot_NoBodyNoStyle()
    {
        var html = SeoPages.Inject(Html.Replace("<div id=\"root\"></div>", "<main></main>"),
            head: null, noIndex: false, "https://swimhub.co.il", SampleBody);

        Assert.DoesNotContain("seo-static", html);
    }

    // ── SeoRepository: состав sitemap и факты пловца ─────────────────────────

    private static SwimmReadDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmReadDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private sealed class NullCacheService : ICacheService
    {
        public Task<T?> GetAsync<T>(string key) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan ttl) => Task.CompletedTask;
        public Task RemoveAsync(string key) => Task.CompletedTask;
        public Task InvalidateAllAsync() => Task.CompletedTask;
    }

    private static ResultRecord Result(int compId, int swimmerId, int styleId) => new()
    {
        CompetitionId = compId, SwimmerId = swimmerId, StyleId = styleId,
        Distance = "100", Gender = "male", CompetitionDate = new DateTime(2026, 10, 9),
        TimeOriginal = "1:00.00", TimeMillisecond = 60000,
        AgeGroup = "Open", EventStyleAge = "100 freestyle Open"
    };

    private static Swimmer NewSwimmer(string last, bool hidden = false, int? privateGroup = null, int birthYear = 1990) => new()
    {
        FirstName = "שם", LastName = last, FirstNameEn = "Name", LastNameEn = last,
        BirthYear = birthYear, HideFromSearch = hidden, PrivateHubGroupId = privateGroup
    };

    [Fact]
    public async Task Sitemap_ExcludesHiddenPrivateNoResultsMinorsPseudoAndMerged()
    {
        await using var db = CreateDb(nameof(Sitemap_ExcludesHiddenPrivateNoResultsMinorsPseudoAndMerged));
        var style = new Style { Name = "freestyle" };
        var live = new Club { Name = "מכבי", NameEn = "Maccabi" };
        var pseudo = new Club { Name = "MIX", NameEn = "MIX", IsPseudo = true };
        var comp = new Competition { Name = "ליגה", Date = "09/10/2026", PoolType = "25m" };
        var open = NewSwimmer("open");
        var hidden = NewSwimmer("hidden", hidden: true);
        var groupOnly = NewSwimmer("group", privateGroup: 1);
        var noResults = NewSwimmer("none");
        var minor = NewSwimmer("minor", birthYear: DateTime.UtcNow.Year - 12);
        var unknownYear = NewSwimmer("unknown", birthYear: 0);
        db.AddRange(style, live, pseudo, comp, open, hidden, groupOnly, noResults, minor, unknownYear);
        await db.SaveChangesAsync();
        var merged = new Club { Name = "ישן", NameEn = "Old", MergedIntoId = live.Id };
        db.Add(merged);
        db.Results.AddRange(Result(comp.Id, open.Id, style.Id), Result(comp.Id, hidden.Id, style.Id),
            Result(comp.Id, groupOnly.Id, style.Id), Result(comp.Id, minor.Id, style.Id),
            Result(comp.Id, unknownYear.Id, style.Id));
        await db.SaveChangesAsync();

        var entries = await new SeoRepository(db, new NullCacheService()).GetSitemapAsync();
        var paths = entries.Select(e => e.Path).ToList();

        Assert.Equal(new DateOnly(2026, 10, 9), entries.Single(e => e.Path == $"/swimmers/{open.Id}").LastModified);
        Assert.Equal(new DateOnly(2026, 10, 9), entries.Single(e => e.Path == $"/competitions/{comp.Id}").LastModified);
        Assert.Contains($"/competitions/{comp.Id}", paths);
        Assert.Contains($"/clubs/{live.Id}", paths);
        Assert.DoesNotContain($"/clubs/{pseudo.Id}", paths);
        Assert.DoesNotContain($"/clubs/{merged.Id}", paths);
        Assert.Contains($"/swimmers/{open.Id}", paths);
        Assert.DoesNotContain($"/swimmers/{hidden.Id}", paths);
        Assert.DoesNotContain($"/swimmers/{groupOnly.Id}", paths);
        Assert.DoesNotContain($"/swimmers/{noResults.Id}", paths);
        Assert.DoesNotContain($"/swimmers/{minor.Id}", paths);
        Assert.DoesNotContain($"/swimmers/{unknownYear.Id}", paths);
    }

    /// <summary>
    /// Многодневка — ОДНИМ адресом (первый день по дате), lastmod — по всему событию. Адрес
    /// любого дня открывает на витрине всё событие; раньше sitemap отдавал каждый день, и из
    /// поиска приходили на день 1 чемпионата 6594 — 43 строки из 3968 (08.11.2026).
    /// </summary>
    [Fact]
    public async Task Sitemap_MultiDayEvent_OneEntry_FirstDay_LastmodOfWholeEvent()
    {
        await using var db = CreateDb(nameof(Sitemap_MultiDayEvent_OneEntry_FirstDay_LastmodOfWholeEvent));
        var style = new Style { Name = "freestyle" };
        var ev = new CompetitionEvent { Name = "אליפות" };
        var single = new Competition { Name = "ליגה", Date = "01/10/2026", PoolType = "25m" };
        db.AddRange(style, ev, single);
        await db.SaveChangesAsync();
        // Id дня 2 меньше, чем у дня 1 (день доимпортирован раньше) — первым всё равно день по дате.
        var day2 = new Competition { Name = "אליפות", Date = "25/12/2024", PoolType = "25m", EventId = ev.Id, DayNumber = 2 };
        var day1 = new Competition { Name = "אליפות", Date = "24/12/2024", PoolType = "25m", EventId = ev.Id, DayNumber = 1 };
        var s = NewSwimmer("x");
        db.AddRange(day2, day1, s);
        await db.SaveChangesAsync();
        var late = Result(day2.Id, s.Id, style.Id);
        late.CompetitionDate = new DateTime(2024, 12, 25);
        var early = Result(day1.Id, s.Id, style.Id);
        early.CompetitionDate = new DateTime(2024, 12, 24);
        db.Results.AddRange(late, early, Result(single.Id, s.Id, style.Id));
        await db.SaveChangesAsync();

        // Номер дня в голове страницы: по порядку дней события, у однодневного его нет.
        var facts = new SeoRepository(db, new NullCacheService());
        Assert.Equal((1, 2), ((await facts.GetCompetitionAsync(day1.Id))!.Day, (await facts.GetCompetitionAsync(day1.Id))!.Days));
        Assert.Equal(2, (await facts.GetCompetitionAsync(day2.Id))!.Day);
        Assert.Null((await facts.GetCompetitionAsync(single.Id))!.Day);

        var entries = await new SeoRepository(db, new NullCacheService()).GetSitemapAsync();
        var comps = entries.Where(e => e.Path.StartsWith("/competitions/")).ToList();

        Assert.Equal(2, comps.Count);
        Assert.Contains(comps, e => e.Path == $"/competitions/{single.Id}");
        var evEntry = Assert.Single(comps, e => e.Path == $"/competitions/{day1.Id}");
        Assert.Equal(new DateOnly(2024, 12, 25), evEntry.LastModified);
    }

    // ── IndexNow: адреса изменённых страниц после импорта (25.12.2026) ───────

    /// <summary>
    /// Импортирован день 2 многодневки: отправляется адрес ПЕРВОГО дня (как в sitemap), живой клуб
    /// и взрослый пловец этого дня. Ребёнок, псевдоклуб и чужое соревнование — нет.
    /// </summary>
    private static async Task<(SwimmReadDbContext Db, int Day1, int Day2, int Other, int Club, int Adult, int Minor, int Pseudo)>
        IndexNowDbAsync(string name)
    {
        var db = CreateDb(name);
        var style = new Style { Name = "freestyle" };
        var ev = new CompetitionEvent { Name = "אליפות" };
        var live = new Club { Name = "מכבי", NameEn = "Maccabi" };
        var pseudo = new Club { Name = "MIX", NameEn = "MIX", IsPseudo = true };
        var adult = NewSwimmer("adult");
        var minor = NewSwimmer("minor", birthYear: DateTime.UtcNow.Year - 12);
        var elsewhere = NewSwimmer("elsewhere");
        var other = new Competition { Name = "ליגה", Date = "01/10/2026", PoolType = "25m" };
        db.AddRange(style, ev, live, pseudo, adult, minor, elsewhere, other);
        await db.SaveChangesAsync();
        var day2 = new Competition { Name = "אליפות", Date = "25/12/2024", PoolType = "25m", EventId = ev.Id, DayNumber = 2 };
        var day1 = new Competition { Name = "אליפות", Date = "24/12/2024", PoolType = "25m", EventId = ev.Id, DayNumber = 1 };
        db.AddRange(day2, day1);
        await db.SaveChangesAsync();
        ResultRecord In(int comp, Swimmer s, Club c) { var r = Result(comp, s.Id, style.Id); r.ClubId = c.Id; return r; }
        db.Results.AddRange(In(day2.Id, adult, live), In(day2.Id, minor, pseudo), In(other.Id, elsewhere, live));
        await db.SaveChangesAsync();
        return (db, day1.Id, day2.Id, other.Id, live.Id, adult.Id, minor.Id, pseudo.Id);
    }

    [Fact]
    public async Task IndexNowPaths_FirstDayOfEvent_LiveClubs_AdultSwimmers_Only()
    {
        var x = await IndexNowDbAsync(nameof(IndexNowPaths_FirstDayOfEvent_LiveClubs_AdultSwimmers_Only));
        await using var db = x.Db;
        var repo = new SeoRepository(db, new NullCacheService());

        var paths = await repo.GetCompetitionPagePathsAsync([x.Day2]);

        Assert.Equal(["/", "/competitions", $"/competitions/{x.Day1}", $"/clubs/{x.Club}", $"/swimmers/{x.Adult}"], paths);
        Assert.Empty(await repo.GetCompetitionPagePathsAsync([987654]));
    }

    private sealed class IndexNowHandler(System.Net.HttpStatusCode status) : HttpMessageHandler
    {
        public string? Url; public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Url = request.RequestUri!.ToString();
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status);
        }
    }

    private sealed class IndexNowClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static Swimm.Infrastructure.Services.IndexNowNotifier Notifier(SwimmReadDbContext db, HttpMessageHandler handler,
        bool enabled = true, string key = "abcdef0123456789") =>
        new(new IndexNowClientFactory(handler),
            new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [IndexNowRules.EnabledKey] = enabled ? "true" : "false", [IndexNowRules.KeyKey] = key,
            }).Build(),
            new SeoRepository(db, new NullCacheService()),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Swimm.Infrastructure.Services.IndexNowNotifier>.Instance);

    [Fact]
    public async Task IndexNow_Enabled_PostsAbsoluteUrlsWithKeyLocation()
    {
        var x = await IndexNowDbAsync(nameof(IndexNow_Enabled_PostsAbsoluteUrlsWithKeyLocation));
        await using var db = x.Db;
        var handler = new IndexNowHandler(System.Net.HttpStatusCode.Accepted);

        var line = await Notifier(db, handler).NotifyCompetitionsAsync([x.Day2]);

        Assert.Equal("IndexNow: поисковикам отправлено адресов — 5", line);
        Assert.Equal(IndexNowRules.Endpoint, handler.Url);
        using var doc = System.Text.Json.JsonDocument.Parse(handler.Body!);
        var root = doc.RootElement;
        Assert.Equal("swimhub.co.il", root.GetProperty("host").GetString());
        Assert.Equal("abcdef0123456789", root.GetProperty("key").GetString());
        Assert.Equal("https://swimhub.co.il/abcdef0123456789.txt", root.GetProperty("keyLocation").GetString());
        var urls = root.GetProperty("urlList").EnumerateArray().Select(u => u.GetString()).ToList();
        Assert.Contains($"https://swimhub.co.il/competitions/{x.Day1}", urls);
        Assert.Contains("https://swimhub.co.il/", urls);
        Assert.DoesNotContain($"https://swimhub.co.il/swimmers/{x.Minor}", urls);
    }

    [Fact]
    public async Task IndexNow_DisabledOrBadKey_SendsNothing_RefusalAndFailureDoNotThrow()
    {
        var x = await IndexNowDbAsync(nameof(IndexNow_DisabledOrBadKey_SendsNothing_RefusalAndFailureDoNotThrow));
        await using var db = x.Db;

        var silent = new IndexNowHandler(System.Net.HttpStatusCode.OK);
        Assert.Null(await Notifier(db, silent, enabled: false).NotifyCompetitionsAsync([x.Day2]));
        Assert.Null(await Notifier(db, silent, key: "short").NotifyCompetitionsAsync([x.Day2]));
        Assert.Null(await Notifier(db, silent).NotifyCompetitionsAsync([]));
        Assert.Null(silent.Url);

        var refused = await Notifier(db, new IndexNowHandler(System.Net.HttpStatusCode.Forbidden)).NotifyCompetitionsAsync([x.Day2]);
        Assert.Contains("HTTP 403", refused);

        var failed = await Notifier(db, new ThrowingHandler()).NotifyCompetitionsAsync([x.Day2]);
        Assert.Contains("не удалась", failed);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("сеть недоступна");
    }

    /// <summary>
    /// Что на сайте можно делать (видео к заплыву, группы) — в голом HTML главной и /about и в
    /// разметке главной: ИИ-агенту больше неоткуда об этом узнать.
    /// </summary>
    [Fact]
    public async Task Features_InHomeAndAboutBody_AndSiteSchema()
    {
        Assert.Contains("YouTube or Google Photos link", SeoText.Features);
        Assert.Contains("training schedule", SeoText.Features);
        Assert.Equal(SeoText.Features, SeoText.HomeBody([]).Summary);
        Assert.Contains(SeoText.Features, (string)SeoText.SiteSchema()["description"]);

        var about = await SeoPages.BuildPageAsync(SeoPages.Match("/about")!, repo: null!, CancellationToken.None);
        Assert.False(about.NoIndex);
        Assert.Equal("/about", about.Head!.CanonicalPath);
        Assert.StartsWith("SwimHub is a website with swimming competition results in Israel", about.Body!.Lead);
        Assert.Contains(SeoPages.Encode(SeoText.Features), SeoPages.RenderBody(about.Body));
    }

    [Theory]
    [InlineData("106b631fdbaa0fe42e21bdb949d29ac7", true)]
    [InlineData("short", false)]
    [InlineData("has/slash-in-key", false)]
    [InlineData(null, false)]
    public void IndexNowKey_ProtocolShape(string? key, bool valid) => Assert.Equal(valid, IndexNowRules.IsValidKey(key));

    [Fact]
    public void CompetitionDays_OrderByDateThenDayNumberThenId_UnparsableLast()
    {
        var ids = CompetitionDays.OrderedIds([
            new(10, 3, "26/12/2024"),
            new(5, null, ""),
            new(30, 1, "24/12/2024"),
            new(20, 2, "24/12/2024"),
            new(1, 2, "25/12/2024"),
        ]);

        Assert.Equal([30, 20, 1, 10, 5], ids);
    }

    [Fact]
    public async Task SwimmerFacts_PrivateGroupSwimmer_IsNull_NameNeverReachesHtml()
    {
        await using var db = CreateDb(nameof(SwimmerFacts_PrivateGroupSwimmer_IsNull_NameNeverReachesHtml));
        var groupOnly = NewSwimmer("group", privateGroup: 1);
        db.Add(groupOnly);
        await db.SaveChangesAsync();

        Assert.Null(await new SeoRepository(db, new NullCacheService()).GetSwimmerAsync(groupOnly.Id));
    }

    [Fact]
    public async Task SwimmerFacts_CountsSwimsAndCompetitions()
    {
        await using var db = CreateDb(nameof(SwimmerFacts_CountsSwimsAndCompetitions));
        var style = new Style { Name = "freestyle" };
        var c1 = new Competition { Name = "A", Date = "01/10/2026", PoolType = "25m" };
        var c2 = new Competition { Name = "B", Date = "09/10/2026", PoolType = "25m" };
        var s = NewSwimmer("x");
        db.AddRange(style, c1, c2, s);
        await db.SaveChangesAsync();
        db.Results.AddRange(Result(c1.Id, s.Id, style.Id), Result(c1.Id, s.Id, style.Id), Result(c2.Id, s.Id, style.Id));
        await db.SaveChangesAsync();

        var facts = await new SeoRepository(db, new NullCacheService()).GetSwimmerAsync(s.Id);

        Assert.NotNull(facts);
        Assert.Equal(3, facts!.Swims);
        Assert.Equal(2, facts.Competitions);
    }

    /// <summary>
    /// Ссылки тела: те же пловцы, что в sitemap (дети, скрытые, пловцы групп в HTML не попадают),
    /// клубы — только живые.
    /// </summary>
    [Fact]
    public async Task Links_OnlyIndexableSwimmersAndLiveClubs()
    {
        await using var db = CreateDb(nameof(Links_OnlyIndexableSwimmersAndLiveClubs));
        var style = new Style { Name = "freestyle" };
        var live = new Club { Name = "מכבי", NameEn = "Maccabi" };
        var pseudo = new Club { Name = "MIX", NameEn = "MIX", IsPseudo = true };
        var comp = new Competition { Name = "ליגה", Date = "09/10/2026", PoolType = "25m" };
        var other = new Competition { Name = "אחר", Date = "01/10/2026", PoolType = "25m" };
        db.AddRange(style, live, pseudo, comp, other);
        await db.SaveChangesAsync();
        var adult = NewSwimmer("adult");
        var minor = NewSwimmer("minor", birthYear: DateTime.UtcNow.Year - 12);
        var hidden = NewSwimmer("hidden", hidden: true);
        var groupOnly = NewSwimmer("group", privateGroup: 1);
        foreach (var s in new[] { adult, minor, hidden, groupOnly }) s.ClubId = live.Id;
        db.AddRange(adult, minor, hidden, groupOnly);
        await db.SaveChangesAsync();
        ResultRecord R(Competition c, Swimmer s, Club club) { var r = Result(c.Id, s.Id, style.Id); r.ClubId = club.Id; return r; }
        db.Results.AddRange(R(comp, adult, live), R(comp, minor, live), R(comp, hidden, live),
            R(comp, groupOnly, live), R(comp, adult, pseudo), R(other, adult, live));
        await db.SaveChangesAsync();
        var repo = new SeoRepository(db, new NullCacheService());

        var compLinks = await repo.GetCompetitionLinksAsync(comp.Id);
        Assert.Equal([adult.Id], compLinks.Swimmers.Select(s => s.Id));
        Assert.Equal([live.Id], compLinks.Clubs.Select(c => c.Id));

        var clubLinks = await repo.GetClubLinksAsync(live.Id);
        Assert.Equal([adult.Id], clubLinks.Swimmers.Select(s => s.Id));
        Assert.Equal(new[] { comp.Id, other.Id }.Order(), clubLinks.Competitions.Select(c => c.Id).Order());

        var swimmerLinks = await repo.GetSwimmerLinksAsync(adult.Id);
        Assert.Equal(live.Id, swimmerLinks.Club?.Id);
        Assert.Equal(2, swimmerLinks.Competitions.Count);
    }

    // ── Содержимое страницы: личные рекорды и программа (Search Console 03.12.2026) ──

    private static SeoSwim Swim(string style, string distance, string pool, int ms, int day, int compId = 1) =>
        new(style, distance, pool, ms, new DateOnly(2026, 10, day), new SeoCompetitionRef(compId, $"ליגה {compId}", null, ""));

    [Fact]
    public void PersonalBests_BestPerEventAndPool_EarlierWinsTie_OrderedLikeProgramme()
    {
        var table = SeoText.PersonalBests(
        [
            Swim("butterfly", "50", "25m", 30000, 1),
            Swim("freestyle", "100", "25m", 61000, 1),
            Swim("freestyle", "100", "25m", 60000, 5, compId: 2),
            Swim("freestyle", "100", "25m", 60000, 3, compId: 3), // то же время раньше — рекорд этот
            Swim("freestyle", "100", "50m", 62340, 2),            // длинная вода — свой рекорд
            Swim("freestyle", "50", "25m", 27500, 2),
            Swim("individual_medley", "200", "25m", 150120, 2),
        ])!;

        Assert.Equal(["Event", "Pool", "Time", "Date", "Competition"], table.Headers);
        Assert.Equal(
            ["50m freestyle|25m", "100m freestyle|25m", "100m freestyle|50m", "50m butterfly|25m", "200m individual medley|25m"],
            table.Rows.Select(r => $"{r[0].Text}|{r[1].Text}"));
        var free100 = table.Rows[1];
        Assert.Equal("1:00.00", free100[2].Text);
        Assert.Equal("03/10/2026", free100[3].Text);
        Assert.Equal("/competitions/3", free100[4].Path);
        Assert.Equal("2:30.12", table.Rows[4][2].Text);
    }

    [Fact]
    public void PersonalBests_NoSwims_NoTable()
    {
        Assert.Null(SeoText.PersonalBests([]));
        var body = SeoText.SwimmerBody(Swimmer(), SeoText.Swimmer(Swimmer(), 2026), new SeoSwimmerLinks(null, []));
        Assert.Null(body.Tables);
    }

    [Theory]
    [InlineData("freestyle", "100", "100m freestyle")]
    [InlineData("free_relay", "4X200", "4×200m freestyle relay")]
    [InlineData("medley_relay", "4x50", "4×50m medley relay")]
    [InlineData("freestyle", "4X100", "4×100m freestyle relay")] // эстафета со стилем плавания
    [InlineData("individual_medley", "400", "400m individual medley")]
    public void EventName_ReadableEnglish(string style, string distance, string expected)
    {
        Assert.Equal(expected, SeoText.EventName(style, distance));
    }

    [Fact]
    public void Programme_ByStyleDistanceGender_FastestOrEmpty_ClubNotes()
    {
        var programme = new SeoProgramme(
        [
            new("free_relay", "4X50", "mixed", 6, 110000),
            new("freestyle", "100", "male", 1234, 52100),
            new("freestyle", "100", "female", 20, null), // все дисквалифицированы — времени нет
            new("freestyle", "50", "none", 3, 31000),
        ],
        [new SeoClubCount(7, 12), new SeoClubCount(8, 1)]);
        var facts = new SeoCompetitionFacts(1, "ליגה", null, "09/10/2026", "25m", 1263, 300);
        var links = new SeoCompetitionLinks([new(7, "מכבי", ""), new(8, "הפועל", ""), new(9, "אחר", "")], []);

        var body = SeoText.CompetitionBody(facts, SeoText.Competition(facts), links, programme);

        var table = Assert.Single(body.Tables!);
        Assert.Equal(
            ["50m freestyle||3|31.00", "100m freestyle|Women|20|", "100m freestyle|Men|1,234|52.10", "4×50m freestyle relay|Mixed|6|1:50.00"],
            table.Rows.Select(r => string.Join('|', r.Select(c => c.Text))));
        var notes = body.Sections[0].Links.ToDictionary(l => l.Path, l => l.Note);
        Assert.Equal("12 swimmers", notes["/clubs/7"]);
        Assert.Equal("1 swimmer", notes["/clubs/8"]);
        Assert.Null(notes["/clubs/9"]);
    }

    private static string[] Lines(SeoTable t) => t.Rows.Select(r => string.Join('|', r.Select(c => c.Text))).ToArray();

    [Fact]
    public void ClubStandings_ByPointsThenMedals_TiesShareRank_LinkOnlyLiveClub()
    {
        var standings = new SeoStandings(
        [
            new(3, "ג", 100, 1, 0, 0, 5),
            new(1, "א", 250, 2, 1, 0, 12),
            new(2, "ב", 100, 1, 0, 0, 7),
            new(4, "ד", 100, 0, 3, 0, 1234),
            new(5, "ה", 0, 0, 0, 0, 2), // ни очков, ни медалей — в таблицу не идёт
        ], Unofficial: false, HasAwards: true);

        var table = SeoText.ClubStandings(standings, new HashSet<int> { 1, 2 })!;

        Assert.Equal("Club standings", table.Title);
        Assert.Equal(["Rank", "Club", "Points", "Gold", "Silver", "Bronze", "Swimmers"], table.Headers);
        Assert.Equal(["1|א|250|2|1|0|12", "2|ב|100|1|0|0|7", "2|ג|100|1|0|0|5", "4|ד|100|0|3|0|1,234"], Lines(table));
        Assert.Equal(["/clubs/1", "/clubs/2", null, null], table.Rows.Select(r => r[1].Path));
    }

    [Fact]
    public void ClubStandings_Unofficial_NoAwards_NoPoints_Empty()
    {
        SeoClubStanding[] rows = [new(1, "א", 50, 1, 0, 0, 3), new(2, "ב", 0, 2, 0, 0, 4)];
        var none = new HashSet<int>();

        Assert.Equal("Club standings (unofficial)", SeoText.ClubStandings(new(rows, true, true), none)!.Title);

        // Ненаградное соревнование (лига): медалей нет ни в колонках, ни в порядке.
        var league = SeoText.ClubStandings(new(rows, false, false), none)!;
        Assert.Equal(["Rank", "Club", "Points", "Swimmers"], league.Headers);
        Assert.Equal(["1|א|50|3"], Lines(league));

        // Очков нет ни у кого (правило не начислило) — остаётся таблица медалей.
        var medalsOnly = SeoText.ClubStandings(new([new(2, "ב", 0, 2, 0, 0, 4), new(1, "א", 0, 0, 1, 0, 3)], false, true), none)!;
        Assert.Equal("Medal table", medalsOnly.Title);
        Assert.Equal(["Rank", "Club", "Gold", "Silver", "Bronze", "Swimmers"], medalsOnly.Headers);
        Assert.Equal(["1|ב|2|0|0|4", "2|א|0|1|0|3"], Lines(medalsOnly));

        Assert.Null(SeoText.ClubStandings(new([new(1, "א", 0, 0, 0, 0, 3)], false, true), none));
        Assert.Null(SeoText.ClubStandings(new(rows.Where(r => r.Points == 0).ToList(), false, false), none));
        Assert.Null(SeoText.ClubStandings(null, none));
    }

    [Fact]
    public void Competition_DayOfEvent_InTitleDescriptionAndHeading_SingleDayUnchanged()
    {
        // Два дня одного отбора: имя и подзаголовок одинаковые — Google склеил их (07.12.2026).
        var day1 = new SeoCompetitionFacts(1920, "מוקדמות", "מחוז דרום", "02/02/2024", "25m", 936, 493, Day: 1, Days: 2);
        var head = SeoText.Competition(day1);
        Assert.Equal("מוקדמות 02/02/2024, day 1 of 2 — results · SwimHub", head.Title);
        Assert.StartsWith("Results of מוקדמות — מחוז דרום, day 1 of 2, 02/02/2024 (25m pool)", head.Description);
        var body = SeoText.CompetitionBody(day1, head, new SeoCompetitionLinks([], []));
        Assert.Equal("מוקדמות — מחוז דרום — Day 1 of 2, 02/02/2024", body.Heading);

        var single = day1 with { Day = null, Days = null };
        Assert.Equal("מוקדמות 02/02/2024 — results · SwimHub", SeoText.Competition(single).Title);
        Assert.Equal("מוקדמות — מחוז דרום", SeoText.CompetitionBody(single, SeoText.Competition(single), new SeoCompetitionLinks([], [])).Heading);
        Assert.Equal("", SeoText.DayLabel(day1 with { Days = 1 }));
    }

    [Fact]
    public void CompetitionBody_StandingsTable_BeforeEvents()
    {
        var facts = new SeoCompetitionFacts(1, "ליגה", null, "09/10/2026", "25m", 10, 5);
        var links = new SeoCompetitionLinks([new(7, "מכבי", "")], []);
        var body = SeoText.CompetitionBody(facts, SeoText.Competition(facts), links,
            new SeoProgramme([new("freestyle", "100", "male", 4, 52100)], []),
            new SeoStandings([new(7, "מכבי", 30, 1, 0, 0, 4)], false, true));

        Assert.Equal(["Club standings", "Events"], body.Tables!.Select(t => t.Title));
    }

    [Fact]
    public void RenderBody_Table_BeforeLinks_CellsEncoded_LinkCell()
    {
        var body = new SeoBody("A", null, [new("Clubs", [new("/clubs/1", "מכבי")])],
            [new SeoTable("Personal bests", ["Event", "Competition"],
                [[new("100m <b>"), new("גביע \"ארנה\"", "/competitions/5")]])]);

        var html = SeoPages.RenderBody(body);

        Assert.Contains("<h2>Personal bests</h2>\n<table>\n<tr><th>Event</th><th>Competition</th></tr>", html);
        Assert.Contains("<td>100m &lt;b&gt;</td>", html);
        Assert.Contains("<td><a href=\"/competitions/5\" dir=\"auto\">גביע &quot;ארנה&quot;</a></td>", html);
        Assert.True(html.IndexOf("<table>", StringComparison.Ordinal) < html.IndexOf("<h2>Clubs</h2>", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SwimmerSwims_OnlyCleanIndividualTimes_Programme_CountsEverythingButFastestIsClean()
    {
        await using var db = CreateDb(nameof(SwimmerSwims_OnlyCleanIndividualTimes_Programme_CountsEverythingButFastestIsClean));
        var style = new Style { Name = "freestyle" };
        var club = new Club { Name = "מכבי", NameEn = "Maccabi" };
        var comp = new Competition { Name = "ליגה", Date = "09/10/2026", PoolType = "25m" };
        var a = NewSwimmer("a");
        var b = NewSwimmer("b");
        db.AddRange(style, club, comp, a, b);
        await db.SaveChangesAsync();
        ResultRecord R(Swimmer s, int? ms, Action<ResultRecord>? tweak = null)
        {
            var r = Result(comp.Id, s.Id, style.Id);
            r.ClubId = club.Id;
            r.TimeMillisecond = ms;
            tweak?.Invoke(r);
            return r;
        }
        db.Results.AddRange(
            R(a, 60000),
            R(a, 50000, r => r.SuspectReason = "too_fast"), // помечен: в протоколе есть, рекордом не считаем (Р76)
            R(a, 40000, r => r.TimeFail = true),            // дисквалификация
            R(a, 30000, r => r.RelayId = 5),                // этап эстафеты — не личный заплыв
            R(a, null),
            R(b, 58000));
        await db.SaveChangesAsync();
        var repo = new SeoRepository(db, new NullCacheService());

        var swims = await repo.GetSwimmerSwimsAsync(a.Id);
        var swim = Assert.Single(swims);
        Assert.Equal((60000, "freestyle", "100", "25m", comp.Id), (swim.TimeMs, swim.Style, swim.Distance, swim.PoolType, swim.Competition.Id));
        Assert.Equal(new DateOnly(2026, 10, 9), swim.Date);

        var programme = await repo.GetCompetitionProgrammeAsync(comp.Id);
        var row = Assert.Single(programme.Events);
        Assert.Equal(("freestyle", "100", "male", 6), (row.Style, row.Distance, row.Gender, row.Swims));
        Assert.Equal(30000, row.FastestMs); // эстафетный этап — чистое время; помеченное и дисквалификация — нет
        Assert.Equal([new SeoClubCount(club.Id, 2)], programme.Clubs);

        // Зачёт идёт через общий расчёт таба Clubs: клуб соревнования в нём есть, пловцов двое.
        var standings = await repo.GetCompetitionStandingsAsync(comp.Id);
        var standing = Assert.Single(standings.Rows);
        Assert.Equal((club.Id, 2), (standing.ClubId, standing.Swimmers));
        Assert.Empty((await repo.GetCompetitionStandingsAsync(comp.Id + 999)).Rows);
    }

    [Fact]
    public async Task BuildPage_MinorSwimmer_NoIndexAndNoBody_AdultGetsBody()
    {
        await using var db = CreateDb(nameof(BuildPage_MinorSwimmer_NoIndexAndNoBody_AdultGetsBody));
        var style = new Style { Name = "freestyle" };
        var comp = new Competition { Name = "ליגה", Date = "09/10/2026", PoolType = "25m" };
        var adult = NewSwimmer("adult");
        var minor = NewSwimmer("minor", birthYear: DateTime.UtcNow.Year - 12);
        db.AddRange(style, comp, adult, minor);
        await db.SaveChangesAsync();
        db.Results.AddRange(Result(comp.Id, adult.Id, style.Id), Result(comp.Id, minor.Id, style.Id));
        await db.SaveChangesAsync();
        var repo = new SeoRepository(db, new NullCacheService());

        var minorPage = await SeoPages.BuildPageAsync(new(SeoPages.Kind.Swimmer, minor.Id), repo, default);
        Assert.True(minorPage.NoIndex);
        Assert.Null(minorPage.Body);

        var adultPage = await SeoPages.BuildPageAsync(new(SeoPages.Kind.Swimmer, adult.Id), repo, default);
        Assert.False(adultPage.NoIndex);
        Assert.Contains(adultPage.Body!.Sections, s => s.Links.Any(l => l.Path == $"/competitions/{comp.Id}"));

        // Соревнование индексируется, но имя ребёнка в его теле не появляется.
        var compPage = await SeoPages.BuildPageAsync(new(SeoPages.Kind.Competition, comp.Id), repo, default);
        var html = SeoPages.RenderBody(compPage.Body!);
        Assert.Contains($"/swimmers/{adult.Id}", html);
        Assert.DoesNotContain($"/swimmers/{minor.Id}\"", html);
        Assert.DoesNotContain("minor", html);
    }

    // --- Ступень 2 и SEO-тело (21.12.2026): назвавшемуся роботом тело остаётся ---

    [Theory]
    [InlineData("Mozilla/5.0 (compatible; OAI-SearchBot/1.4; +https://openai.com/searchbot)")]
    [InlineData("Mozilla/5.0 (compatible; ExaSearchBot/1.0)")]
    [InlineData("curl/8.14.1")]
    public void StripsBody_NamedBotOnStage2_KeepsBody(string userAgent)
    {
        Assert.False(SeoPages.StripsBody(stageStrips: true, userAgent, keepForBots: true));
        // Выключатель снят — как до 21.12.2026: роботу на ступени 2 страница без тела.
        Assert.True(SeoPages.StripsBody(stageStrips: true, userAgent, keepForBots: false));
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36")]
    [InlineData("")]
    [InlineData(null)]
    public void StripsBody_BrowserOnStage2_StillStripped(string? userAgent) =>
        Assert.True(SeoPages.StripsBody(stageStrips: true, userAgent, keepForBots: true));

    [Fact]
    public void StripsBody_NoStage_NeverStrips()
    {
        Assert.False(SeoPages.StripsBody(stageStrips: false, "curl/8.14.1", keepForBots: false));
        Assert.False(SeoPages.StripsBody(stageStrips: false, "Mozilla/5.0 Chrome/131.0.0.0", keepForBots: true));
    }
}
