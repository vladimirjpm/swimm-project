using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Замер блока и серия пробы темпа :2053 (16.12.2026): 429 → «всё ещё 429» → ответ не 429 с длиной блока, живой шаг
/// расписания, итоги строкой, карточка дашборда (замер идёт, «длился», последняя серия).
/// </summary>
public class Loglig2053ProbeBlockRulesTests
{
    // 16.12.2026 09:27 UTC = 11:27 по Израилю.
    private static readonly DateTime T0 = new(2026, 12, 16, 9, 27, 0, DateTimeKind.Utc);

    private static Loglig2053ProbeOutcome Step(Loglig2053ProbeOutcome? previous, Loglig2053ProbeAttempt attempt, DateTime at,
        bool measure = true) =>
        Loglig2053ProbeRules.Next(previous, attempt, at, "prod", 2, 5, measure);

    private static readonly Loglig2053ProbeAttempt Ok200 = new(Loglig2053ProbeRules.Ok, 200);
    private static readonly Loglig2053ProbeAttempt TooMany = new(Loglig2053ProbeRules.TooMany, 429, 45182);

    [Fact]
    public void Замер_429_всё_ещё_всё_ещё_ответ_длина_блока()
    {
        var before = Step(Step(null, Ok200, T0.AddHours(-6)), Ok200, T0.AddHours(-3));
        var opened = Step(before, TooMany, T0);
        Assert.Equal((Loglig2053ProbeRules.TooMany, 2), (opened.Status, opened.ProbesSinceLast429));
        Assert.Equal(new Loglig2053ProbeBlock(T0, 0, 45182), opened.Block);
        Assert.EndsWith("· дальше — замер блока · UA: none", Loglig2053ProbeRules.Summary(opened));

        var still1 = Step(opened, TooMany, T0.AddMinutes(15));
        var still2 = Step(still1, TooMany, T0.AddMinutes(30));
        Assert.Equal((Loglig2053ProbeRules.Still, 0, T0), (still2.Status, still2.ProbesSinceLast429, still2.Previous429AtUtc!.Value));
        Assert.Equal(new Loglig2053ProbeBlock(T0, 2, 45182), still2.Block);
        Assert.Equal("всё ещё 429 · блок длится ≥ 30 мин (проверка 2) · UA: none", Loglig2053ProbeRules.Summary(still2));
        Assert.Equal(DateOnly.FromDateTime(new DateTime(2026, 12, 16)), Loglig2053ProbeRules.SinceDay(still2));   // «с прошлого 429» — от открывшего

        var closed = Step(still2, Ok200, T0.AddMinutes(75));
        Assert.Equal((Loglig2053ProbeRules.Ok, 1), (closed.Status, closed.ProbesSinceLast429));
        Assert.Equal(new Loglig2053ProbeBlock(T0, 3, 45182, 75 * 60), closed.Block);
        Assert.False(Loglig2053ProbeBlockRules.IsMeasuring(closed));
        Assert.Equal("200 · блок длился ≤ 1 ч 15 мин (Retry-After обещал 12 ч 33 мин, проверок 3) · UA: none",
            Loglig2053ProbeRules.Summary(closed));

        // Дальше — обычная проба без замера.
        var next = Step(closed, Ok200, T0.AddHours(4));
        Assert.Null(next.Block);
        Assert.Equal(2, next.ProbesSinceLast429);
    }

