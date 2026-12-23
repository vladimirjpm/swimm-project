using System.Text.Json;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Xunit;
using static Swimm.Application.Inbox.InboxDownloadRules;

namespace Swimm.Tests;

/// <summary>Поле <c>files</c> JSON-ответа «что качать» (18.12.2026) — <see cref="InboxDownloadRules"/>.</summary>
public class InboxDownloadRulesTests
{
    private static readonly DateOnly Today = new(2026, 12, 18);

    private static InboxStatusFacts Comp(int startOffset, int entries = 0, bool pulled = false, bool partial = false,
        bool cancelled = false, int? loglig = 16134, bool regulation = false, string? regulationUrl = null,
        string? pullStatus = null, int? registered = null, int? participants = null, string[]? folder = null) => new()
    {
        OrgCompId = 16923, Name = "אליפות ישראל", Start = Today.AddDays(startOffset), End = Today.AddDays(startOffset),
        LogligId = loglig, Entries = entries, ProtocolPulled = pulled, ProtocolPartial = partial, Cancelled = cancelled,
        RegulationSaved = regulation, RegulationUrl = regulationUrl, LastPullStatus = pullStatus,
        LogligRegistered = registered, LogligParticipants = participants,
        FolderFiles = folder?.ToHashSet(),
    };

    [Fact]
    public void Downloaded_when_in_database_or_in_folder()
    {
        // Регламент и заявки в базе есть, папка пуста — качать повторно незачем.
        var empty = Files(Comp(3, entries: 300, regulation: true, regulationUrl: "https://x/3551", folder: []));
        Assert.Equal(Statuses.Downloaded, empty[Regulation].Status);
        Assert.Equal(Statuses.Downloaded, empty[StartListAll].Status);
        // Ни в базе, ни в папке — на закачку.
        Assert.Equal(Statuses.ToDownload, Files(Comp(3, folder: []))[Regulation].Status);

        // В базе ничего, но файлы уже в папке — скачано.
        var full = Files(Comp(3, folder: [Regulation, StartListAll]));
        Assert.Equal(Statuses.Downloaded, full[Regulation].Status);
        Assert.Equal(Statuses.Downloaded, full[StartListAll].Status);
        Assert.Equal(Statuses.Waiting, full[Results].Status);
    }

    [Fact]
    public void Folder_does_not_override_waiting_and_redownload()
    {
        Assert.Equal(Statuses.Waiting, Files(Comp(3, participants: 0, registered: 5, folder: [StartListAll]))[StartListAll].Status);
        Assert.Equal(Statuses.Redownload, Files(Comp(-1, pulled: true, partial: true, folder: [Results]))[Results].Status);
        Assert.Equal(Statuses.Downloaded, Files(Comp(0, folder: [Results]))[Results].Status);
    }

    [Theory]
    [InlineData("start-list.pdf", StartListAll)]
    [InlineData("Takanon.PDF", Regulation)]
    [InlineData("regulation.pdf", Regulation)]
    [InlineData("results.pdf", Results)]
    [InlineData("links.json", null)]
    [InlineData("other.pdf", null)]
    public void KeyOf_recognises_folder_file_names(string name, string? key) => Assert.Equal(key, KeyOf(name));

    [Fact]
    public void SL_and_takanon_wait_until_level1_window_then_to_download()
    {
        // Окно уровня 1 — 3 дня: за 4 дня ждём, за 3 — качать (старт 01.01 → с 29.12).
        var early = Files(Comp(4));
        Assert.Equal(Statuses.Waiting, early[StartListAll].Status);
        Assert.Equal(Statuses.Waiting, early[Regulation].Status);
        var due = Files(Comp(3));
        Assert.Equal(Statuses.ToDownload, due[StartListAll].Status);
        Assert.Equal(Statuses.ToDownload, due[Regulation].Status);
        // Что уже лежит в папке, остаётся «скачано» и заранее.
        Assert.Equal(Statuses.Downloaded, Files(Comp(10, folder: [Regulation]))[Regulation].Status);
    }

    private static IReadOnlyDictionary<string, InboxFileDto> Files(InboxStatusFacts f) =>
        InboxStatusRules.Build(f, Today).Files;

    [Fact]
    public void Future_start_needs_SL_and_regulation_results_wait()
    {
        var files = Files(Comp(3));
        Assert.Equal(new InboxFileDto(
            "https://loglig.com:2053/LeagueTable/GenerateSwimmingAllStartList?competitionId=16134&SelectedDate=%D7%94%D7%9B%D7%9C",
            "start-list.pdf", Statuses.ToDownload, Check: new InboxCheckDto(1, 0, null, null)), files[StartListAll]);
        Assert.Equal(new InboxFileDto(null, "takanon.pdf", Statuses.ToDownload, Check: new InboxCheckDto(1, 0, null, null)), files[Regulation]);
        Assert.Equal(Statuses.Waiting, files[Results].Status);
        Assert.Equal("results.pdf", files[Results].Filename);
    }

