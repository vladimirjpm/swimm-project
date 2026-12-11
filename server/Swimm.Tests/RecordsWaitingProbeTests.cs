using Microsoft.Extensions.Caching.Memory;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Проба ожидающих стран — хвост records-check (11.12.2026). Провайдеры поддельные: в
/// World Aquatics тесты не ходят. Проверяем, когда проба в сеть НЕ идёт, что считает
/// «обновлённым» и что сбой источника не вылетает наружу.
/// </summary>
public class RecordsWaitingProbeTests
{
    private static CountryRecordBehindWorldDto Row(int id, string country, string distance = "50") =>
        new(id, country, "F", "25m", "Freestyle", distance, "22.75", "Holder", "2025-01-01",
            "22.57", "Holder", "2026-12-05", "0.18");

    private static ParsedRecordDto Parsed(string country, string time, string distance = "50") =>
        new("country", country, "open", "open", "F", "25m", "Freestyle", distance, time,
            "Holder", null, country, "2026-12-05");

    private sealed class FakeQuery(params CountryRecordBehindWorldDto[] rows) : ICountryRecordsBehindWorldQuery
    {
        public bool Throws { get; init; }

        public Task<IReadOnlyList<CountryRecordBehindWorldDto>> ListAsync(CancellationToken ct = default) =>
            Throws ? throw new InvalidOperationException("база лежит")
                : Task.FromResult<IReadOnlyList<CountryRecordBehindWorldDto>>(rows);
    }

    private sealed class FakeCountries(params string[] codes) : IRecordCountriesProvider
    {
        public int Calls { get; private set; }
        public bool Throws { get; init; }
        public string Source => "worldrecords";

        public Task<IReadOnlyList<RecordCountryDto>> GetCountriesAsync(CancellationToken ct = default)
        {
            Calls++;
            if (Throws) throw new HttpRequestException("список стран не скачался");
            return Task.FromResult<IReadOnlyList<RecordCountryDto>>(
                codes.Select(c => new RecordCountryDto(c, Guid.NewGuid().ToString(), c, "Region")).ToList());
        }
    }

    private sealed class FakeFetcher : IRecordCountryFetcher
    {
        public Dictionary<string, ParsedRecordDto[]> Rows { get; } = new();
        public HashSet<string> Failing { get; } = new();
        public List<string> Fetched { get; } = new();
        public int WorldCalls { get; private set; }
        public string Source => "worldrecords";

        public Task<RecordCountryFetchResult> FetchAsync(RecordCountryDto country, CancellationToken ct = default)
        {
            Fetched.Add(country.Code);
            // Таймаут HttpClient — тоже OperationCanceledException, при неотменённом токене.
            if (Failing.Contains(country.Code)) throw new TaskCanceledException("таймаут запроса");
            return Task.FromResult(new RecordCountryFetchResult(
                country.Code, Rows.GetValueOrDefault(country.Code) ?? [], []));
        }

        public Task<IReadOnlyList<ParsedRecordDto>> FetchWorldAsync(CancellationToken ct = default)
        {
            WorldCalls++;
            return Task.FromResult<IReadOnlyList<ParsedRecordDto>>([]);
        }
    }

    private sealed class FakeQueue(params RecordCountryRunState[] states) : IRecordCountryRunQueue
    {
        public int Enqueued { get; private set; }

        public Guid Enqueue(IReadOnlyList<string>? codes)
        {
            Enqueued++;
            return Guid.NewGuid();
        }

        public RecordCountryRunStatus? GetStatus(Guid runId) => null;

        public IReadOnlyList<RecordCountryRunStatus> Snapshot() =>
            states.Select(s => new RecordCountryRunStatus { RunId = Guid.NewGuid(), State = s }).ToList();
    }

    private static AdminSettingsService Settings(bool probeEnabled = true)
    {
        var settings = new AdminSettingsService(new MemoryCache(new MemoryCacheOptions()));
        if (!probeEnabled) Assert.True(settings.Update(RecordsWaitingProbeRule.SettingKey, "false"));
        return settings;
    }

