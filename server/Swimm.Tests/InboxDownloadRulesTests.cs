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
            "start-list.pdf", Statuses.ToDownload), files[StartListAll]);
        Assert.Equal(new InboxFileDto(null, "takanon.pdf", Statuses.ToDownload), files[Regulation]);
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
}
