using Xunit;
using Swimm.Application.Mapping;

namespace Swimm.Tests;

/// <summary>Карточка «loglig» дашборда: раскладка счётчика, остаток, цвета (docs/plans/loglig-week-budget-plan.md §7).</summary>
public class LogligDayCardRulesTests
{
    // 10.12.2026 12:00 по Израилю.
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 12, 10);

    private static LogligDayCardCount Count(DateOnly day, string kind, int requests, string process = "prod", int level = 1,
        int cap = 30, int refused429 = 0, int capRefused = 0, int minute = 0) =>
        new(day, process, kind, level, requests, refused429, capRefused, cap, Now.AddMinutes(minute));

    private static LogligDaysForecast Forecast(params int[] slByDay) =>
        new(Now, slByDay.Select((sl, d) => new LogligDayForecastDay(Today.AddDays(d), new LogligMandatory(Sl: sl))).ToList());

    private static LogligDayCard Build(IReadOnlyList<LogligDayCardCount>? counts = null, LogligDaysForecast? forecast = null,
        bool noForecast = false, int cap = 30, string own = "prodadmin", string pull = "prod", bool jobs = true,
        IReadOnlyList<LogligDayCardBlock>? blocks = null, DateOnly? since = null) =>
        LogligDayCardRules.Build(new LogligDayCardInput(Now, 1, cap, own, pull, jobs,
            noForecast ? null : forecast ?? Forecast(0, 0, 0, 0, 0, 0, 0, 0), counts ?? [], blocks ?? [],
            since ?? Today.AddDays(-30)));

    [Fact]
    public void Usage_раскладывает_по_группам_видов()
    {
        var u = LogligDayCardRules.Usage(
        [
            Count(Today, "sl", 4), Count(Today, "regulation", 1), Count(Today, "standings", 1), Count(Today, "programme", 1),
            Count(Today, "import-card", 3), Count(Today, "club-new", 2), Count(Today, "splits", 5),
            Count(Today, "heat-pages", 2), Count(Today, "scale", 1), Count(Today, "other", 1, refused429: 1, capRefused: 2),
            Count(Today, "sl", 9, process: "prodadmin"), Count(Today.AddDays(-1), "sl", 7),
        ], Today, "prod", Today);

        Assert.Equal((4, 1, 1, 1, 0), (u.Sl, u.Regulation, u.Standings, u.Programme, u.Probe));
        Assert.Equal((5, 5, 4, 21), (u.Cards, u.Splits, u.Other, u.Total));
        Assert.Equal(7, u.Mandatory);
        Assert.Equal(9, u.Unused);
        Assert.Equal((1, 2), (u.Refused429, u.CapRefused));
        Assert.Equal("1", u.Levels);
    }

    /// <summary>Проба темпа (rate-probe) идёт мимо потолка: в раскладку, «всего» и «ост» не входит.</summary>
    [Fact]
    public void Usage_пробу_темпа_не_считает()
    {
        var u = LogligDayCardRules.Usage(
            [Count(Today, "sl", 4), Count(Today, Loglig2053Rows.RateProbe, 3, refused429: 1)], Today, "prod", Today);

        Assert.Equal((4, 0, 4, 26, 0), (u.Sl, u.Other, u.Total, u.Unused, u.Refused429));
    }

    [Fact]
    public void День_с_двумя_уровнями_показывает_переход_и_последний_потолок()
    {
        var u = LogligDayCardRules.Usage(
            [Count(Today, "sl", 3, level: 2, cap: 60, minute: 30), Count(Today, "sl", 2, level: 1, cap: 30, minute: 5)],
            Today, "prod", Today);

        Assert.Equal("1 → 2", u.Levels);
        Assert.Equal(60, u.Cap);
        Assert.Equal(55, u.Unused);
    }

    [Fact]
    public void День_без_запросов_прочерк_а_раньше_счётчика_нет_данных()
    {
        var since = Today.AddDays(-2);
        var quiet = LogligDayCardRules.Usage([], Today.AddDays(-1), "prod", since);
        var before = LogligDayCardRules.Usage([], Today.AddDays(-3), "prod", since);

        Assert.Equal(("—", false, (int?)null), (quiet.Levels, quiet.NoData, quiet.Cap));
        Assert.True(before.NoData);
        Assert.True(LogligDayCardRules.Usage([], Today, "prod", null).NoData);
    }

    [Fact]
    public void Сегодня_резерв_только_у_процесса_с_заборами()
    {
        var card = Build([Count(Today, "sl", 12), Count(Today, "other", 4, process: "prodadmin")], Forecast(9, 2));

        var prod = card.TodayByProcess.Single(t => t.Process == "prod");
        var admin = card.TodayByProcess.Single(t => t.Process == "prodadmin");
        Assert.Equal((true, 9, 9), (prod.RunsPulls, prod.Reserve, prod.Left));
        Assert.Equal((false, 0, 26), (admin.RunsPulls, admin.Reserve, admin.Left));
        Assert.Equal("Уровень 1 · сегодня 12 / 30 · заборам ещё 9 · остаток 9", card.Headline);
        Assert.Equal(LogligDayCardRules.Ok, card.Tone);
        Assert.Equal(9, card.ExpectedToday!.Total);
        Assert.Equal(["prod", "prodadmin"], card.TodayByProcess.Select(t => t.Process));
    }

    [Fact]
    public void Будущие_дни_потолок_минус_обязательные()
    {
        var card = Build(forecast: Forecast(0, 6, 24, 31));

        Assert.Equal([24, 6, -1], card.Future.Select(d => d.Left));
        Assert.Equal(Today.AddDays(1), card.Future[0].Day);
    }

    [Fact]
    public void Прошедшие_7_суток_по_дню_и_процессу_свежие_первыми()
    {
        var card = Build([Count(Today.AddDays(-1), "sl", 5)]);

        Assert.Equal(14, card.Past.Count);
        Assert.Equal((Today.AddDays(-1), "prod", 5), (card.Past[0].Day, card.Past[0].Process, card.Past[0].Total));
        Assert.Equal(Today.AddDays(-7), card.Past[^1].Day);
    }

    [Fact]
    public void Жёлтый_остаток_дня_ноль()
    {
        var card = Build([Count(Today, "sl", 20)], Forecast(10));
        Assert.Equal(LogligDayCardRules.Warn, card.Tone);
    }

    [Fact]
    public void Жёлтый_прогноз_от_80_процентов_потолка()
    {
        Assert.Equal(LogligDayCardRules.Warn, Build(forecast: Forecast(0, 0, 24)).Tone);
        Assert.Equal(LogligDayCardRules.Ok, Build(forecast: Forecast(0, 0, 23)).Tone);
    }

    [Fact]
    public void Красный_отказ_у_потолка_сегодня()
    {
        var card = Build([Count(Today, "import-card", 0, process: "prodadmin", capRefused: 1)]);
        Assert.Equal(LogligDayCardRules.Danger, card.Tone);
    }

    [Fact]
    public void Красный_обязательных_больше_потолка()
    {
        Assert.Equal(LogligDayCardRules.Danger, Build(forecast: Forecast(0, 31)).Tone);
        Assert.Equal(LogligDayCardRules.Danger, Build([Count(Today, "sl", 25)], Forecast(6)).Tone);
    }

    [Fact]
    public void Красный_закрыто_до_пока_срок_не_вышел()
    {
        var open = Build(blocks: [new LogligDayCardBlock("prod", Now.AddHours(-1))]);
        var closed = Build(blocks: [new LogligDayCardBlock("prod", Now.AddDays(5))]);

        Assert.Equal(LogligDayCardRules.Ok, open.Tone);
        Assert.Equal(LogligDayCardRules.Danger, closed.Tone);
        Assert.Contains("закрыт до 15.12", closed.Notes[0]);
        Assert.NotNull(closed.TodayByProcess[0].BlockedUntil);
    }

    [Fact]
    public void Прогноз_не_посчитался_резерв_равен_потолку()
    {
        var card = Build(noForecast: true);

        Assert.True(card.ForecastFailed);
        Assert.Null(card.ExpectedToday);
        Assert.Empty(card.Future);
        Assert.Equal((30, 0), (card.TodayByProcess[0].Reserve, card.TodayByProcess[0].Left));
        Assert.Equal(LogligDayCardRules.Warn, card.Tone);
    }

    [Fact]
    public void Выключатель_фона_пометка_без_смены_цвета()
    {
        var card = Build(jobs: false);

        Assert.Equal(LogligDayCardRules.Ok, card.Tone);
        Assert.Contains(":2053 выключен для фона", card.Headline);
        Assert.Single(card.Notes);
    }

    [Theory]
    [InlineData("prod", true, "prod")]
    [InlineData("prodadmin", false, "prod")]
    [InlineData("prodadmin", true, "prodadmin")]
    [InlineData("local", false, "local")]
    public void Процесс_заборов(string name, bool runsPulls, string expected) =>
        Assert.Equal(expected, LogligDayCardRules.PullProcessFor(new Loglig2053Process(name, runsPulls)));
}
