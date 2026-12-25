using Swimm.Application.Dtos;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Данные для открытия сайта поисковикам (A10): факты для серверных заголовков страниц и
/// список адресов для <c>sitemap.xml</c>. Только чтение публичных таблиц.
/// </summary>
public interface ISeoRepository
{
    /// <summary>null — пловца нет или это пловец закрытой группы (Р71: для витрины его нет).</summary>
    Task<SeoSwimmerFacts?> GetSwimmerAsync(int id, CancellationToken ct = default);

    /// <summary>null — клуба нет.</summary>
    Task<SeoClubFacts?> GetClubAsync(int id, CancellationToken ct = default);

    /// <summary>null — соревнования нет.</summary>
    Task<SeoCompetitionFacts?> GetCompetitionAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Адреса для sitemap.xml (пути от корня) с датой последнего старта: соревнования, клубы (без
    /// псевдо и склеенных), взрослые пловцы с результатами — без скрытых из поиска и без пловцов
    /// закрытых групп.
    /// </summary>
    Task<IReadOnlyList<SeoSitemapEntry>> GetSitemapAsync(CancellationToken ct = default);

    /// <summary>
    /// Адреса страниц, которые изменил импорт этих соревнований (для IndexNow): главная и
    /// <c>/competitions</c>, страница соревнования (у многодневки — первый день, как в sitemap),
    /// его живые клубы и индексируемые пловцы. Тот же отбор, что у sitemap. Без кэша.
    /// </summary>
    Task<IReadOnlyList<string>> GetCompetitionPagePathsAsync(IReadOnlyCollection<int> competitionIds, CancellationToken ct = default);

    // Ссылки для тела страницы в голом HTML. Пловцы в них — только те, что есть в sitemap
    // (индексируемые), клубы — только живые.

    /// <summary>Все соревнования — для главной и <c>/competitions</c>.</summary>
    Task<IReadOnlyList<SeoCompetitionRef>> GetCompetitionsAsync(CancellationToken ct = default);

    /// <summary>Клуб пловца и соревнования, где у него есть результаты.</summary>
    Task<SeoSwimmerLinks> GetSwimmerLinksAsync(int swimmerId, CancellationToken ct = default);

    /// <summary>Индексируемые пловцы клуба и соревнования, где у клуба есть результаты.</summary>
    Task<SeoClubLinks> GetClubLinksAsync(int clubId, CancellationToken ct = default);

    /// <summary>Живые клубы и индексируемые пловцы с результатами в соревновании.</summary>
    Task<SeoCompetitionLinks> GetCompetitionLinksAsync(int competitionId, CancellationToken ct = default);

    // Содержимое для тела страницы (Search Console 03.12.2026): то, чем страница отличается от соседних.

    /// <summary>Зачётные личные заплывы пловца (без эстафет, дисквалификаций и помеченных строк).</summary>
    Task<IReadOnlyList<SeoSwim>> GetSwimmerSwimsAsync(int swimmerId, CancellationToken ct = default);

    /// <summary>Программа соревнования (дисциплина × пол) и число пловцов по клубам. Без имён.</summary>
    Task<SeoProgramme> GetCompetitionProgrammeAsync(int competitionId, CancellationToken ct = default);

    /// <summary>Клубный зачёт соревнования по протокольным местам — тот же расчёт, что у таба Clubs.</summary>
    Task<SeoStandings> GetCompetitionStandingsAsync(int competitionId, CancellationToken ct = default);

    // Страницы дисциплин рекордов: /records?stroke=…&distance=…&gender=…&pool=…

    /// <summary>Дисциплины, по которым в справочнике есть национальные рекорды (категория open).</summary>
    Task<IReadOnlyList<SeoDiscipline>> GetRecordDisciplinesAsync(CancellationToken ct = default);

    /// <summary>Рейтинг стран в дисциплине — тот же, что отдаёт <c>/api/records/ranking</c>.</summary>
    Task<SeoRecordRanking> GetRecordRankingAsync(SeoDiscipline discipline, CancellationToken ct = default);

    // Страницы пар стран H2H: /records?tab=h2h&a=…&b=…

    /// <summary>Сравнение пары — тот же расчёт, что у <c>/api/records/compare</c> без разрезов.</summary>
    Task<SeoRecordCompare> GetRecordCompareAsync(SeoCountryPair pair, CancellationToken ct = default);

    /// <summary>
    /// Пары, которые индексируются и идут в sitemap (<c>SeoText.IsIndexablePair</c>). Остальные
    /// пары открываются с тем же содержимым, но с <c>noindex</c>.
    /// </summary>
    Task<IReadOnlyList<SeoComparePairRef>> GetRecordComparePairsAsync(CancellationToken ct = default);
}

/// <summary>Флаг «скрыть пловца из поиска» (A10 шаг 1) — правка из админки.</summary>
public interface ISearchVisibilityService
{
    Task<IReadOnlyList<SearchHiddenSwimmerDto>> ListHiddenAsync(CancellationToken ct = default);

    /// <summary>false — пловца нет (или это пловец закрытой группы: публичной страницы у него и так нет).</summary>
    Task<bool> SetHiddenAsync(int swimmerId, bool hidden, CancellationToken ct = default);
}