    [Fact]
    public void Ответ_без_прошлого_429_замера_нет_и_сбой_замер_не_закрывает()
    {
        Assert.Null(Step(null, Ok200, T0).Block);

        var opened = Step(null, TooMany, T0);
        var failed = Step(opened, new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Error, ErrorMessage: "таймаут"), T0.AddMinutes(15));
        Assert.Equal(new Loglig2053ProbeBlock(T0, 0, 45182), failed.Block);
        Assert.True(Loglig2053ProbeBlockRules.IsMeasuring(failed));
        Assert.Equal("сбой: таймаут — ответа нет · замер блока идёт (проверок 0) · UA: none", Loglig2053ProbeRules.Summary(failed));
    }

    [Fact]
    public void Замер_выключен_повторный_429_это_новое_событие()
    {
        var first = Step(null, TooMany, T0, measure: false);
        Assert.Null(first.Block);
        var second = Step(first, TooMany, T0.AddHours(13), measure: false);
        Assert.Equal((Loglig2053ProbeRules.TooMany, T0), (second.Status, second.Previous429AtUtc!.Value));
        Assert.Null(second.Block);
    }

    [Fact]
    public void Шаг_расписания_живой()
    {
        var hours = TimeSpan.FromHours(3);
        var opened = Step(null, TooMany, T0);
        Assert.Equal(TimeSpan.FromMinutes(15), Loglig2053ProbeBlockRules.Interval(opened, hours, 15));
        Assert.Equal(hours, Loglig2053ProbeBlockRules.Interval(opened, hours, 0));            // замер выключен
        Assert.Equal(hours, Loglig2053ProbeBlockRules.Interval(null, hours, 15));
        Assert.Equal(hours, Loglig2053ProbeBlockRules.Interval(Step(opened, Ok200, T0.AddMinutes(15)), hours, 15));
    }

    [Fact]
    public void Серия_итоги_строкой()
    {
        var with429 = new Loglig2053ProbeOutcome("series", T0, "prod", 429, 3600, T0.AddHours(1),
            UserAgent: "neutral", Series: new Loglig2053ProbeSeries(23, 22, 23, 132, 6, 60, true));
        Assert.Equal("серия: 429 на 23-м запросе за 2 мин 12 с (шаг 6 с) · Retry-After 3600 с (до 16.12 12:27 IL) · серия выключена · UA: neutral",
            Loglig2053ProbeRules.Summary(with429));
        Assert.True(Loglig2053ProbeRules.Is429Event(with429));

        var clean = new Loglig2053ProbeOutcome("series", T0, "prod", 200,
            Series: new Loglig2053ProbeSeries(60, 60, null, 360, 6, 60, false));
        Assert.Equal("серия: 60 запросов без 429 за 6 мин (шаг 6 с, потолок 60) · серия НЕ выключена — выключите вручную · UA: none",
            Loglig2053ProbeRules.Summary(clean));
        Assert.False(Loglig2053ProbeRules.Is429Event(clean));

        var broken = new Loglig2053ProbeOutcome("series", T0, "prod", ErrorMessage: "таймаут",
            Series: new Loglig2053ProbeSeries(5, 4, null, 30, 6, 60, true));
        Assert.StartsWith("серия: сбой на 5-м запросе (таймаут) за 30 с (шаг 6 с) · серия выключена", Loglig2053ProbeRules.Summary(broken));
    }

    [Fact]
    public void Серия_с_429_открывает_замер_и_считает_подряд()
    {
        var prev = Step(null, Ok200, T0.AddHours(-3));
        var series = Step(prev, new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Series, 429, 3600,
            Series: new Loglig2053ProbeSeries(4, 3, 4, 18, 6, 60, true)), T0);
        Assert.Equal((4, T0), (series.ProbesSinceLast429, series.Block!.StartedAtUtc));
        Assert.Equal(0, Loglig2053ProbeRules.StreakBefore(series));
        Assert.Equal(T0, Loglig2053ProbeRules.Last429Before(series));
    }

    [Fact]
    public void Карточка_замер_идёт_длился_и_последняя_серия()
    {
        var older = Step(null, TooMany, T0.AddDays(-1));
        var olderClosed = Step(older, Ok200, T0.AddDays(-1).AddMinutes(45));
        var series = Step(olderClosed, new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Series, 200,
            Series: new Loglig2053ProbeSeries(10, 10, null, 60, 6, 10, true)), T0.AddHours(-3));
        var opened = Step(series, TooMany, T0);
        var still = Step(opened, TooMany, T0.AddMinutes(15));
        var runs = new[] { still, opened, series, olderClosed, older }.Select(Row).ToList();

        var card = Loglig2053ProbeRules.Card(new Loglig2053ProbeConfig(true, 3, 15, SeriesEnabled: false), still.AtUtc, still.AtUtc,
            runs, T0.AddMinutes(20));

        Assert.Equal((T0, 1), (card.MeasuringSince!.Value, card.MeasuringChecks));
        Assert.Equal(still.AtUtc.AddMinutes(15), card.NextDueAt);   // шаг замера, не 3 ч
        Assert.Equal(Loglig2053ProbeRules.Still, card.LastStatus);
        Assert.Equal(0, card.Streak);
        Assert.Equal(["идёт…", "≤ 45 мин"], card.Recent429.Select(r => r.LastedText));
        Assert.Equal((null, 45L * 60), (card.Recent429[0].LastedSeconds, card.Recent429[1].LastedSeconds!.Value));
        Assert.Equal((10, (int?)null, "1 мин"), (card.LastSeries!.Sent, card.LastSeries.First429At, card.LastSeries.DurationText));
        Assert.Equal((15, Loglig2053ProbeSettings.BlockCheckMinutesKey), (card.BlockCheckMinutes, card.BlockCheckKey));

        // Замер выключен — «длился» неизвестен, шаг обычный.
        var off = Loglig2053ProbeRules.Card(new Loglig2053ProbeConfig(true, 3, 0), still.AtUtc, still.AtUtc, runs, T0.AddMinutes(20));
        Assert.Null(off.MeasuringSince);
        Assert.Equal(still.AtUtc.AddHours(3), off.NextDueAt);
        Assert.Equal("—", off.Recent429[0].LastedText);
    }

    [Fact]
    public void Настройки_зажимы_и_настоящая_пауза()
    {
        Assert.Equal(6, Loglig2053ProbeSettings.EffectiveSeriesGapSeconds(6, 6000));
        Assert.Equal(7, Loglig2053ProbeSettings.EffectiveSeriesGapSeconds(6, 6500));   // общая пауза больше — она
        Assert.Equal(0, Loglig2053ProbeSettings.EffectiveSeriesGapSeconds(0, 0));
        Assert.False(Loglig2053ProbeSettings.IsValidSeriesMax(0));
        Assert.False(Loglig2053ProbeSettings.IsValidSeriesMax(301));
        Assert.True(Loglig2053ProbeSettings.IsValidBlockCheckMinutes(0));
        Assert.False(Loglig2053ProbeSettings.IsValidBlockCheckMinutes(-1));
    }

    private static Loglig2053ProbeRun Row(Loglig2053ProbeOutcome o) =>
        new(o.AtUtc, true, Loglig2053ProbeRules.Summary(o), null, Loglig2053ProbeRules.Serialize(o));
}
