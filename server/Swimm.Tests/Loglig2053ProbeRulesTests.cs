using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>Проба темпа :2053 (задача loglig-2053-probe): счёт «подряд без 429», итоги строкой, время по Израилю, карточка.</summary>
public class Loglig2053ProbeRulesTests
{
    // 16.12.2026 15:00 UTC = 17:00 по Израилю (зима, UTC+2).
    private static readonly DateTime Now = new(2026, 12, 16, 15, 0, 0, DateTimeKind.Utc);

    private static Loglig2053ProbeOutcome Run(Loglig2053ProbeOutcome? previous, Loglig2053ProbeAttempt attempt,
        DateTime? at = null, int? today = 2, int? since = 5) =>
        Loglig2053ProbeRules.Next(previous, attempt, at ?? Now, "prod", today, since);

    private static readonly Loglig2053ProbeAttempt Ok200 = new(Loglig2053ProbeRules.Ok, 200);

    [Fact]
    public void Подряд_без_429_растёт_на_ok_и_не_двигается_на_blocked_и_error()
    {
        var first = Run(null, Ok200);
        Assert.Equal(1, first.ProbesSinceLast429);
        var second = Run(first, Ok200);
        Assert.Equal(2, second.ProbesSinceLast429);

        var blocked = Run(second, new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Blocked, BlockedUntilUtc: Now.AddHours(1)));
        var error = Run(blocked, new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Error, ErrorMessage: "timeout"));
        Assert.Equal((2, 2), (blocked.ProbesSinceLast429, error.ProbesSinceLast429));

        Assert.Equal(3, Run(error, Ok200).ProbesSinceLast429);
    }

    [Fact]
    public void На_429_счёт_до_него_а_после_429_с_нуля_и_помнит_время_429()
    {
        var ok = Run(Run(null, Ok200), Ok200);
        var tooMany = Run(ok, new Loglig2053ProbeAttempt(Loglig2053ProbeRules.TooMany, 429, 45182, Now.AddSeconds(45182)));
        Assert.Equal(2, tooMany.ProbesSinceLast429);
        Assert.Null(tooMany.Previous429AtUtc);
        Assert.Null(tooMany.RequestsSinceDay);   // 429 раньше не было — счёт с начала счётчика

        var later = Now.AddHours(13);
        var next = Run(tooMany, Ok200, at: later);
        Assert.Equal(1, next.ProbesSinceLast429);
        Assert.Equal(Now, next.Previous429AtUtc);
        Assert.Equal(new DateOnly(2026, 12, 16), next.RequestsSinceDay);   // сутки прошлого 429 по Израилю
        Assert.Equal(new DateOnly(2026, 12, 16), Loglig2053ProbeRules.SinceDay(next));
    }

    [Fact]
    public void Сутки_прошлого_429_по_Израилю_а_не_по_UTC()
    {
        // 16.12 22:30 UTC = 17.12 00:30 по Израилю.
        var late = Run(null, new Loglig2053ProbeAttempt(Loglig2053ProbeRules.TooMany, 429), at: new DateTime(2026, 12, 16, 22, 30, 0, DateTimeKind.Utc));
        Assert.Equal(new DateOnly(2026, 12, 17), Loglig2053ProbeRules.SinceDay(late));
    }

    [Fact]
    public void Итог_ok()
    {
        Assert.Equal("200 · проб подряд без 429: 7 · запросов процесса за сутки: 2 · UA: none",
            Loglig2053ProbeRules.Summary(new Loglig2053ProbeOutcome("ok", Now, "prod", 200, ProbesSinceLast429: 7, RequestsTodayProcess: 2)));
    }

    [Fact]
    public void Итог_429_с_Retry_After_и_сроком_по_Израилю()
    {
        var o = new Loglig2053ProbeOutcome("429", Now, "prod", 429, 45182, new DateTime(2026, 12, 16, 22, 0, 0, DateTimeKind.Utc),
            ProbesSinceLast429: 7, RequestsSinceLast429Process: 23, Previous429AtUtc: Now.AddDays(-2), UserAgent: "neutral");
        Assert.Equal("429 · Retry-After 45182 с (до 17.12 00:00 IL) · запросов с прошлого 429: 23 (проб 7) · дальше — ждём срока, запросов нет · UA: neutral",
            Loglig2053ProbeRules.Summary(o));
    }

    [Fact]
    public void Итог_429_без_Retry_After_и_без_прошлого_429()
    {
        var o = new Loglig2053ProbeOutcome("429", Now, "prod", 429, null, Now.AddMinutes(180), ProbesSinceLast429: 0,
            RequestsSinceLast429Process: 4);
        Assert.Equal("429 · без Retry-After (до 16.12 20:00 IL) · запросов с начала счётчика: 4 (проб 0) · дальше — ждём срока, запросов нет · UA: none",
            Loglig2053ProbeRules.Summary(o));
    }

    [Fact]
    public void Итог_закрыто_и_сбой()
    {
        Assert.Equal("закрыто до 17.12 00:00 IL — запрос не отправлен", Loglig2053ProbeRules.Summary(
            new Loglig2053ProbeOutcome("blocked", Now, "prod", BlockedUntilUtc: new DateTime(2026, 12, 16, 22, 0, 0, DateTimeKind.Utc))));
        Assert.Equal("сбой: The request was canceled — ответа нет · UA: none", Loglig2053ProbeRules.Summary(
            new Loglig2053ProbeOutcome("error", Now, "prod", ErrorMessage: "The request was canceled")));
    }

    [Fact]
    public void Время_по_Израилю_зимой_и_летом()
    {
        Assert.Equal("16.12 17:00 IL", Loglig2053ProbeRules.Il(Now));
        Assert.Equal("01.07 15:00 IL", Loglig2053ProbeRules.Il(new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc)));   // летом UTC+3
    }

    [Theory]
    [InlineData(45L, "45 с")]
    [InlineData(720L, "12 мин")]
    [InlineData(3600L, "1 ч")]
    [InlineData(45182L, "12 ч 33 мин")]
    [InlineData(93600L, "1 д 2 ч")]
    public void Срок_словами(long seconds, string text) => Assert.Equal(text, Loglig2053ProbeRules.Duration(seconds));

    [Fact]
    public void Retry_After_числом_или_датой()
    {
        Assert.Equal(300, Loglig2053ProbeRules.RetryAfterSeconds(TimeSpan.FromSeconds(300), null, Now));
        Assert.Equal(600, Loglig2053ProbeRules.RetryAfterSeconds(null, new DateTimeOffset(Now.AddMinutes(10)), Now));
        Assert.Equal(0, Loglig2053ProbeRules.RetryAfterSeconds(null, new DateTimeOffset(Now.AddMinutes(-10)), Now));
        Assert.Null(Loglig2053ProbeRules.RetryAfterSeconds(null, null, Now));
    }

    [Fact]
    public void JSON_туда_и_обратно_и_чужой_формат_null()
    {
        var o = new Loglig2053ProbeOutcome("429", Now, "prod", 429, 45182, Now.AddHours(12), 7, 3, 23, new DateOnly(2026, 12, 14),
            Now.AddDays(-2), null);
        var json = Loglig2053ProbeRules.Serialize(o);
        Assert.Contains("\"probesSinceLast429\":7", json);
        Assert.Contains("\"requestsSinceLast429Process\":23", json);
        Assert.Equal(o, Loglig2053ProbeRules.Parse(json));

        Assert.Null(Loglig2053ProbeRules.Parse(null));
        Assert.Null(Loglig2053ProbeRules.Parse("{\"changes\":[]}"));
        Assert.Null(Loglig2053ProbeRules.Parse("не json"));
    }

    [Fact]
    public void Карточка_последняя_проба_подряд_следующая_и_последние_429()
    {
        var runs = new List<Loglig2053ProbeRun>();
        Loglig2053ProbeOutcome? prev = null;
        // Старые первыми: 6 раз «ok, 429», потом две ok.
        var at = Now.AddHours(-3 * 14);
        for (var i = 0; i < 6; i++)
        {
            prev = Run(prev, Ok200, at); runs.Add(Row(prev)); at = at.AddHours(3);
            prev = Run(prev, new Loglig2053ProbeAttempt("429", 429, 3600, at.AddHours(1)), at); runs.Add(Row(prev)); at = at.AddHours(3);
        }
        prev = Run(prev, Ok200, at); runs.Add(Row(prev)); at = at.AddHours(3);
        prev = Run(prev, Ok200, at); runs.Add(Row(prev));
        runs.Reverse();

        var card = Loglig2053ProbeRules.Card(true, 3, prev.AtUtc, prev.AtUtc, runs, prev.AtUtc.AddHours(1));

        Assert.Equal((Loglig2053ProbeRules.Ok, 2), (card.LastStatus, card.Streak));
        Assert.Equal(prev.AtUtc.AddHours(3), card.NextDueAt);
        Assert.Equal(Loglig2053ProbeRules.Il(prev.AtUtc.AddHours(3)), card.NextText);
        Assert.Equal(Loglig2053ProbeRules.RecentLimit, card.Recent429.Count);
        Assert.True(card.Recent429[0].At > card.Recent429[1].At);
        Assert.Equal((1, "1 ч"), (card.Recent429[0].ProbesBefore, card.Recent429[0].RetryAfterText));
        Assert.Equal(("Loglig2053ProbeEnabled", "Loglig2053ProbeIntervalHours"), (card.EnabledKey, card.IntervalKey));
    }

    [Fact]
    public void Карточка_выключенной_без_проб_и_с_упавшим_прогоном()
    {
        var empty = Loglig2053ProbeRules.Card(false, 3, null, null, [], Now);
        Assert.Equal((null, 0, null, "выключена"), (empty.LastStatus, empty.Streak, empty.NextDueAt, empty.NextText));
        Assert.Empty(empty.Recent429);

        var failed = Loglig2053ProbeRules.Card(true, 3, Now, null,
            [new Loglig2053ProbeRun(Now, false, null, "база лежит", null)], Now);
        Assert.Equal((Loglig2053ProbeRules.Failed, "база лежит"), (failed.LastStatus, failed.LastSummary));
        Assert.Equal(Now + Swimm.Application.Mapping.JobSchedule.RetryAfterFailure, failed.NextDueAt);
    }

    [Fact]
    public void Карточка_режим_UA_столбец_429_и_счёт_по_режимам()
    {
        var neutral = Loglig2053ProbeUserAgent.Neutral;
        var none = Loglig2053ProbeUserAgent.None;
        // Свежие первыми: neutral 429, neutral ok, neutral ok, none 429, «закрыто» (запроса не было — не в счёт).
        var runs = new List<Loglig2053ProbeRun>
        {
            Row(new Loglig2053ProbeOutcome("429", Now, "prod", 429, 60, Now.AddMinutes(1), UserAgent: neutral)),
            Row(new Loglig2053ProbeOutcome("ok", Now.AddHours(-3), "prod", 200, UserAgent: neutral)),
            Row(new Loglig2053ProbeOutcome("ok", Now.AddHours(-6), "prod", 200, UserAgent: neutral)),
            Row(new Loglig2053ProbeOutcome("429", Now.AddHours(-9), "prod", 429, 60, Now.AddHours(-9).AddMinutes(1), UserAgent: none)),
            Row(new Loglig2053ProbeOutcome("blocked", Now.AddHours(-12), "prod", BlockedUntilUtc: Now.AddHours(-9))),
        };

        var card = Loglig2053ProbeRules.Card(true, 3, Now, Now, runs, Now.AddHours(1), userAgent: none);

        Assert.Equal((none, Loglig2053ProbeUserAgent.SettingKey), (card.UserAgent, card.UserAgentKey));
        Assert.Equal([neutral, none], card.Recent429.Select(r => r.UserAgent));
        Assert.Equal([new Loglig2053ProbeUaTally(neutral, 3, 1), new Loglig2053ProbeUaTally(none, 1, 1)], card.ByUserAgent);
        Assert.Equal(neutral, Loglig2053ProbeRules.Card(false, 3, null, null, [], Now).UserAgent);   // умолчание
    }

    [Fact]
    public void UA_старая_строка_без_поля_это_none_а_настройка_по_умолчанию_neutral()
    {
        // До настройки заголовка не было — строка журнала без userAgent читается как none.
        var old = Loglig2053ProbeRules.Parse("{\"status\":\"ok\",\"atUtc\":\"2026-12-16T15:00:00Z\",\"process\":\"prod\",\"httpStatus\":200}");
        Assert.Equal(Loglig2053ProbeUserAgent.None, old!.UserAgent);

        Assert.Equal(Loglig2053ProbeUserAgent.Neutral, Loglig2053ProbeUserAgent.Parse(null));
        Assert.Equal(Loglig2053ProbeUserAgent.Neutral, Loglig2053ProbeUserAgent.Parse("swimhub"));
        Assert.Equal(Loglig2053ProbeUserAgent.None, Loglig2053ProbeUserAgent.Parse(" none "));
        Assert.Null(Loglig2053ProbeUserAgent.HeaderFor(Loglig2053ProbeUserAgent.None));
        Assert.Equal("Mozilla/5.0 (compatible; SwimStats/1.0)", Loglig2053ProbeUserAgent.HeaderFor(Loglig2053ProbeUserAgent.Neutral));
        Assert.False(Loglig2053ProbeUserAgent.IsValid("Mozilla/5.0"));
        Assert.Equal([Loglig2053ProbeUserAgent.Neutral, Loglig2053ProbeUserAgent.None], Loglig2053ProbeUserAgent.All);
    }

    /// <summary>Настоящая строка <c>Sys_JobRunLog.Details</c> прода 17.12.2026 — проверка убранного замера блока.</summary>
    private const string LegacyStillDetails =
        "{\"atUtc\":\"2026-12-17T12:35:18Z\",\"status\":\"still\",\"process\":\"prod\",\"httpStatus\":429,\"userAgent\":\"neutral\"," +
        "\"block\":{\"checks\":9,\"startedAtUtc\":\"2026-12-17T10:18:36Z\",\"measuredSeconds\":null,\"promisedSeconds\":1822447}}";

    [Fact]
    public void Старая_строка_still_замера_блока_читается_как_продолжение_429()
    {
        var still = Loglig2053ProbeRules.Parse(LegacyStillDetails);

        Assert.NotNull(still);
        Assert.Equal((Loglig2053ProbeRules.LegacyStill, 429), (still!.Status, still.HttpStatus!.Value));
        Assert.False(Loglig2053ProbeRules.Is429Event(still));   // не новое событие 429
        Assert.True(Loglig2053ProbeRules.Is429Now(still));
        Assert.Equal(0, Loglig2053ProbeRules.StreakBefore(still));
        Assert.Equal("всё ещё 429 (старый замер блока) · UA: neutral", Loglig2053ProbeRules.Summary(still));
        Assert.DoesNotContain("\"block\":", Loglig2053ProbeRules.Serialize(still));   // поле замера дальше не переносится

        // Следующая проба после still: закрыто — счёт «подряд» остаётся 0; первый ответ не 429 — 1.
        var blocked = Run(still, new Loglig2053ProbeAttempt(Loglig2053ProbeRules.Blocked, BlockedUntilUtc: Now.AddDays(14)));
        Assert.Equal((Loglig2053ProbeRules.Blocked, 0), (blocked.Status, blocked.ProbesSinceLast429));
        Assert.Equal(1, Run(still, Ok200).ProbesSinceLast429);
    }

    [Fact]
    public void Карточка_со_старой_строкой_still_сверху_не_падает()
    {
        var at = new DateTime(2026, 12, 17, 12, 35, 18, DateTimeKind.Utc);
        var opened = new Loglig2053ProbeOutcome("429", new DateTime(2026, 12, 17, 10, 18, 36, DateTimeKind.Utc), "prod", 429,
            1822447, new DateTime(2026, 12, 31, 10, 18, 36, DateTimeKind.Utc), ProbesSinceLast429: 2, UserAgent: "neutral");
        var stillRow = new Loglig2053ProbeRun(at, true, "всё ещё 429 · блок длится ≥ 2 ч 16 мин (проверка 9) · UA: neutral",
            null, LegacyStillDetails);

        var card = Loglig2053ProbeRules.Card(true, 3, at, at, [stillRow, Row(opened)], at);

        Assert.Equal((Loglig2053ProbeRules.LegacyStill, 0), (card.LastStatus, card.Streak));
        Assert.Equal(opened.AtUtc, Assert.Single(card.Recent429).At);   // still — не строка «последние 429»
        Assert.Equal(new Loglig2053ProbeUaTally("neutral", 1, 1), Assert.Single(card.ByUserAgent!));
    }

    private static Loglig2053ProbeRun Row(Loglig2053ProbeOutcome o) =>
        new(o.AtUtc, true, Loglig2053ProbeRules.Summary(o), null, Loglig2053ProbeRules.Serialize(o));
}
