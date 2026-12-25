namespace Swimm.Application.Abstractions;

/// <summary>
/// IndexNow (25.12.2026): после импорта соревнования сайт сам сообщает поисковикам (Bing и
/// остальным участникам протокола), какие страницы изменились, — те попадают в индекс за часы,
/// а не когда краулер дойдёт до sitemap. Работает только там, где включено
/// (<c>IndexNow:Enabled</c> — прод и ProdAdmin): локальная база поисковику не интересна.
/// </summary>
public interface IIndexNowNotifier
{
    /// <summary>
    /// Отправить адреса страниц, которые изменил импорт этих соревнований. Никогда не бросает:
    /// отказ поисковика импорту не помеха (адреса он всё равно найдёт по sitemap).
    /// Возвращает строку для журнала импорта; null — выключено или отправлять нечего.
    /// </summary>
    Task<string?> NotifyCompetitionsAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct = default);
}
