using System.Net;
using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Проба темпа :2053 (<see cref="Loglig2053Rows.RateProbe"/>, задача loglig-2053-probe): мимо выключателей и потолка, но
/// не мимо «закрыт до»; счётчик — своим видом, в счёт дня не входит. Остальных обход не касается. Сеть фейковая.
/// </summary>
public partial class OutboundPaceTests
{
    private const string Root2053 = "https://loglig.com:2053/";

    private static IDisposable RateProbe() => Loglig2053Purpose.Begin(Loglig2053Rows.RateProbe);

    [Fact]
    public async Task RateProbe_идёт_при_выключенных_выключателях_и_нулевом_потолке()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(OutboundPaceRules.Loglig2053ManualKey, "false");
        kit.Settings.Update(OutboundPaceRules.Loglig2053JobsKey, "false");
        kit.Settings.Update(Loglig2053BudgetRules.CapL1Key, "0");

        using (BackgroundJobScope.Begin(JobNames.Loglig2053Probe))
        using (RateProbe())
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync(Root2053)).StatusCode);
        using (RateProbe())
            await kit.Client.GetAsync(Root2053);   // и из ручной работы

        Assert.Equal(2, kit.Network.Calls);
        Assert.Equal(0, kit.Budget.UsedToday);   // место в счёте дня не заняла
        var rows = await kit.FlushAsync();
        Assert.All(rows, r => Assert.Equal(Loglig2053Rows.RateProbe, r.Kind));
        Assert.Equal(2, rows.Sum(r => r.Requests));
        Assert.Equal(0, rows.Sum(r => r.CapRefused));
    }

    [Fact]
    public async Task RateProbe_при_полном_потолке_идёт_а_остальные_по_прежнему_режутся()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(Loglig2053BudgetRules.CapL1Key, "1");
        await kit.Client.GetAsync(Sl);   // потолок дня исчерпан

        using (RateProbe())
            await kit.Client.GetAsync(Root2053);
        var cut = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        Assert.Equal(HttpStatusCode.TooManyRequests, cut.StatusCode);
        Assert.Equal(2, kit.Network.Calls);
        Assert.Equal(1, kit.Budget.UsedToday);
    }

    [Fact]
    public async Task Выключатели_для_остальных_целей_не_ослаблены()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(OutboundPaceRules.Loglig2053ManualKey, "false");
        kit.Settings.Update(OutboundPaceRules.Loglig2053JobsKey, "false");

        await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Root2053));
        using (Loglig2053Purpose.Begin(Loglig2053Rows.Probe))   // проба «есть ли промежуточные» — другая цель
            await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Root2053));
        using (BackgroundJobScope.Begin(JobNames.Loglig2053Probe))   // имя задачи само по себе пропуском не служит
            await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Root2053));

        Assert.Equal(0, kit.Network.Calls);
    }

    [Fact]
    public async Task RateProbe_в_закрыто_до_не_уходит()
    {
        var kit = new Loglig2053TestKit();
        kit.Gate.Block("loglig.com:2053", TimeSpan.FromHours(12));

        using (RateProbe())
        {
            var ex = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Root2053));
            Assert.Contains("остановлены до", ex.Message);
        }
        Assert.Equal(0, kit.Network.Calls);

        // Срок из базы (П1) — тоже: перезапуск процесса пробе дверь не открывает.
        var restarted = new Loglig2053TestKit();
        restarted.Blocks.Row = new Swimm.Domain.Entities.Loglig2053Block
            { Process = "prod", Until = restarted.Clock.Now().AddHours(5), SetAt = restarted.Clock.Now() };
        using (RateProbe())
            await Assert.ThrowsAsync<HttpRequestException>(() => restarted.Client.GetAsync(Root2053));
        Assert.Equal(0, restarted.Network.Calls);
    }

    [Fact]
    public async Task RateProbe_429_закрывает_по_Retry_After_и_считается()
    {
        var kit = new Loglig2053TestKit();
        kit.Network.Status = HttpStatusCode.TooManyRequests;
        kit.Network.RetryAfter = TimeSpan.FromSeconds(45182);

        using (RateProbe())
            Assert.Equal(HttpStatusCode.TooManyRequests, (await kit.Client.GetAsync(Root2053)).StatusCode);

        Assert.Equal(kit.Clock.Now().AddSeconds(45182), kit.Gate.BlockedUntil("loglig.com:2053"));
        Assert.NotNull(kit.Blocks.Row);   // «закрыт до» записан в базу, как у всех
        var row = Assert.Single(await kit.FlushAsync());
        Assert.Equal((Loglig2053Rows.RateProbe, 1, 1), (row.Kind, row.Requests, row.Refused429));
    }

    [Fact]
    public async Task Счёт_дня_из_базы_пробу_темпа_не_считает()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(Loglig2053BudgetRules.CapL1Key, "2");
        kit.Counts.ByKind = new Dictionary<string, int> { [Loglig2053Rows.RateProbe] = 50, ["sl"] = 1 };

        await kit.Client.GetAsync(Sl);   // 1 из базы + этот = 2 — проходит
        Assert.Equal(2, kit.Budget.UsedToday);
        await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
    }

    // ── «Только пробе» (Loglig2053ProbeOnly, 16.12.2026) ──────────────────────────────────────────────

    [Fact]
    public async Task ProbeOnly_закрывает_2053_всем_кроме_пробы_даже_при_включённых_выключателях()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(OutboundPaceRules.Loglig2053ManualKey, "true");
        kit.Settings.Update(OutboundPaceRules.Loglig2053JobsKey, "true");
        kit.Settings.Update(OutboundPaceRules.Loglig2053ProbeOnlyKey, "true");

        var manual = await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        Assert.Equal(HttpStatusCode.TooManyRequests, manual.StatusCode);   // тот же отказ, что у выключателя
        Assert.Contains(OutboundPaceRules.Loglig2053ProbeOnlyKey, manual.Message);
        using (BackgroundJobScope.Begin(JobNames.StartList))
            await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        using (BackgroundJobScope.Begin(JobNames.Loglig2053Probe))   // имя задачи — не пропуск, нужна пометка цели
            await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Root2053));
        using (Loglig2053Purpose.Begin(Loglig2053Rows.Probe))
            await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Card));
        Assert.Equal(0, kit.Network.Calls);
        Assert.Empty(await kit.FlushAsync());   // до потолка не дошли — даже CapRefused нет

        using (BackgroundJobScope.Begin(JobNames.Loglig2053Probe))
        using (RateProbe())
            await kit.Client.GetAsync(Root2053);
        Assert.Equal(1, kit.Network.Calls);
    }

    [Fact]
    public async Task ProbeOnly_другие_адреса_не_задевает()
    {
        var kit = new Loglig2053TestKit();
        kit.Settings.Update(OutboundPaceRules.Loglig2053ProbeOnlyKey, "true");

        await kit.Client.GetAsync("https://loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId=1");
        await kit.Client.GetAsync("https://isr.org.il/comp.asp?compID=1");
        await kit.Client.GetAsync("https://example.com/");
        Assert.Equal(3, kit.Network.Calls);
    }

    [Fact]
    public void Allowed_и_текст_пропуска_учитывают_ProbeOnly()
    {
        var kit = new Loglig2053TestKit();
        Assert.True(OutboundPaceRules.Loglig2053Allowed(kit.Settings));

        kit.Settings.Update(OutboundPaceRules.Loglig2053ProbeOnlyKey, "true");
        Assert.False(OutboundPaceRules.Loglig2053Allowed(kit.Settings));
        Assert.Equal("пропущено — loglig.com:2053 разрешён только пробе (Loglig2053ProbeOnly)",
            OutboundPaceRules.Loglig2053SkippedText(kit.Settings));
        using (BackgroundJobScope.Begin(JobNames.ResultsAuto))
            Assert.False(OutboundPaceRules.Loglig2053Allowed(kit.Settings));
        using (RateProbe())
            Assert.True(OutboundPaceRules.Loglig2053Allowed(kit.Settings));

        // Выключено «только пробе» — текст снова про выключатель.
        kit.Settings.Update(OutboundPaceRules.Loglig2053ProbeOnlyKey, "false");
        kit.Settings.Update(OutboundPaceRules.Loglig2053ManualKey, "false");
        Assert.Equal("пропущено — loglig.com:2053 выключен (Loglig2053ManualEnabled)",
            OutboundPaceRules.Loglig2053SkippedText(kit.Settings));
        Assert.Equal(OutboundPaceRules.Loglig2053ManualKey,
            OutboundPaceRules.Loglig2053ClosedBy(kit.Settings, currentJob: null, purpose: null));
        Assert.Null(OutboundPaceRules.Loglig2053ClosedBy(kit.Settings, currentJob: null, purpose: Loglig2053Rows.RateProbe));
    }

    [Fact]
    public void Ночь_пишет_причину_ProbeOnly()
    {
        Assert.Equal("пропущено — loglig.com:2053 разрешён только пробе (Loglig2053ProbeOnly)",
            LogligNightRules.NotRunning(2, false, null, "пропущено — loglig.com:2053 разрешён только пробе (Loglig2053ProbeOnly)"));
    }

    [Fact]
    public void Вид_пробы_темпа_по_пометке_и_вне_таблицы()
    {
        Assert.Equal(Loglig2053Rows.RateProbe, Loglig2053Rows.Of(new Uri(Root2053), Loglig2053Rows.RateProbe));
        Assert.Null(Loglig2053Rows.Of(new Uri("https://loglig.com/"), Loglig2053Rows.RateProbe));
        Assert.Null(Loglig2053Rows.Find(Loglig2053Rows.RateProbe));
        Assert.DoesNotContain(Loglig2053Rows.All, r => r.Key == Loglig2053Rows.RateProbe);
        Assert.True(Loglig2053Rows.RateProbe.Length <= 16);
    }

    [Fact]
    public async Task Замер_блока_мимо_закрыто_до_только_проба_с_пометкой_замера()
    {
        var kit = new Loglig2053TestKit();
        var until = kit.Gate.Block("loglig.com:2053", TimeSpan.FromHours(10));

        // Проба без пометки замера — закрыта, как все.
        using (RateProbe())
            Assert.Equal(HttpStatusCode.TooManyRequests,
                (await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Root2053))).StatusCode);
        // Пометка замера без цели rate-probe — не пропуск: другая цель закрыта.
        using (Loglig2053ProbeBlockPass.Begin())
        using (Loglig2053Purpose.Begin(Loglig2053Rows.StartList))
            await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Root2053));
        using (Loglig2053ProbeBlockPass.Begin())
            await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
        Assert.Equal(0, kit.Network.Calls);

        // Обе пометки — запрос уходит; срок «закрыт до» остаётся.
        using (Loglig2053ProbeBlockPass.Begin())
        using (RateProbe())
            Assert.Equal(HttpStatusCode.OK, (await kit.Client.GetAsync(Root2053)).StatusCode);
        Assert.Equal(1, kit.Network.Calls);
        Assert.Equal(until, kit.Gate.BlockedUntil("loglig.com:2053"));
        Assert.False(Loglig2053ProbeBlockPass.Active);   // пометка снята по выходу из области
        await Assert.ThrowsAsync<HttpRequestException>(() => kit.Client.GetAsync(Sl));
    }
}
