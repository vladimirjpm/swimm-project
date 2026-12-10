using System.Net;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Обработчик очереди и дневной потолок loglig.com:2053 (docs/plans/loglig-week-budget-plan.md §2, §3, §12), П1 —
/// срок остановки из Retry-After в базе (§5). Сеть — фейковая (<see cref="KitNetwork"/>).
/// </summary>
public partial class OutboundPaceTests
{
    private const string Sl = "https://loglig.com:2053/LeagueTable/StartList/1";
    private const string Card = "https://loglig.com:2053/Players/Details/7";

    [Fact]
    public async Task Budget_Level1_31stRequest_NotSent_CountedAsCapRefused()
    {
        var kit = new Loglig2053TestKit();
        for (var i = 0; i < 30; i++) await kit.Client.GetAsync(Sl);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
        Assert.Contains("30 из 30, уровень 1", ex.Message);
        Assert.Contains(Loglig2053BudgetRules.CapL1Key, ex.Message);
        Assert.Equal(30, kit.Network.Calls);

        var row = Assert.Single(await kit.FlushAsync());
        Assert.Equal((30, 0, 1, 30), (row.Requests, row.Refused429, row.CapRefused, row.Cap));
    }

    [Fact]
    public async Task Table_BackgroundKindWithZeroIsNotSent_ManualIs_AndQuotaIsPerKind()
    {
        const string heat = "https://loglig.com:2053/LeagueTable/AthleticsDisciplineResults/5";
        var kit = new Loglig2053TestKit();

        // Уровень 1, фон: страницы заплывов и шкала в таблице — 0.
        using (BackgroundJobScope.Begin(JobNames.ResultsAuto))
        {
            var off = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(heat));
            Assert.Contains("выключен", off.Message);
            using (Loglig2053Purpose.Begin(Loglig2053Rows.Scale))
                await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(heat));
        }
        Assert.Equal(0, kit.Network.Calls);

        // Ручную работу числа таблицы не держат.
        await kit.Client.GetAsync(heat);
        Assert.Equal(1, kit.Network.Calls);

        // Число вида — своё: шкале дали 2 в день, третий запрос фона не уходит, а старт-лист идёт.
        kit.Settings.Update(Loglig2053Table.SettingKey, "scale=9:2/12/12");
        using (BackgroundJobScope.Begin(JobNames.ResultsAuto))
        {
            using (Loglig2053Purpose.Begin(Loglig2053Rows.Scale))
            {
                await kit.Client.GetAsync(heat);
                await kit.Client.GetAsync(heat);
                var full = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(heat));
                Assert.Contains("2 из 2", full.Message);
            }
            await kit.Client.GetAsync(Sl);
        }
        Assert.Equal(4, kit.Network.Calls);

        var rows = await kit.FlushAsync();
        Assert.Equal(2, rows.Single(r => r.Kind == Loglig2053Rows.Scale && r.Requests > 0).Requests);
        Assert.Equal(2, rows.Where(r => r.Kind == Loglig2053Rows.Scale).Sum(r => r.CapRefused));
    }

    [Fact]
    public async Task Budget_OtherAddresses_NotCountedNotCut()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(Loglig2053BudgetRules.CapL1Key, "0");

        await kit.Client.GetAsync("https://isr.org.il/comp.asp?compID=1");
        await kit.Client.GetAsync("https://loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId=1");
        await kit.Client.GetAsync("https://loglig.com:443/x");

        Assert.Equal(3, kit.Network.Calls);
        Assert.Empty(await kit.FlushAsync());
        Assert.Equal(0, kit.Budget.UsedToday);
    }

    /// <summary>Порядок проверок: выключатель → стоп после 429 → потолок; не ушедшее в сеть не считается.</summary>
    [Fact]
    public async Task Budget_SwitchAndBlockGoFirst_AndAreNotCounted()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(Loglig2053BudgetRules.CapL1Key, "0");

        kit.Settings.Update(OutboundPaceRules.Loglig2053ManualKey, "false");
        var off = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        Assert.Contains(OutboundPaceRules.Loglig2053ManualKey, off.Message);

        kit.Settings.Update(OutboundPaceRules.Loglig2053ManualKey, "true");
        kit.Gate.Block("loglig.com:2053", TimeSpan.FromHours(1));
        var blocked = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        Assert.Contains("остановлены до", blocked.Message);

        Assert.Equal(0, kit.Network.Calls);
        Assert.Empty(await kit.FlushAsync());   // даже CapRefused нет: до потолка не дошли
    }

    [Fact]
    public async Task Budget_429IsCounted()
    {
        var kit = new Loglig2053TestKit();
        kit.Network.Status = HttpStatusCode.TooManyRequests;

        var response = await kit.Client.GetAsync(Sl);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        var row = Assert.Single(await kit.FlushAsync());
        Assert.Equal((1, 1, 0), (row.Requests, row.Refused429, row.CapRefused));
        Assert.Equal(1, kit.Budget.UsedToday);
    }

    /// <summary>Отметка несёт сутки по Израилю (22:30 UTC = 00:30 следующего дня), процесс, задачу, вид и уровень.</summary>
    [Fact]
    public async Task Budget_MarkCarriesIsraelDayProcessJobKindLevel()
    {
        var kit = new Loglig2053TestKit(new DateTimeOffset(2026, 12, 10, 22, 30, 0, TimeSpan.Zero), Loglig2053Process.ProdAdmin);
        kit.Settings.Update(LogligLevels.SettingKey, "2");

        using (BackgroundJobScope.Begin(JobNames.StartList))
            await kit.Client.GetAsync(Card);
        await kit.Client.GetAsync(Sl);

        var rows = (await kit.FlushAsync()).OrderBy(r => r.Job).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal((new DateOnly(2026, 12, 11), "prodadmin", "", "sl", 2, 60),
            (rows[0].Day, rows[0].Process, rows[0].Job, rows[0].Kind, rows[0].Level, rows[0].Cap));
        Assert.Equal((JobNames.StartList, "other"), (rows[1].Job, rows[1].Kind));   // карточка без пометки цели — «прочее» таблицы видов
    }

    [Fact]
    public async Task Budget_OptionalGetsOnlyWhatPullsDoNotNeed()
    {
        var kit = new Loglig2053TestKit(runsPulls: true, reserve: new FixedReserve(28));

        await kit.Client.GetAsync(Card);                                   // ушло 0 + резерв 28 < 30
        await kit.Client.GetAsync(Card);                                   // 1 + 28 < 30
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Card));
        Assert.Contains("оставлен заборам (ушло 2, заборам 28, потолок 30)", ex.Message);

        await kit.Client.GetAsync(Sl);                                     // обязательный идёт
        Assert.Equal(3, kit.Network.Calls);
    }

    [Fact]
    public async Task Budget_NoPullsInProcess_ReserveIgnored()
    {
        var kit = new Loglig2053TestKit(runsPulls: false, reserve: new FixedReserve(30));
        await kit.Client.GetAsync(Card);
        Assert.Equal(1, kit.Network.Calls);
    }

    // ── П1: Retry-After для :2053 ───────────────────────────────────────────

    [Fact]
    public async Task RetryAfter_2053_LongHeader_BlocksAndIsSaved()
    {
        var kit = new Loglig2053TestKit();
        kit.Network.Status = HttpStatusCode.TooManyRequests;
        kit.Network.RetryAfter = TimeSpan.FromDays(5);

        await kit.Client.GetAsync(Sl);

        var until = kit.Clock.Now() + TimeSpan.FromDays(5);
        Assert.Equal(until, kit.Gate.BlockedUntil("loglig.com:2053"));
        Assert.Equal((Loglig2053Process.Prod, until, "432000"),
            (kit.Blocks.Row!.Process, kit.Blocks.Row.Until, kit.Blocks.Row.RetryAfterRaw));

        kit.Clock.Advance(TimeSpan.FromDays(4));                            // 180 минут давно прошли — всё ещё закрыто
        kit.Network.Status = HttpStatusCode.OK;
        await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        Assert.Equal(1, kit.Network.Calls);
    }

    [Fact]
    public async Task RetryAfter_2053_Date_Honoured()
    {
        var kit = new Loglig2053TestKit();
        kit.Network.Status = HttpStatusCode.TooManyRequests;
        kit.Network.RetryAfterDate = kit.Clock.GetUtcNow().AddDays(2);

        await kit.Client.GetAsync(Sl);

        Assert.Equal(kit.Clock.Now().AddDays(2), kit.Gate.BlockedUntil("loglig.com:2053"));
    }

    /// <summary>Другие адреса Retry-After не слушают и в базу не пишутся — как до П1.</summary>
    [Fact]
    public async Task RetryAfter_OtherHost_StaysBlockPauseMinutes()
    {
        var kit = new Loglig2053TestKit();
        kit.Network.Status = HttpStatusCode.TooManyRequests;
        kit.Network.RetryAfter = TimeSpan.FromDays(5);

        await kit.Client.GetAsync("https://loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId=1");

        Assert.Equal(kit.Clock.Now().AddMinutes(OutboundPaceRules.DefaultBlockPauseMinutes), kit.Gate.BlockedUntil("loglig.com"));
        Assert.Null(kit.Blocks.Row);
    }

    /// <summary>После «перезапуска» процесс читает свою строку и до срока на :2053 не ходит; истёкшая — не мешает.</summary>
    [Fact]
    public async Task RetryAfter_BlockFromDatabase_RestoredOnStart()
    {
        var kit = new Loglig2053TestKit();
        kit.Blocks.Row = new Loglig2053Block
        {
            Process = Loglig2053Process.Prod, Until = kit.Clock.Now().AddDays(2), RetryAfterRaw = "172800",
            SetAt = kit.Clock.Now().AddHours(-1),
        };

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
        Assert.Equal(0, kit.Network.Calls);
        Assert.StartsWith("172800", kit.Gate.LastRetryAfter["loglig.com:2053"]);

        await kit.Client.GetAsync("https://isr.org.il/comp.asp?compID=1");  // другие адреса — идут
        Assert.Equal(1, kit.Network.Calls);

        kit.Clock.Advance(TimeSpan.FromDays(2) + TimeSpan.FromMinutes(1));  // открылось само
        await kit.Client.GetAsync(Sl);
        Assert.Equal(2, kit.Network.Calls);
        Assert.Equal(1, kit.Blocks.Loads);                                   // читается один раз
    }

    [Fact]
    public async Task RetryAfter_ForeignProcessRow_Ignored_DbFailure_DoesNotBreakRequest()
    {
        var kit = new Loglig2053TestKit();
        kit.Blocks.Row = new Loglig2053Block { Process = Loglig2053Process.ProdAdmin, Until = kit.Clock.Now().AddDays(2) };
        await kit.Client.GetAsync(Sl);                                       // чужой процесс — свой запрет
        Assert.Equal(1, kit.Network.Calls);

        var broken = new Loglig2053TestKit();
        broken.Blocks.Fail = true;
        broken.Network.Status = HttpStatusCode.TooManyRequests;
        var response = await broken.Client.GetAsync(Sl);                     // чтение и запись упали — запрос цел
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.NotNull(broken.Gate.BlockedUntil("loglig.com:2053"));          // остановка в памяти всё равно стоит
    }

    // ── Этап 2а: проба «есть ли промежуточные» ──────────────────────────────

    private const string SplitPdf = "https://loglig.com:2053/LeagueTable/ExportSwimmingDisciplineResults/1";

    [Fact]
    public async Task Probe_PdfUnderProbePurpose_CountedAsProbeKind_WithoutPurposeIsSplits()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(LogligLevels.SettingKey, "2");

        using (BackgroundJobScope.Begin(JobNames.ResultsAuto))
        {
            using (Loglig2053Purpose.Begin(Loglig2053Rows.Probe))
                await kit.Client.PostAsync(SplitPdf, new StringContent(""));
            // Без пометки тот же адрес — вид «промежуточные», на уровне 2 его число 0.
            await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.PostAsync(SplitPdf, new StringContent("")));
        }

        var rows = await kit.FlushAsync();
        Assert.Equal(1, rows.Single(r => r.Kind == Loglig2053Rows.Probe).Requests);
    }

    [Fact]
    public async Task Probe_Level1_BackgroundRefused_AsKindOff()
    {
        var kit = new Loglig2053TestKit();
        using (BackgroundJobScope.Begin(JobNames.ResultsAuto))
        using (Loglig2053Purpose.Begin(Loglig2053Rows.Probe))
        {
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.PostAsync(SplitPdf, new StringContent("")));
            Assert.Contains("выключен", ex.Message);
        }
        Assert.Equal(0, kit.Network.Calls);
    }

    [Fact]
    public async Task Probe_Level2_IsMandatoryPull_ReserveDoesNotCutIt()
    {
        var kit = new Loglig2053TestKit(runsPulls: true, reserve: new FixedReserve(60));
        kit.Settings.Update(LogligLevels.SettingKey, "2");
        using (BackgroundJobScope.Begin(JobNames.ResultsAuto))
        using (Loglig2053Purpose.Begin(Loglig2053Rows.Probe))
            await kit.Client.PostAsync(SplitPdf, new StringContent(""));
        Assert.Equal(1, kit.Network.Calls);
    }

    // ── Этап 2б: ночная очередь ─────────────────────────────────────────────

    private const string Grid = "https://loglig.com:2053/LeagueTable/AthleticsDisciplines/9453?dateFilter=x";

    [Fact]
    public async Task Night_CardUnderClubNew_IsClubNew_GridUnderHeatPages_IsNotProgramme()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(LogligLevels.SettingKey, "2");

        using (BackgroundJobScope.Begin(JobNames.LogligRowsNight))
        {
            using (Loglig2053Purpose.Begin(Loglig2053Rows.ClubNew))
                await kit.Client.GetAsync(Card);
            using (Loglig2053Purpose.Begin(Loglig2053Rows.HeatPages))
                await kit.Client.GetAsync(Grid);
        }

        var rows = await kit.FlushAsync();
        Assert.Equal(1, rows.Single(r => r.Kind == Loglig2053Rows.ClubNew).Requests);
        Assert.Equal(1, rows.Single(r => r.Kind == Loglig2053Rows.HeatPages).Requests);
        Assert.DoesNotContain(rows, r => r.Kind == Loglig2053Rows.Programme);
    }

    /// <summary>Отказ потолка и ответ 429 — отметка «стоп ночи» внутри наблюдения; без наблюдения ничего не отмечается.</summary>
    [Fact]
    public async Task Night_RefusalAnd429_NoteStop()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(LogligLevels.SettingKey, "2");
        using (BackgroundJobScope.Begin(JobNames.LogligRowsNight))
        using (Loglig2053Purpose.Begin(Loglig2053Rows.ClubNew))
        {
            using (Loglig2053Stop.Watch())
            {
                await kit.Client.GetAsync(Card);
                await kit.Client.GetAsync(Card);
                Assert.False(Loglig2053Stop.Requested);
                await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Card));   // число вида 2 выбрано
                Assert.True(Loglig2053Stop.Requested);
                Assert.Contains("club-new", Loglig2053Stop.Reason);
            }
            Assert.False(Loglig2053Stop.Requested);
        }

        var other = new Loglig2053TestKit();
        other.Network.Status = HttpStatusCode.TooManyRequests;
        using (Loglig2053Stop.Watch())
        {
            var response = await other.Client.GetAsync(Sl);
            Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
            Assert.Contains("429", Loglig2053Stop.Reason);
        }
    }
}
