using Swimm.Domain;

namespace Swimm.Application.Mapping;

/// <summary>
/// Вечерние финалы, которых ещё нет в стартовом листе (Влад, 23.12.2026, 16923). loglig расставляет финалы
/// только после утренних предварительных: до того PDF «SL» кончается последним утренним заплывом, а в
/// программе loglig вечер стоит пустым. Признак дня — предварительные есть, финалов нет. По нему сайт пишет
/// «вечер пока не заполнен», а «что качать» просит лист ещё раз (<c>InboxDownloadRules.EveningFinalsDue</c>).
///
/// Только чемпионат (Влад, 23.12.2026): у обычных лиг loglig печатает «מוקדמות» по ошибке — у 16915 так
/// помечены все 368 заявок, у 16920 пять, — а финалов нет. Признак — <c>CompetitionMeetInfo.ChampionshipEffective</c>
/// (регламент или ручная правка); регламента ещё нет — вечера не обещаем.
/// Чистые функции, без I/O.
/// </summary>
public static class StartListEveningRules
{
    /// <summary>Дни, где есть предварительные, но нет ни одного финала. Прямой финал («גמר ישיר») — не вечерний.</summary>
    /// <param name="isChampionship">Чемпионат ли это; нет или не знаем — вечерних финалов не ждём.</param>
    /// <param name="entries">Заявки соревнования: день и раунд.</param>
    public static IReadOnlySet<DateOnly> PendingDays(
        bool isChampionship, IEnumerable<(DateTime Day, string? Round)> entries)
    {
        if (!isChampionship) return new HashSet<DateOnly>();
        var prelims = new HashSet<DateOnly>();
        var finals = new HashSet<DateOnly>();
        foreach (var (day, round) in entries)
        {
            if (round == ResultRounds.Prelim) prelims.Add(DateOnly.FromDateTime(day));
            else if (round is ResultRounds.Final or ResultRounds.FinalOpen) finals.Add(DateOnly.FromDateTime(day));
        }
        prelims.ExceptWith(finals);
        return prelims;
    }
}