    [Fact]
    public void What_we_have_is_downloaded_and_regulation_gets_direct_url()
    {
        var files = Files(Comp(-1, entries: 300, pulled: true, regulation: true,
            regulationUrl: "https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3311"));
        Assert.All(files.Values, f => Assert.Equal(Statuses.Downloaded, f.Status));
        Assert.Equal("https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3311", files[Regulation].Url);
    }

    [Fact]
    public void Partial_means_redownload()
    {
        Assert.Equal(Statuses.Redownload, Files(Comp(-1, pulled: true, partial: true))[Results].Status);
        Assert.Equal(Statuses.Redownload, Files(Comp(2, entries: 10, pullStatus: "partial"))[StartListAll].Status);
    }

    [Fact]
    public void Status_details_is_registered_slash_participants_and_zero_participants_waits()
    {
        var seeded = Files(Comp(3, registered: 391, participants: 380))[StartListAll];
        Assert.Equal(("391/380", Statuses.ToDownload), (seeded.StatusDetails, seeded.Status));

        var notSeeded = Files(Comp(3, registered: 391, participants: 0))[StartListAll];
        Assert.Equal(("391/0", Statuses.Waiting), (notSeeded.StatusDetails, notSeeded.Status));

        // Заявки уже в базе — «downloaded» остаётся, даже если числа устарели.
        Assert.Equal(Statuses.Downloaded, Files(Comp(3, entries: 10, registered: 5, participants: 0))[StartListAll].Status);
        // Программу не читали — чисел нет, статус как раньше.
        var unknown = Files(Comp(3))[StartListAll];
        Assert.Null(unknown.StatusDetails);
        Assert.Equal(Statuses.ToDownload, unknown.Status);
        Assert.Null(Files(Comp(3, registered: 5, participants: 5))[Results].StatusDetails);
    }

    [Fact]
    public void Past_or_running_start_without_results_is_to_download()
    {
        Assert.Equal(Statuses.ToDownload, Files(Comp(0))[Results].Status);
        var past = Files(Comp(-2));
        Assert.Equal(Statuses.ToDownload, past[Results].Status);
        Assert.False(past.ContainsKey(StartListAll)); // старт прошёл — стартовый лист уже не нужен
    }

    [Fact]
    public void Nothing_for_cancelled_or_without_loglig_id()
    {
        Assert.Empty(Files(Comp(3, cancelled: true)));
        Assert.Empty(Files(Comp(3, loglig: null)));
    }

    [Fact]
    public void Json_keeps_keys_as_is_and_lowercases_fields()
    {
        var json = JsonSerializer.Serialize(Files(Comp(3)), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"SL_ALL\":{\"url\":\"https://loglig.com:2053/", json);
        Assert.Contains("\"filename\":\"start-list.pdf\",\"status\":\"to_download\",\"status_details\":null", json);
    }

    // ── попытки друга из links.json (19.12.2026) ───────────────────────────────────

    private static readonly TimeSpan Il = TimeSpan.FromHours(2);
    private static DateTime Utc(int hour, int minute = 0) => new(2026, 12, 18, hour, minute, 0, DateTimeKind.Utc);
    private static InboxFileDto Sl(InboxStatusFacts f, DateTime nowUtc) => InboxStatusRules.Build(f, Today, nowUtc).Files[StartListAll];

