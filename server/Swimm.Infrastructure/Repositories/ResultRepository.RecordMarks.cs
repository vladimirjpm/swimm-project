using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Repositories;

// Бейдж «рекорд побит здесь» в строке /api/results (вариант A, решение Влада 29.11.2026).
// Раньше его считал каждый экран сам и по-своему (таблица протокола — «только самый быстрый»,
// My media — по строке, окно пловца таба Clubs и карточка пловца — никак), и 54.88 у одного
// пловца был рекордом в протоколе и не был в окне. Теперь признак считается ОДИН раз на
// соревнование тем же детектором, что карточка New records, и приезжает в строке.
// Правила — docs/competition-overview-cards.md, «Бейдж рекорда в строке».
public partial class ResultRepository
{
    /// <summary>
    /// Проставляет <see cref="ResultDto.Record"/> строкам страницы. Детекция — по ВСЕМУ
    /// соревнованию (или событию), а не по странице: «самый быстрый» среди 500 строк страницы
    /// дал бы бейдж второй команде, если первая уехала на соседнюю страницу.
    ///
    /// Область — та же, что у Overview для этого же адреса: <c>competitionId</c> → день,
    /// <c>eventId</c> → событие целиком; «last» — соревнование строки (событие, если она — день
    /// многодневки). Выдача без привязки к соревнованию (поиск по всем стартам, заплывы
    /// пловца) рекордов не получает: экранов соревнования там нет, а детекция по каждому
    /// встреченному старту стоила бы десятков тяжёлых запросов на страницу.
    /// </summary>
    private async Task ApplyRecordMarksAsync(List<ResultDto> items, ResultFilter filter)
    {
        if (items.Count == 0) return;
        if (filter.CompetitionId is null && filter.EventId is null && !filter.Latest) return;

        var scopes = new Dictionary<string, IReadOnlyDictionary<long, ResultRecordMarkDto>>();
        foreach (var item in items)
        {
            var (key, scope) = RecordScopeOf(item, filter);
            if (!scopes.TryGetValue(key, out var marks))
            {
                marks = (await GetRecordMarksAsync(key, scope)).Marks;
                scopes[key] = marks;
            }
            item.Record = marks.GetValueOrDefault(item.Id);
        }
    }

    /// <summary>Область детекции строки: ключ кэша и фильтр, которым её грузить.</summary>
    private static (string Key, ResultFilter Scope) RecordScopeOf(ResultDto item, ResultFilter filter)
    {
        if (filter.CompetitionId is int c) return ($"c:{c}", new ResultFilter { CompetitionId = c });
        if (filter.EventId is int e) return ($"e:{e}", new ResultFilter { EventId = e });
        return item.EventId is int ev
            ? ($"e:{ev}", new ResultFilter { EventId = ev })
            : ($"c:{item.CompetitionId}", new ResultFilter { CompetitionId = item.CompetitionId });
    }

    /// <summary>
    /// Бейджи рекордов соревнования: ResultId → старший класс. Кэш на область (TTL результатов),
    /// метки — по SQL сборки (строки, соревнования, составы эстафет, справочник Records через
    /// вложенную запись), как у Overview; смена оси RecordAgeAxis сбрасывает кэш целиком.
    /// </summary>
    private Task<CachedRecordMarks> GetRecordMarksAsync(string scopeKey, ResultFilter scope) =>
        _cache.GetOrCreateAsync($"result-record-marks:{scopeKey}",
            () => LoadRecordMarksAsync(scope), ResultsTtl);

    private async Task<CachedRecordMarks> LoadRecordMarksAsync(ResultFilter scope)
    {
        var query = await BuildFilteredQueryAsync(scope);
        if (query is null) return new CachedRecordMarks([]);

        var data = await LoadOverviewDataAsync(query);
        var records = await GetIsraelRecordsAsync();
        var marks = CompetitionRecordsDetector.RowMarks(
            records, RecordCandidateRowsOf(data), RecordAgeAxisSetting.From(_settings));
        return new CachedRecordMarks(marks);
    }

    /// <summary>Бейджи рекордов области в кэше. Record со свойством, а не голый словарь: так
    /// значение одинаково переносимо в Redis (docs/plans/cache-tags-plan.md §4-2).</summary>
    private sealed record CachedRecordMarks(Dictionary<long, ResultRecordMarkDto> Marks);
}
