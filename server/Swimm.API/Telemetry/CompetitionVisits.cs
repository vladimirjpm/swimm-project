using System.Globalization;
using Swimm.Application.Abstractions;

namespace Swimm.API.Telemetry;

/// <summary>
/// Какое соревнование смотрит посетитель (решение Влада 24.12.2026) — по запросу API со страницы
/// соревнования. Номера сводятся к одному ключу справочником <see cref="ICompetitionVisitCatalog"/>, который
/// живёт в памяти и обновляется в фоне. Справочника ещё нет (первые секунды после старта) — метки не ставим:
/// страница шлёт несколько запросов, посчитается следующий.
/// </summary>
internal sealed class CompetitionVisits(TimeProvider time)
{
    internal static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(10);
    /// <summary>Чаще не перечитываем, даже если номер незнаком или база не ответила.</summary>
    internal static readonly TimeSpan RetryEvery = TimeSpan.FromMinutes(1);

    /// <summary>Общий справочник процесса; источник задаёт Program.cs.</summary>
    internal static readonly CompetitionVisits Shared = new(TimeProvider.System);

    private Func<Task<CompetitionVisitKeys>>? _load;
    private volatile CompetitionVisitKeys? _keys;
    private long _lastTryTicks;

    internal void Use(Func<Task<CompetitionVisitKeys>> load) => _load = load;

    /// <summary>Справочник из базы сайта; область создаётся на каждое чтение.</summary>
    internal void Use(IServiceScopeFactory scopes) => Use(async () =>
    {
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            return await scope.ServiceProvider.GetRequiredService<ICompetitionVisitCatalog>().LoadKeysAsync();
        }
        catch (Exception ex)
        {
            // Без справочника люди по соревнованиям не считаются — молчать нельзя.
            scope.ServiceProvider.GetRequiredService<ILogger<CompetitionVisits>>()
                .LogWarning("Люди по соревнованиям: справочник не прочитан ({Type})", ex.GetType().Name);
            throw;
        }
    });

    /// <returns>Ключ соревнования или null — запрос не про соревнование, номер незнаком, справочника ещё нет.</returns>
    internal string? Key(HttpRequest request, string page)
    {
        // Только страницы самого соревнования: карточка пловца и группа тоже спрашивают результаты.
        if (page != "/results" && !page.StartsWith("/competitions/", StringComparison.Ordinal)) return null;
        var path = request.Path.Value ?? "";

        if (path.StartsWith("/api/start-list/", StringComparison.OrdinalIgnoreCase))
        {
            var rest = path.AsSpan("/api/start-list/".Length);
            var slash = rest.IndexOf('/');
            if (Number(slash < 0 ? rest : rest[..slash]) is not { } org) return null;
            return Keys(RefreshEvery) is { } k
                ? k.ByOrgCompId.TryGetValue(org, out var key) ? key : CompetitionVisitKeys.StartListKey(org)
                : null;
        }

        if (Number(request.Query["eventId"].ToString()) is { } e)
            return Find(k => k.Events.Contains(e) ? CompetitionVisitKeys.EventKey(e) : null);
        if (Number(request.Query["competitionId"].ToString()) is { } c)
            return Find(k => k.ByCompetition.GetValueOrDefault(c));
        return null;
    }

    /// <summary>Незнакомый номер — возможно, соревнование только что загрузили: перечитываем раньше срока.</summary>
    private string? Find(Func<CompetitionVisitKeys, string?> find)
    {
        if (Keys(RefreshEvery) is not { } keys) return null;
        if (find(keys) is { } key) return key;
        Keys(RetryEvery);
        return null;
    }

    private CompetitionVisitKeys? Keys(TimeSpan maxAge)
    {
        var now = time.GetUtcNow().UtcTicks;
        var last = Interlocked.Read(ref _lastTryTicks);
        var due = _keys is null ? RetryEvery : maxAge;
        if (_load is { } load && now - last >= due.Ticks
            && Interlocked.CompareExchange(ref _lastTryTicks, now, last) == last)
        {
            // Без контекста запроса: иначе SQL справочника приписался бы запросу посетителя.
            using (ExecutionContext.SuppressFlow())
                _ = Task.Run(() => RefreshAsync(load));
        }
        return _keys;
    }

    private async Task RefreshAsync(Func<Task<CompetitionVisitKeys>> load)
    {
        try { _keys = await load(); }
        catch (Exception) { /* статистика: база не ответила — остаётся прежний справочник, повтор через минуту */ }
    }

    private static int? Number(ReadOnlySpan<char> text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : null;
}