    [Fact]
    public void SL_check_counts_friend_attempts_by_level1()
    {
        // За 2 дня до старта — 2 попытки в день. Попыток ещё не было — качать сразу.
        var fresh = Sl(Comp(2), Utc(10));
        Assert.Equal(Statuses.ToDownload, fresh.Status);
        Assert.Equal(new InboxCheckDto(2, 0, null, null), fresh.Check);

        // Попытка в 11:17 по Израилю: следующая через 6 часов, до неё ждём.
        var at = new DateTimeOffset(2026, 12, 18, 11, 17, 0, Il);
        var once = Comp(2) with { StartListAttempts = new InboxAttempts(at, Today, 1) };
        var early = Sl(once, Utc(10));
        Assert.Equal(Statuses.Waiting, early.Status);
        Assert.Equal(new InboxCheckDto(2, 1, at, at.AddHours(6)), early.Check);
        Assert.Equal(Statuses.ToDownload, Sl(once, Utc(15, 30)).Status);

        // Обе попытки дня сделаны — до завтрашних 06:00.
        var twice = Sl(Comp(2) with { StartListAttempts = new InboxAttempts(at.AddHours(6), Today, 2) }, Utc(20));
        Assert.Equal(Statuses.Waiting, twice.Status);
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 6, 0, 0, Il), twice.Check!.NextCheckAt);

        // За 3 дня — одна попытка в день.
        var far = Sl(Comp(3) with { StartListAttempts = new InboxAttempts(at, Today, 1) }, Utc(20));
        Assert.Equal(1, far.Check!.ChecksPerDay);
        Assert.Equal(Statuses.Waiting, far.Status);

        // Вчерашний счётчик сегодня — ноль.
        var yesterday = Sl(Comp(2) with { StartListAttempts = new InboxAttempts(at.AddDays(-1), Today.AddDays(-1), 2) }, Utc(5));
        Assert.Equal(0, yesterday.Check!.AttemptsToday);
        Assert.Equal(Statuses.ToDownload, yesterday.Status);
    }

    [Fact]
    public void SL_check_before_window_and_when_downloaded()
    {
        // До окна попыток не просим; следующая — утром дня, когда окно откроется (старт через 5 дней → через 2 дня).
        var before = Sl(Comp(5), Utc(10));
        Assert.Equal(Statuses.Waiting, before.Status);
        Assert.Equal(new InboxCheckDto(0, 0, null, new DateTimeOffset(2026, 12, 20, 6, 0, 0, Il)), before.Check);

        // Лист уже есть — блока check нет.
        Assert.Null(Sl(Comp(2, entries: 300), Utc(10)).Check);
        Assert.Null(Sl(Comp(2, folder: [StartListAll]), Utc(10)).Check);

        var json = JsonSerializer.Serialize(Sl(Comp(2), Utc(10)), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"check\":{\"checksPerDay\":2,\"attemptsToday\":0,\"lastCheckedAt\":null,\"nextCheckAt\":null}", json);
        Assert.DoesNotContain("\"check\"", JsonSerializer.Serialize(Sl(Comp(2, entries: 300), Utc(10)), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    /// <summary>Лист занесён вчера; старт через <paramref name="startOffset"/> дней, длится <paramref name="days"/>.</summary>
    private static InboxStatusFacts Seeded(int startOffset, int days = 1) =>
        Comp(startOffset, entries: 3132, pullStatus: "ok", folder: [StartListAll]) with
        {
            End = Today.AddDays(startOffset + days - 1), LastPullAt = Utc(8).AddDays(-1),
        };

    [Theory]
    [InlineData(2, 5, false)]  // за 2 дня — рано
    [InlineData(1, 5, true)]   // канун
    [InlineData(0, 5, true)]   // первый день
    [InlineData(-4, 5, true)]  // последний день
    [InlineData(-5, 5, false)] // закончилось
    public void SL_is_asked_again_from_the_eve_to_the_last_day(int startOffset, int days, bool again)
    {
        var sl = Sl(Seeded(startOffset, days), Utc(10));
        Assert.Equal(again ? Statuses.Redownload : Statuses.Downloaded, sl.Status);
        Assert.Equal(again ? new InboxCheckDto(1, 0, null, null) : null, sl.Check);
    }

    [Fact]
    public void SL_refresh_is_once_a_day_and_not_before_morning()
    {
        // 05:59 по Израилю — ещё рано, 06:00 — пора.
        Assert.Equal(Statuses.Downloaded, Sl(Seeded(0), Utc(3, 59)).Status);
        Assert.Equal(Statuses.Redownload, Sl(Seeded(0), Utc(4)).Status);

        // Сегодня уже занесён или уже пробовали — до завтра не просим; вчерашняя попытка не мешает.
        Assert.Equal(Statuses.Downloaded, Sl(Seeded(0) with { LastPullAt = Utc(7) }, Utc(20)).Status);
        var at = new DateTimeOffset(2026, 12, 18, 9, 0, 0, Il);
        Assert.Equal(Statuses.Downloaded, Sl(Seeded(0) with { StartListAttempts = new InboxAttempts(at, Today, 1) }, Utc(20)).Status);
        Assert.Equal(Statuses.Redownload,
            Sl(Seeded(0) with { StartListAttempts = new InboxAttempts(at.AddDays(-1), Today.AddDays(-1), 1) }, Utc(10)).Status);

        // Сегодняшний забор сорвался — свежего листа нет, просим.
        Assert.Equal(Statuses.Redownload, Sl(Seeded(0) with { LastPullStatus = "error", LastPullAt = Utc(7) }, Utc(10)).Status);
        // Лист в папке, но ещё не занесён — ждём занесения, а не качаем второй раз.
        Assert.Equal(Statuses.Downloaded, Sl(Comp(0, folder: [StartListAll]), Utc(10)).Status);
    }

    [Fact]
    public void SL_is_asked_once_more_from_16_when_evening_finals_are_missing()
    {
        // 18.12, зима: 16:00 по Израилю = 14:00 UTC. Утром лист скачан и занесён, финалов в нём нет.
        var morning = new DateTimeOffset(2026, 12, 18, 10, 30, 0, Il);
        var f = Seeded(0, 5) with
        {
            LastPullAt = morning.UtcDateTime, StartListAttempts = new InboxAttempts(morning, Today, 1),
            FinalsPendingDays = new HashSet<DateOnly> { Today },
        };
        Assert.Equal(Statuses.Downloaded, Sl(f, Utc(13, 59)).Status);
        var due = Sl(f, Utc(14));
        Assert.Equal(Statuses.Redownload, due.Status);
        Assert.Equal(new InboxCheckDto(2, 1, morning, null), due.Check);
        Assert.Contains("вечерние финалы", InboxStatusRules.BuildAll([f], Today, Utc(14)).Tasks
            .Single(t => t.Id == "comp16923.SL_ALL").What);

        // Попытка или занесение после 16:00 просьбу снимают; сорванный забор — нет.
        var evening = new DateTimeOffset(2026, 12, 18, 16, 5, 0, Il);
        Assert.Equal(Statuses.Downloaded, Sl(f with { StartListAttempts = new InboxAttempts(evening, Today, 2) }, Utc(15)).Status);
        Assert.Equal(Statuses.Downloaded, Sl(f with { LastPullAt = evening.UtcDateTime }, Utc(15)).Status);
        Assert.Equal(Statuses.Redownload, Sl(f with { LastPullStatus = "error", LastPullAt = evening.UtcDateTime }, Utc(15)).Status);

        // Финалы уже в листе или ждём их в другой день — второй раз не просим.
        Assert.Equal(Statuses.Downloaded, Sl(f with { FinalsPendingDays = new HashSet<DateOnly>() }, Utc(14)).Status);
        Assert.Equal(Statuses.Downloaded, Sl(f with { FinalsPendingDays = new HashSet<DateOnly> { Today.AddDays(1) } }, Utc(14)).Status);
    }

    [Fact]
    public void SL_refresh_stops_when_results_are_in_or_cancelled()
    {
        Assert.Equal(Statuses.Downloaded, Sl(Seeded(0) with { ProtocolPulled = true }, Utc(10)).Status);
        Assert.Equal(Statuses.Redownload, Sl(Seeded(0, 5) with { ProtocolPulled = true, ProtocolPartial = true }, Utc(10)).Status);
        Assert.Equal(Statuses.Downloaded, Sl(Seeded(0) with { Cancelled = true }, Utc(10)).Status);
    }

    [Fact]
    public void SL_refresh_task_says_why()
    {
        string What(InboxStatusFacts f) => InboxStatusRules.BuildAll([f], Today, Utc(10)).Tasks
            .Single(t => t.Id == "comp16923.SL_ALL").What;

        Assert.Contains("посев могли поменять", What(Seeded(0)));
        Assert.DoesNotContain("неполный", What(Seeded(0)));
        Assert.Contains("прежний неполный", What(Seeded(0) with { LastPullStatus = "partial" }));
    }

    [Fact]
    public void First_tasks_setting_lifts_only_listed_and_existing()
    {
        InboxTaskDto Page(string id) => new(id, "heat_grid", 0, "", "", "", null, null, Statuses.ToDownload, null, null);
        string[] Ids(string? first) => InboxStatusRules.BuildAll([Comp(0, regulation: true)], Today, Utc(10),
            pages: [Page("grid1"), Page("grid2")], firstTasks: first).Tasks.Select(t => t.Priority + " " + t.Id).ToArray();

        var usual = Ids(null);
        Assert.EndsWith("grid1", usual[^2]);
        Assert.EndsWith("grid2", usual[^1]);
        Assert.True(usual.Length > 2);
        Assert.Equal(usual, Ids(""));
        Assert.Equal(usual, Ids("grid99"));
        var pinned = Ids("GRID2");
        Assert.Equal("1 grid2", pinned[0]);
        Assert.Equal(usual.Where(x => !x.EndsWith("grid2")).Select(x => x[x.IndexOf(' ')..]), pinned[1..].Select(x => x[x.IndexOf(' ')..]));
    }
}
