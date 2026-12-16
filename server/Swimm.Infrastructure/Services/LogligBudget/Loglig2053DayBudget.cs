using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.LogligBudget;

/// <summary>
/// Дневной потолок процесса на <c>loglig.com:2053</c> (docs/plans/loglig-week-budget-plan.md §3). Синглтон: счёт суток
/// по Израилю — в памяти; при первом запросе суток и раз в <see cref="SyncEvery"/> сверяется с суммой из базы по своему
/// процессу, берётся большее — перезапуск счёт не обнуляет. Место в счёте занимается сразу при допуске (под замком):
/// параллельные запросы не проскочат потолок. Правила решения — <see cref="Loglig2053BudgetRules"/>.
/// </summary>
public sealed class Loglig2053DayBudget(
    ISettingsService settings,
    ILoglig2053Reserve reserve,
    ILoglig2053CountStore store,
    Loglig2053CountWriter writer,
    Loglig2053Process process,
    ILogger<Loglig2053DayBudget> logger,
    TimeProvider? time = null) : ILoglig2053Budget
{
    public static readonly TimeSpan SyncEvery = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _sync = new(1, 1);

    private DateOnly _day;
    private int _used;
    // Счёт по видам (строкам таблицы «вид × уровень») — для дневного числа вида.
    private readonly Dictionary<string, int> _usedByRow = new(StringComparer.Ordinal);
    private DateOnly _syncedDay;
    private DateTimeOffset _syncedAt;

    /// <summary>Сколько запросов процесса к :2053 ушло (или занято) за текущие сутки — для проверок и тестов.</summary>
    public int UsedToday
    {
        get { lock (_lock) return _day == Loglig2053BudgetRules.Day(_time.GetUtcNow()) ? _used : 0; }
    }

    public async Task<Loglig2053Admission> AdmitAsync(Uri uri, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var day = Loglig2053BudgetRules.Day(now);
        var kind = Loglig2053Rows.Of(uri, Loglig2053Purpose.Current) ?? Loglig2053Rows.Other;
        var required = Loglig2053Rows.Get(kind).Pull;
        var level = Loglig2053BudgetRules.CurrentLevel(settings);
        var cap = Loglig2053BudgetRules.CapFor(level, settings);
        var job = BackgroundJobScope.Current ?? string.Empty;

        // Проба темпа (rate-probe) — вне потолка: пускаем всегда, место в счёте дня не занимаем; ушедшая — в счётчик (Sent).
        if (Loglig2053Rows.IsOutsideCap(kind))
            return new(true, null, day, job, kind, level, cap);

        var quota = Loglig2053Table.From(settings).Quota(kind, level);
        var reserveNow = required || !process.RunsPulls ? 0 : await ReserveAsync(cap, ct);

        await SyncAsync(day, now, ct);

        Loglig2053Verdict verdict;
        int used, usedRow;
        lock (_lock)
        {
            RollTo(day);
            used = _used;
            usedRow = _usedByRow.GetValueOrDefault(kind);
            verdict = Loglig2053BudgetRules.Decide(job.Length > 0, required, quota, usedRow, _used, reserveNow, cap);
            if (verdict == Loglig2053Verdict.Go)
            {
                _used++;
                _usedByRow[kind] = usedRow + 1;
            }
        }

        if (verdict == Loglig2053Verdict.Go)
            return new(true, null, day, job, kind, level, cap);

        var text = verdict is Loglig2053Verdict.RowOff or Loglig2053Verdict.RowQuotaReached
            ? Loglig2053BudgetRules.RowRefusalText(verdict, kind, usedRow, quota, level)
            : Loglig2053BudgetRules.RefusalText(verdict, used, reserveNow, cap, level);
        writer.Add(new(day, process.Name, job, kind, level, Requests: 0, Refused429: 0, CapRefused: 1, cap));
        logger.LogInformation("Запрос к loglig.com:2053{Path} не отправлен: {Reason} ({Who})",
            uri.AbsolutePath, text, job.Length == 0 ? "ручная работа" : $"задача {job}");
        return new(false, text, day, job, kind, level, cap);
    }

    public async Task<int> RoomAsync(string row, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var day = Loglig2053BudgetRules.Day(now);
        var kind = Loglig2053Rows.Get(row).Key;
        var pull = Loglig2053Rows.Get(kind).Pull;
        var level = Loglig2053BudgetRules.CurrentLevel(settings);
        var cap = Loglig2053BudgetRules.CapFor(level, settings);
        var quota = Loglig2053Table.From(settings).Quota(kind, level);
        // Тот же резерв, что у AdmitAsync: сбой прогноза → резерв = потолок → необязательному 0.
        var reserveNow = pull || !process.RunsPulls ? 0 : await ReserveAsync(cap, ct);

        await SyncAsync(day, now, ct);

        lock (_lock)
        {
            RollTo(day);
            return Loglig2053BudgetRules.Room(quota, _usedByRow.GetValueOrDefault(kind), _used, reserveNow, cap, pull);
        }
    }

    public void Release(Loglig2053Admission admission)
    {
        if (!admission.Allowed || Loglig2053Rows.IsOutsideCap(admission.Kind)) return;   // проба места не занимала
        lock (_lock)
            if (_day == admission.Day && _used > 0)
            {
                _used--;
                if (_usedByRow.GetValueOrDefault(admission.Kind) is > 0 and var n) _usedByRow[admission.Kind] = n - 1;
            }
    }

    public void Sent(Loglig2053Admission admission, bool refused429)
    {
        if (!admission.Allowed) return;
        writer.Add(new(admission.Day, process.Name, admission.Job, admission.Kind, admission.Level,
            Requests: 1, Refused429: refused429 ? 1 : 0, CapRefused: 0, admission.Cap));
    }

    /// <summary>Новые сутки — счёт с нуля (сверка с базой поднимет его, если процесс уже ходил сегодня).</summary>
    private void RollTo(DateOnly day)
    {
        if (_day == day) return;
        _day = day;
        _used = 0;
        _usedByRow.Clear();
    }

    private async Task SyncAsync(DateOnly day, DateTimeOffset now, CancellationToken ct)
    {
        if (_syncedDay == day && now - _syncedAt < SyncEvery) return;
        await _sync.WaitAsync(ct);
        try
        {
            if (_syncedDay == day && now - _syncedAt < SyncEvery) return;
            try
            {
                // Проба темпа в счётчике есть, но потолок её не считает.
                var stored = (await store.SumByKindAsync(day, process.Name, ct))
                    .Where(kv => !Loglig2053Rows.IsOutsideCap(kv.Key)).ToList();
                lock (_lock)
                {
                    RollTo(day);
                    _used = Math.Max(_used, stored.Sum(kv => kv.Value));
                    foreach (var (row, n) in stored)
                        _usedByRow[row] = Math.Max(_usedByRow.GetValueOrDefault(row), n);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Счёт идёт по памяти; следующая попытка — через минуту, базу на каждом запросе не долбим.
                logger.LogWarning(ex, "Потолок loglig.com:2053: счёт дня из базы не прочитан, считаем по памяти");
            }
            _syncedDay = day;
            _syncedAt = now;
        }
        finally
        {
            _sync.Release();
        }
    }

    private async Task<int> ReserveAsync(int cap, CancellationToken ct)
    {
        try
        {
            return Math.Max(0, await reserve.TodayAsync(ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Потолок loglig.com:2053: прогноз заборов не посчитался — резерв = потолок ({Cap})", cap);
            return cap;
        }
    }
}