    private static RecordsWaitingProbe Probe(
        FakeQuery query, FakeCountries countries, FakeFetcher fetcher,
        FakeQueue? queue = null, ISettingsService? settings = null) =>
        new(query, countries, fetcher, queue ?? new FakeQueue(), settings ?? Settings(), TimeSpan.Zero);

    [Fact]
    public void Setting_is_registered_and_on_by_default()
    {
        var setting = Settings().Get(RecordsWaitingProbeRule.SettingKey);

        Assert.NotNull(setting);
        Assert.True(Settings().GetValue(RecordsWaitingProbeRule.SettingKey, false));
    }

    [Fact]
    public async Task Nothing_waiting_means_no_network()
    {
        var countries = new FakeCountries("USA");
        var fetcher = new FakeFetcher();

        var outcome = await Probe(new FakeQuery(), countries, fetcher).RunAsync();

        Assert.Null(outcome.Result);
        Assert.Null(outcome.Skipped);
        Assert.Equal(0, countries.Calls);
        Assert.Empty(fetcher.Fetched);
    }

    [Fact]
    public async Task Only_israel_waiting_means_no_network()
    {
        var countries = new FakeCountries("ISR");
        var fetcher = new FakeFetcher();

        var outcome = await Probe(new FakeQuery(Row(1, "ISR")), countries, fetcher).RunAsync();

        Assert.Null(outcome.Result);
        Assert.Equal(0, countries.Calls);
    }

    [Fact]
    public async Task Source_not_updated_gives_waiting()
    {
        var fetcher = new FakeFetcher { Rows = { ["USA"] = [Parsed("USA", "22.75")] } };
        var rows = new[] { Row(1, "USA") };

        var outcome = await Probe(new FakeQuery(rows), new FakeCountries("USA"), fetcher).RunAsync();

        Assert.NotNull(outcome.Result);
        Assert.Empty(outcome.Result!.Updated);
        Assert.Null(outcome.Result.Error);
        Assert.Equal(RecordsWaitingStates.Waiting, RecordsWaitingStatus.Evaluate(rows, outcome.Result).State);
    }

    [Fact]
    public async Task Source_updated_some_rows_gives_ready_with_right_numbers()
    {
        var rows = new[] { Row(1, "USA"), Row(2, "USA", "100"), Row(3, "AUS"), Row(4, "ISR") };
        var fetcher = new FakeFetcher
        {
            Rows =
            {
                // 50 м источник обновил, 100 м — ещё нет.
                ["USA"] = [Parsed("USA", "22.57"), Parsed("USA", "22.75", "100")],
                ["AUS"] = [Parsed("AUS", "22.75")],
            },
        };
        var queue = new FakeQueue(RecordCountryRunState.Completed, RecordCountryRunState.Failed);

        var outcome = await Probe(new FakeQuery(rows), new FakeCountries("AUS", "ISR", "USA"), fetcher, queue).RunAsync();

        var result = outcome.Result!;
        Assert.Equal((3, 2), (result.Waiting, result.Countries));
        Assert.Equal(new RecordsWaitingUpdatedRow(1, "22.57"), Assert.Single(result.Updated));
        Assert.Empty(result.FailedCountries);
        // Только ожидающие страны, без Израиля; мировые не качаем, прогон не ставим.
        Assert.Equal(["AUS", "USA"], fetcher.Fetched);
        Assert.Equal(0, fetcher.WorldCalls);
        Assert.Equal(0, queue.Enqueued);

        var status = RecordsWaitingStatus.Evaluate(rows, result);
        Assert.Equal(RecordsWaitingStates.Ready, status.State);
        Assert.Equal("Национальные обновились: 1 из 3 — можно брать", status.Text);
    }

