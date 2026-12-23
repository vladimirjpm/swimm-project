using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.API.Inbox;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// API «что качать» (docs/plans/azure-inbox-plan.md §7-бис) на InMemory: ключ (срок, отзыв,
/// последний вход) и сборка фактов из «Входящих», заявок, заборов и затянутых дней.
/// </summary>
public class InboxServiceTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 9);

    private static SwimmDbContext Db() =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase("inbox-" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    [Fact]
    public async Task Key_StoredAsHashOnly_AndAuthenticates()
    {
        await using var db = Db();
        var svc = new InboxService(db);
        var created = await svc.CreateKeyAsync("друг Влада", Now.AddDays(365));

        var row = await db.InboxKeys.SingleAsync();
        Assert.Equal(64, row.KeyHash.Length);
        Assert.DoesNotContain(created.Key.Replace("-", ""), row.KeyHash, StringComparison.OrdinalIgnoreCase);
        Assert.Null(row.LastUsedAt);

        Assert.Equal(created.Id, await svc.AuthenticateAsync(created.Key, Now));
        Assert.Equal(created.Id, await svc.AuthenticateAsync(created.Key.ToLowerInvariant(), Now));
        Assert.Equal(Now, (await db.InboxKeys.AsNoTracking().SingleAsync()).LastUsedAt);
    }

    [Fact]
    public async Task Key_WrongExpiredRevoked_Rejected()
    {
        await using var db = Db();
        var svc = new InboxService(db);
        var created = await svc.CreateKeyAsync("друг", Now.AddDays(1));

        Assert.Null(await svc.AuthenticateAsync(null, Now));
        Assert.Null(await svc.AuthenticateAsync("nonsense", Now));
        Assert.Null(await svc.AuthenticateAsync(InboxKeyRules.Generate(), Now));
        Assert.Null(await svc.AuthenticateAsync(created.Key, Now.AddDays(2)));   // истёк

        Assert.True(await svc.RevokeKeyAsync(created.Id, Now));
        Assert.False(await svc.RevokeKeyAsync(created.Id, Now));                 // уже отозван
        Assert.Null(await svc.AuthenticateAsync(created.Key, Now));
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]  // лига с «מוקדמות» по ошибке (16915)
    [InlineData(false, true, true)]   // ручная правка сильнее регламента
    [InlineData(true, false, false)]
    public async Task Evening_finals_are_asked_only_for_a_championship(bool byRegulation, bool? byHand, bool asked)
    {
        await using var db = Db();
        var day = DateTime.SpecifyKind(Today.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        // 17:00 по Израилю зимой; утренний лист занесён в 10:00.
        var evening = day.AddHours(15);
        db.DiscoveredCompetitions.Add(new DiscoveredCompetition { OrgCompId = 100, Name = "A", DateStart = day, DateEnd = day.AddDays(1), LogligId = 16322 });
        db.CompetitionEntries.Add(new CompetitionEntry { OrgCompId = 100, CompName = "A", Distance = "50", Gender = "male", CompDate = day, Round = "prelim" });
        db.StartListPulls.Add(new StartListPull { OrgCompId = 100, PulledAt = day.AddHours(8), Status = StartListPullStatus.Ok });
        db.CompetitionMeetInfos.Add(new CompetitionMeetInfo { OrgCompId = 100, IsChampionship = byRegulation, IsChampionshipOverride = byHand, UpdatedAt = Now });
        await db.SaveChangesAsync();

        var status = await new InboxService(db).GetStatusAsync(Today, evening);

        Assert.Equal(asked, status.Tasks.Any(t => t.Id == "comp100.SL_ALL" && t.What.Contains("вечерние финалы")));
    }

    [Fact]
    public async Task Status_CollectsFacts()
    {
        await using var db = Db();
        DateTime D(int offset) => DateTime.SpecifyKind(Today.AddDays(offset).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        db.DiscoveredCompetitions.AddRange(
            // будущий, заявки есть
            new DiscoveredCompetition { OrgCompId = 100, Name = "A", DateStart = D(1), DateEnd = D(1), LogligId = 16322 },
            // будущий, заявок нет, последний забор пустой
            new DiscoveredCompetition { OrgCompId = 101, Name = "B", DateStart = D(2), DateEnd = D(2) },
            // прошедший, затянут через событие-многодневку, неполный
            new DiscoveredCompetition { OrgCompId = 102, Name = "C", DateStart = D(-3), DateEnd = D(-2) },
            // прошедший, не затянут
            new DiscoveredCompetition { OrgCompId = 103, Name = "D", DateStart = D(-1), DateEnd = D(-1) },
            // не попадает: скрыт, художественное, за окном
            new DiscoveredCompetition { OrgCompId = 104, Name = "E", DateStart = D(1), DateEnd = D(1), Status = DiscoveredCompetitionStatus.Ignored },
            new DiscoveredCompetition { OrgCompId = 105, Name = "F", DateStart = D(1), DateEnd = D(1), Discipline = "artistic" },
            new DiscoveredCompetition { OrgCompId = 106, Name = "G", DateStart = D(20), DateEnd = D(20) });

        db.CompetitionEntries.AddRange(
            new CompetitionEntry { OrgCompId = 100, CompName = "A", Distance = "50", Gender = "male" },
            new CompetitionEntry { OrgCompId = 100, CompName = "A", Distance = "100", Gender = "male" });
        db.StartListPulls.AddRange(
            new StartListPull { OrgCompId = 101, PulledAt = Now.AddHours(-5), Status = StartListPullStatus.Error },
            new StartListPull { OrgCompId = 101, PulledAt = Now.AddHours(-1), Status = StartListPullStatus.Empty });
        db.CompetitionMeetInfos.AddRange(
            // разбор регламента сохранён из PDF
            new CompetitionMeetInfo { OrgCompId = 100, RegulationAnalysisJson = "{}", RegulationSource = "pdf", RegulationCheckedAt = Now.AddHours(-2), UpdatedAt = Now,
                RegulationUrl = "https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3311" },
            // справка есть, а разбора нет — регламент всё ещё нужен
            new CompetitionMeetInfo { OrgCompId = 103, RegulationCheckedAt = Now.AddHours(-3), UpdatedAt = Now });

        var ev = new CompetitionEvent { Name = "C", OrgCompId = 102 };
        db.Add(ev);
        await db.SaveChangesAsync();
        var day = new Competition { Name = "C", Date = "06/12/2026", PoolType = "50m", EventId = ev.Id, PartialResultsEn = "no relays" };
        db.Competitions.Add(day);
        await db.SaveChangesAsync();
        db.Results.Add(new ResultRecord
        {
            CompetitionId = day.Id, Distance = "50", Gender = "male", CompetitionDate = DateTime.Parse("2026-12-06"),
            TimeOriginal = "30.00", AgeGroup = "Open", EventStyleAge = "50 freestyle Open", Position = 1,
        });
        await db.SaveChangesAsync();

        var status = await new InboxService(db).GetStatusAsync(Today, Now);

        Assert.Equal([102, 103, 100, 101], status.Competitions.Select(c => c.OrgCompId));
        var a = status.Competitions.Single(c => c.OrgCompId == 100);
        Assert.Equal(2, a.StartListEntries);
        Assert.Empty(a.Needs);
        Assert.Equal("https://loglig.com:2053/LeagueTable/AthleticsDisciplines/16322", a.LogligUrl);
        Assert.Equal(InboxStatusRules.RegulationStates.Have, a.RegulationState);
        Assert.Equal("pdf", a.RegulationSource);
        Assert.Equal(Now.AddHours(-2), a.RegulationCheckedAt);

        var b = status.Competitions.Single(c => c.OrgCompId == 101);
        Assert.Equal(StartListPullStatus.Empty, b.StartListPullStatus);
        Assert.Equal([InboxStatusRules.NeedStartList, InboxStatusRules.NeedRegulation], b.Needs);

        var c = status.Competitions.Single(c => c.OrgCompId == 102);
        Assert.Equal(InboxStatusRules.ProtocolStates.Partial, c.ProtocolState);
        Assert.Equal(InboxStatusRules.RegulationStates.NotNeeded, c.RegulationState);

        var d = status.Competitions.Single(c => c.OrgCompId == 103);
        Assert.Equal(InboxStatusRules.ProtocolStates.Needed, d.ProtocolState);
        Assert.Equal(InboxStatusRules.RegulationStates.Needed, d.RegulationState);
        Assert.Null(d.RegulationCheckedAt);
        Assert.Equal([InboxStatusRules.NeedRegulation, InboxStatusRules.NeedProtocol], d.Needs);

        // HTML: названия экранированы, ссылки без referrer.
        var html = InboxStatusHtml.Render(status);
        Assert.Contains("<meta name=\"referrer\" content=\"no-referrer\">", html);
        Assert.Contains("rel=\"noreferrer noopener\"", html);
        Assert.Contains("нужен", html);
        Assert.Contains("<th>Регламент</th>", html);
        Assert.Contains("✓ есть", html);
        Assert.Contains("регламент, протокол", html);
        Assert.Contains("Папка: <span dir=\"ltr\">inbox/ISR/", html);
        // Колонка «Файлы и статусы» (19.12.2026): статусы файлов теми же словами, что в JSON.
        Assert.Contains("<th>Файлы и статусы</th>", html);
        Assert.Contains(InboxDownloadRules.StartListAll + " · ", html);

        // Колонка «Ссылки» (17.12.2026): регламент по сохранённой ссылке, SL дня, PDF результатов; затянутому — наша страница.
        Assert.Equal("https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3311", a.Links.Single(l => l.Kind == InboxLinkRules.Regulation).Url);
        Assert.Single(a.Links, l => l.Kind == InboxLinkRules.StartList);
        Assert.Equal($"/competitions/{day.Id}", c.Links.Single(l => l.Kind == InboxLinkRules.Site).Url);
        Assert.DoesNotContain(d.Links, l => l.Kind == InboxLinkRules.Site);
        Assert.Contains("<th>Ссылки</th>", html);
        Assert.Contains("✓ затянуто", html);
        Assert.Contains("не затянуто", html);
    }

    [Fact]
    public void Html_EscapesNames()
    {
        var status = InboxStatusRules.BuildAll(
            [new Swimm.Application.Dtos.InboxStatusFacts { OrgCompId = 1, Name = "<script>x</script>", Start = Today, End = Today }],
            Today, Now);
        var html = InboxStatusHtml.Render(status);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    private sealed class FolderStore(params string[] paths) : Swimm.Application.Abstractions.IInboxBlobStore
    {
        public bool Fail { get; init; }
        public bool IsConfigured => true;
        public Task<IReadOnlyList<Swimm.Application.Abstractions.InboxBlob>> ListAsync(string prefix, CancellationToken ct) =>
            Fail ? throw new InvalidOperationException("нет доступа")
                : Task.FromResult<IReadOnlyList<Swimm.Application.Abstractions.InboxBlob>>(
                    paths.Select(x => new Swimm.Application.Abstractions.InboxBlob(x, "e", 10, Now)).ToList());
        public Dictionary<string, string> Content { get; init; } = [];
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct) =>
            Content.TryGetValue(path, out var text)
                ? Task.FromResult<Stream>(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)))
                : throw new NotSupportedException();
    }

    [Fact]
    public async Task Status_FileStatuses_FollowTheFolder()
    {
        await using var db = Db();
        DateTime D(int offset) => DateTime.SpecifyKind(Today.AddDays(offset).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        db.DiscoveredCompetitions.AddRange(
            new DiscoveredCompetition { OrgCompId = 200, Name = "A", DateStart = D(2), DateEnd = D(2), LogligId = 16174 },
            new DiscoveredCompetition { OrgCompId = 201, Name = "B", DateStart = D(3), DateEnd = D(3), LogligId = 16175 });
        // У 200 регламент в базе уже есть, в папке его нет — качать повторно незачем.
        db.CompetitionMeetInfos.Add(new CompetitionMeetInfo { OrgCompId = 200, RegulationAnalysisJson = "{}", UpdatedAt = Now });
        await db.SaveChangesAsync();

        var store = new FolderStore(
            "ISR/20261211_comp200_loglig16174_A/links.json",
            "ISR/20261212_comp201_loglig16175_B/takanon.pdf",
            "ISR/20261212_comp201_loglig16175_B/start-list.pdf");
        var status = await new InboxService(db, store).GetStatusAsync(Today, Now);

        var a = status.Competitions.Single(c => c.OrgCompId == 200).Files;
        Assert.Equal("downloaded", a["REGULATION"].Status);
        Assert.Equal("to_download", a["SL_ALL"].Status);
        var b = status.Competitions.Single(c => c.OrgCompId == 201).Files;
        Assert.Equal("downloaded", b["REGULATION"].Status);
        Assert.Equal("downloaded", b["SL_ALL"].Status);
        Assert.Equal("waiting", b["RESULTS"].Status);

        // Папка не ответила — статусы по базе, запрос не падает.
        var fallback = await new InboxService(db, new FolderStore { Fail = true }).GetStatusAsync(Today, Now);
        Assert.Equal("downloaded", fallback.Competitions.Single(c => c.OrgCompId == 200).Files["REGULATION"].Status);
    }

    [Fact]
    public async Task Status_TakesLogligId_And_Attempts_FromLinksJson()
    {
        await using var db = Db();
        DateTime D(int offset) => DateTime.SpecifyKind(Today.AddDays(offset).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        db.DiscoveredCompetitions.AddRange(
            // id в базе нет, в файле есть — записываем
            new DiscoveredCompetition { OrgCompId = 300, Name = "A", DateStart = D(2), DateEnd = D(2), LastError = Swimm.Application.Dtos.DiscoveryErrors.NoLogligIframe },
            // id в базе есть, в файле другой — у предстоящего обновляем
            new DiscoveredCompetition { OrgCompId = 301, Name = "B", DateStart = D(2), DateEnd = D(2), LogligId = 111 },
            // прошедшее — id не трогаем
            new DiscoveredCompetition { OrgCompId = 303, Name = "D", DateStart = D(-2), DateEnd = D(-2), LogligId = 222 },
            // в файле id нет — остаётся пусто
            new DiscoveredCompetition { OrgCompId = 302, Name = "C", DateStart = D(2), DateEnd = D(2) });
        await db.SaveChangesAsync();

        const string a = "ISR/20261211_comp300_A/links.json", b = "ISR/20261211_comp301_B/links.json", c = "ISR/20261211_comp302_C/links.json",
            e = "ISR/20261207_comp303_D/links.json";
        var store = new FolderStore(a, b, c, e)
        {
            Content =
            {
                // Попытка в 11:17 по Израилю; сейчас 12:00 — до 17:17 ждём (за 2 дня до старта — 2 попытки в день).
                [a] = "{\"logligId\": 16175, \"takanon\": null, \"SL_ALL_checkedAt\": \"2026-12-09T11:17:00+02:00\", \"SL_ALL_attemptDate\": \"2026-12-09\", \"SL_ALL_attemptsToday\": 1}",
                [b] = "{\"logligId\": 999}", [c] = "{}", [e] = "{\"logligId\": 888}",
            },
        };
        var status = await new InboxService(db, store).GetStatusAsync(Today, Now);

        var rows = await db.DiscoveredCompetitions.AsNoTracking().ToDictionaryAsync(d => d.OrgCompId);
        Assert.Equal(16175, rows[300].LogligId);
        Assert.Null(rows[300].LastError);
        Assert.Equal(999, rows[301].LogligId);
        Assert.Equal(222, rows[303].LogligId);
        Assert.Null(rows[302].LogligId);
        // Тот же запрос уже отдаёт ссылки по новому id.
        var sl = status.Competitions.Single(x => x.OrgCompId == 300).Files["SL_ALL"];
        Assert.Contains("competitionId=16175", sl.Url);
        Assert.Equal("waiting", sl.Status);
        Assert.Equal(2, sl.Check!.ChecksPerDay);
        Assert.Equal(1, sl.Check.AttemptsToday);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 17, 17, 0, TimeSpan.FromHours(2)), sl.Check.NextCheckAt);
        // Без попыток — качать сразу.
        Assert.Equal("to_download", status.Competitions.Single(x => x.OrgCompId == 301).Files["SL_ALL"].Status);
        Assert.Contains("попыток сегодня 1 из 2", InboxStatusHtml.Render(status));
    }

    [Fact]
    public async Task Tasks_AreOrdered_And_ReportsMoveThem()
    {
        await using var db = Db();
        DateTime D(int offset) => DateTime.SpecifyKind(Today.AddDays(offset).ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        db.DiscoveredCompetitions.AddRange(
            // через 2 дня: таканона и листа нет
            new DiscoveredCompetition { OrgCompId = 400, Name = "A", DateStart = D(2), DateEnd = D(2), LogligId = 1 },
            // вчера прошло: таканон разобран до старта, результатов нет
            new DiscoveredCompetition { OrgCompId = 401, Name = "B", DateStart = D(-1), DateEnd = D(-1), LogligId = 2 },
            // завтра, на loglig ещё не нашли
            new DiscoveredCompetition { OrgCompId = 402, Name = "C", DateStart = D(1), DateEnd = D(1) },
            // через 10 дней — рано, заданий нет
            new DiscoveredCompetition { OrgCompId = 403, Name = "D", DateStart = D(10), DateEnd = D(10), LogligId = 3 });
        db.CompetitionMeetInfos.Add(new CompetitionMeetInfo
            { OrgCompId = 401, RegulationAnalysisJson = "{}", RegulationCheckedAt = D(-5), UpdatedAt = Now });
        await db.SaveChangesAsync();
        var svc = new InboxService(db);
        var key = (await svc.CreateKeyAsync("друг", Now.AddDays(1))).Id;

        var status = await svc.GetStatusAsync(Today, Now);
        // Таканон первым (и поиск loglig-id — без него качать нечего), лист, таканон перед результатами, результаты.
        Assert.Equal(
            ["comp402.LOGLIG_ID", "comp400.REGULATION", "comp400.SL_ALL", "comp401.REGULATION", "comp401.RESULTS"],
            status.Tasks.Select(t => t.Id));
        Assert.Equal([1, 2, 3, 4, 5], status.Tasks.Select(t => t.Priority));
        var sl = status.Tasks[2];
        Assert.Equal("start_list", sl.Kind);
        Assert.Contains("competitionId=1&", sl.Url);
        Assert.Equal("start-list.pdf", sl.Filename);
        Assert.StartsWith("inbox/ISR/", sl.Folder);
        Assert.Equal("redownload", status.Tasks[3].Status);
        Assert.Contains("Задания сейчас", InboxStatusHtml.Render(status));
        Assert.Contains("comp400.SL_ALL", InboxStatusHtml.Render(status));

        // Отказы: чужой id, не то слово, loglig-id не сообщён.
        Assert.False((await svc.ReportAsync(key, new("comp999.SL_ALL", "found"), Today, Now)).Accepted);
        Assert.False((await svc.ReportAsync(key, new("nonsense", "found"), Today, Now)).Accepted);
        Assert.False((await svc.ReportAsync(key, new("comp400.SL_ALL", "maybe"), Today, Now)).Accepted);
        Assert.False((await svc.ReportAsync(key, new("comp402.LOGLIG_ID", "found"), Today, Now)).Accepted);
        Assert.False((await svc.ReportAsync(key, new("comp400.REGULATION", "found", "javascript:alert(1)"), Today, Now)).Accepted);
        Assert.Empty(db.InboxAttempts);

        Assert.True((await svc.ReportAsync(key, new("comp400.sl_all", "not_found"), Today, Now)).Accepted);
        Assert.True((await svc.ReportAsync(key, new("comp401.REGULATION", "found", "https://loglig.com:2053/LeagueTable/ShowLeagueDoc/5"), Today, Now)).Accepted);
        Assert.True((await svc.ReportAsync(key, new("comp401.RESULTS", "not_found"), Today, Now)).Accepted);
        Assert.True((await svc.ReportAsync(key, new("comp402.LOGLIG_ID", "found", null, 777), Today, Now)).Accepted);

        var later = await svc.GetStatusAsync(Today, Now.AddMinutes(5));
        // Лист и результаты ждут 6 часов, таканон 401 перепроверен, у 402 появился id — пошли его таканон и лист.
        Assert.Equal(["comp402.REGULATION", "comp400.REGULATION", "comp402.SL_ALL"], later.Tasks.Select(t => t.Id));
        Assert.Equal(777, (await db.DiscoveredCompetitions.AsNoTracking().SingleAsync(d => d.OrgCompId == 402)).LogligId);
        var files400 = later.Competitions.Single(c => c.OrgCompId == 400).Files;
        Assert.Equal("waiting", files400["SL_ALL"].Status);
        Assert.Equal(1, files400["SL_ALL"].Check!.AttemptsToday);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 18, 0, 0, TimeSpan.FromHours(2)), files400["SL_ALL"].Check!.NextCheckAt);
        var files401 = later.Competitions.Single(c => c.OrgCompId == 401).Files;
        Assert.Equal("downloaded", files401["REGULATION"].Status);
        Assert.Equal("waiting", files401["RESULTS"].Status);

        // Через 6 часов лист и результаты просим снова.
        var evening = await svc.GetStatusAsync(Today, Now.AddHours(6).AddMinutes(1));
        Assert.Contains("comp400.SL_ALL", evening.Tasks.Select(t => t.Id));
        Assert.Contains("comp401.RESULTS", evening.Tasks.Select(t => t.Id));
    }
}
