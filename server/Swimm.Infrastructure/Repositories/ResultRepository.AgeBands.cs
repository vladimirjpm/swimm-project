using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.AgeBands;
using Swimm.Application.Dtos;

namespace Swimm.Infrastructure.Repositories;

// Клубный зачёт по возрастным категориям (решения Влада 28–29.11.2026). Правило — одно,
// AgeBandRule (Application); лестница полос — таблица Categories (MinAge/MaxAge). Здесь только
// данные для правила: лестница, годы рождения ног эстафет, и три применения — срез строк
// зачёта, список категорий с очками (кнопки таба Clubs) и поле age_band у /api/results.
public partial class ResultRepository
{
    /// <summary>
    /// Кнопок разбивки меньше двух — разбивки нет: детская лига одного возраста или чистый
    /// мастерс получили бы одну кнопку, повторяющую «All».
    /// </summary>
    private const int MinAgeBandsForBreakdown = 2;

    /// <summary>
    /// Лестница полос из Categories (строки с MinAge). Справочник крошечный и читается внутри
    /// сборки кэшированного ответа: метка таблицы Categories попадает в запись, и правка полос в
    /// админке сбрасывает зачёт вместе с ней.
    /// </summary>
    private async Task<IReadOnlyList<AgeBand>> LoadAgeBandLadderAsync()
    {
        var rows = await _db.Categories.AsNoTracking()
            .Where(c => c.MinAge != null)
            .Select(c => new { c.Key, c.Name, c.MinAge, c.MaxAge })
            .ToListAsync();
        return AgeBandRule.Ladder(rows.Select(c => new AgeBand(c.Key, c.Name, c.MinAge!.Value, c.MaxAge)));
    }

    /// <summary>Годы рождения ног эстафет: RelayId → годы (0 — неизвестен).</summary>
    private async Task<ILookup<int, int>> LoadRelayBirthYearsAsync(IEnumerable<int> relayIds)
    {
        var ids = relayIds.Distinct().ToList();
        if (ids.Count == 0) return Array.Empty<int>().ToLookup(x => x, x => x);
        var legs = await _db.RelayMembers.AsNoTracking()
            .Where(m => ids.Contains(m.RelayId))
            .Select(m => new { m.RelayId, m.Swimmer.BirthYear })
            .ToListAsync();
        return legs.ToLookup(m => m.RelayId, m => m.BirthYear);
    }

    /// <summary>Категория строки зачёта по правилу <see cref="AgeBandRule"/>.</summary>
    private static string? AgeBandOf(ClubSummaryRow r, ILookup<int, int> relayBirthYears, IReadOnlyList<AgeBand> ladder) =>
        AgeBandRule.BandOf(r.CompetitionDate, r.IsRelay, r.BirthYear,
            r.RelayId is int id ? relayBirthYears[id].ToList() : null, ladder);

    /// <summary>Строки зачёта одной категории (<c>?ageBand=</c>). Неизвестный ключ — пусто.</summary>
    private async Task<List<ClubSummaryRow>> FilterRowsByAgeBandAsync(List<ClubSummaryRow> rows, string ageBand)
    {
        var ladder = await LoadAgeBandLadderAsync();
        var relayBirthYears = await LoadRelayBirthYearsAsync(rows.Where(r => r.RelayId != null).Select(r => r.RelayId!.Value));
        return rows.Where(r => AgeBandOf(r, relayBirthYears, ladder) == ageBand).ToList();
    }

    /// <summary>
    /// Кнопки разбивки зачёта: категории, у которых в выборке есть заплывы с очками, в порядке
    /// лестницы. Очки — те же, что у зачёта (<see cref="ScoreClubRows"/>). Категорий с очками
    /// меньше <see cref="MinAgeBandsForBreakdown"/> — пусто (разбивки у соревнования нет).
    /// </summary>
    private static List<ClubAgeBandDto> BuildClubAgeBands(
        IReadOnlyCollection<ClubSummaryRow> rows, IReadOnlyCollection<Domain.Entities.PointRuleClubs> rules,
        IReadOnlyDictionary<long, int> contextPoints, bool combined,
        ILookup<int, int> relayBirthYears, IReadOnlyList<AgeBand> ladder)
    {
        if (ladder.Count == 0) return [];

        var withPoints = ScoreClubRows(rows, rules, contextPoints, combined)
            .Where(x => x.Scoring.Points > 0)
            .Select(x => AgeBandOf(x.Row, relayBirthYears, ladder))
            .Where(k => k != null)
            .ToHashSet();

        if (withPoints.Count < MinAgeBandsForBreakdown) return [];

        return ladder
            .Where(b => withPoints.Contains(b.Key))
            .Select(b => new ClubAgeBandDto
            {
                Key = b.Key,
                Label = AgeBandRule.Label(b, ladder),
                MinAge = b.MinAge,
                MaxAge = b.MaxAge,
            })
            .ToList();
    }

    /// <summary>
    /// Поле <c>age_band</c> у строк страницы /api/results — тем же правилом, что и срез
    /// зачёта; дата — из DTO (как у клубных очков), ноги эстафеты — из <c>relay_swimmers</c>.
    /// </summary>
    private async Task ApplyAgeBandsAsync(List<ResultDto> items)
    {
        if (items.Count == 0) return;
        var ladder = await LoadAgeBandLadderAsync();
        if (ladder.Count == 0) return;

        foreach (var item in items)
        {
            // Дату не угадываем (у клубных очков фоллбек «сегодня» безвреден, у возраста —
            // нет: он увёл бы строку в чужой сезон). Нет даты — нет категории.
            if (!DateOnly.TryParseExact(item.Date, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                continue;
            var date = d.ToDateTime(TimeOnly.MinValue);
            var legs = item.IsRelay ? item.RelaySwimmers?.Select(m => m.BirthYear).ToList() : null;
            item.AgeBand = AgeBandRule.BandOf(date, item.IsRelay, item.BirthYear, legs, ladder);
        }
    }
}