    [Fact]
    public async Task Switch_off_means_no_work_at_all()
    {
        var countries = new FakeCountries("USA");

        var outcome = await Probe(new FakeQuery(Row(1, "USA")) { Throws = true }, countries, new FakeFetcher(),
            settings: Settings(probeEnabled: false)).RunAsync();

        Assert.Null(outcome.Result);
        Assert.Null(outcome.Skipped);
        Assert.Equal(0, countries.Calls);
    }

    [Theory]
    [InlineData(RecordCountryRunState.Queued)]
    [InlineData(RecordCountryRunState.Running)]
    public async Task Country_run_in_progress_skips_the_probe(RecordCountryRunState state)
    {
        var countries = new FakeCountries("USA");
        var fetcher = new FakeFetcher();

        var outcome = await Probe(new FakeQuery(Row(1, "USA")), countries, fetcher, new FakeQueue(state)).RunAsync();

        Assert.Null(outcome.Result);
        Assert.Equal("идёт прогон стран", outcome.Skipped);
        Assert.Equal(0, countries.Calls);
        Assert.Empty(fetcher.Fetched);
    }

    [Fact]
    public async Task One_failed_country_does_not_stop_the_rest()
    {
        var fetcher = new FakeFetcher { Rows = { ["USA"] = [Parsed("USA", "22.57")] }, Failing = { "AUS" } };

        var outcome = await Probe(
            new FakeQuery(Row(1, "USA"), Row(3, "AUS"), Row(5, "XXX")), new FakeCountries("AUS", "USA"), fetcher).RunAsync();

        var result = outcome.Result!;
        Assert.Null(result.Error);
        Assert.Equal(["AUS", "XXX"], result.FailedCountries);   // XXX — нет в списке стран источника
        Assert.Single(result.Updated);
    }

    [Fact]
    public async Task Every_country_failed_is_an_error_not_waiting()
    {
        var rows = new[] { Row(1, "USA") };
        var fetcher = new FakeFetcher { Failing = { "USA" } };

        var outcome = await Probe(new FakeQuery(rows), new FakeCountries("USA"), fetcher).RunAsync();

        Assert.NotNull(outcome.Result!.Error);
        Assert.Equal(RecordsWaitingStates.Failed, RecordsWaitingStatus.Evaluate(rows, outcome.Result).State);
    }

    [Fact]
    public async Task Provider_failure_does_not_throw_out_of_records_check()
    {
        var outcome = await Probe(
            new FakeQuery(Row(1, "USA")), new FakeCountries("USA") { Throws = true }, new FakeFetcher()).RunAsync();

        Assert.Equal("список стран не скачался", outcome.Result!.Error);
        Assert.Equal((1, 1), (outcome.Result.Waiting, outcome.Result.Countries));
        Assert.StartsWith("ожидающие: проба упала", RecordsWaitingStatus.ProbeSummary(outcome));
    }

    [Fact]
    public async Task Database_failure_does_not_throw_either()
    {
        var outcome = await Probe(
            new FakeQuery { Throws = true }, new FakeCountries("USA"), new FakeFetcher()).RunAsync();

        Assert.Equal("база лежит", outcome.Result!.Error);
    }

    [Fact]
    public async Task Cancellation_still_propagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var probe = Probe(new FakeQuery(Row(1, "USA")), new FakeCountries("USA"), new FakeFetcher());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.RunAsync(cts.Token));
    }

    [Fact]
    public void Rule_takes_the_fastest_source_row_and_ignores_other_disciplines()
    {
        var waiting = new[] { Row(1, "USA") };
        var fetched = new[]
        {
            Parsed("USA", "22.75"), Parsed("USA", "22.57"),        // рекорд повторён — берём быстрый
            Parsed("USA", "20.00", "100"),                           // другая дистанция
            Parsed("USA", "21.00") with { Category = "masters" },    // не open
            Parsed("USA", "не время"),
        };

        var updated = RecordsWaitingProbeRule.Updated(waiting, fetched);

        Assert.Equal(new RecordsWaitingUpdatedRow(1, "22.57"), Assert.Single(updated));
    }
}
