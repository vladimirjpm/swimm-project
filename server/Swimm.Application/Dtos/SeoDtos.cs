namespace Swimm.Application.Dtos;

// Факты для серверных <title>/description страниц витрины и sitemap.xml (A10, шаги 2–3).
// Текст из них собирает Seo.SeoText — репозиторий отдаёт только данные.

/// <summary>
/// Пловец для заголовка страницы /swimmers/{id}. Год рождения в заголовок и описание не выносится.
/// Пловца закрытой группы (Р71) здесь не бывает: для витрины его нет, и имя не должно попасть в HTML.
/// </summary>
public sealed record SeoSwimmerFacts(
    int Id,
    string FirstName,
    string LastName,
    string FirstNameEn,
    string LastNameEn,
    string? ClubName,
    string? ClubNameEn,
    bool HideFromSearch,
    // Год рождения — только для решения «noindex для несовершеннолетних», в текст не идёт. 0 — неизвестен.
    int BirthYear,
    int Swims,
    int Competitions);

/// <summary>Клуб для заголовка страницы /clubs/{id}.</summary>
public sealed record SeoClubFacts(
    int Id,
    string Name,
    string NameEn,
    bool IsPseudo,
    int? MergedIntoId,
    int Swimmers,
    // Прежние названия (переименования, план swimmer-club-change §5, Н6): поиск находит клуб и по ним.
    IReadOnlyList<ClubFormerNameDto>? FormerNames = null);

/// <summary>Соревнование для заголовка страницы /competitions/{id}.</summary>
public sealed record SeoCompetitionFacts(
    int Id,
    string Name,
    string? SubName,
    string Date,
    string PoolType,
    int Swims,
    int Swimmers,
    // День многодневного события: «day 1 of 3». У дней одно имя и подзаголовок, и без номера
    // Google считает их копиями (Search Console 07.12.2026, /competitions/1920). null — однодневное.
    int? Day = null,
    int? Days = null);

/// <summary>Готовая «голова» страницы. <see cref="CanonicalPath"/> — путь от корня, хост добавляет вызывающий.</summary>
public sealed record SeoHead(string Title, string Description, string CanonicalPath, bool NoIndex);

// ── Тело страницы в голом HTML (Search Console 01.11.2026) ──────────────────────────────
// 1 347 адресов «обнаружены, не проиндексированы»: ссылки между страницами были только в
// скрипте, и краулер знал их лишь по sitemap. Сервер кладёт в корень страницы короткий текст
// со ссылками; React заменяет его своим содержимым при первом рендере.

/// <summary>Соревнование в списке ссылок. <see cref="Date"/> — как в базе, dd/MM/yyyy.</summary>
public sealed record SeoCompetitionRef(int Id, string Name, string? SubName, string Date);

/// <summary>
/// Пловец в списке ссылок — только индексируемый (взрослый наверняка, не скрыт из поиска, не
/// пловец закрытой группы): имена детей в серверный HTML не попадают.
/// </summary>
public sealed record SeoSwimmerRef(int Id, string FirstName, string LastName, string FirstNameEn, string LastNameEn);

/// <summary>Клуб в списке ссылок — только живой (не псевдо, не склеенный).</summary>
public sealed record SeoClubRef(int Id, string Name, string NameEn);

public sealed record SeoSwimmerLinks(SeoClubRef? Club, IReadOnlyList<SeoCompetitionRef> Competitions);

public sealed record SeoClubLinks(IReadOnlyList<SeoSwimmerRef> Swimmers, IReadOnlyList<SeoCompetitionRef> Competitions);

public sealed record SeoCompetitionLinks(IReadOnlyList<SeoClubRef> Clubs, IReadOnlyList<SeoSwimmerRef> Swimmers);

/// <summary>Ссылка тела страницы. <see cref="Note"/> — короткая приписка после ссылки (дата).</summary>
public sealed record SeoLink(string Path, string Text, string? Note = null);

/// <summary>Раздел тела. <see cref="More"/> — сколько ссылок не показано из-за предела.</summary>
public sealed record SeoSection(string Title, IReadOnlyList<SeoLink> Links, int More = 0);

/// <summary>
/// Тело страницы для голого HTML: заголовок, вводная строка, таблицы с содержимым страницы
/// (<see cref="Tables"/>), затем разделы ссылок. <see cref="Summary"/> — вторая строка: факты
/// страницы одним предложением (сколько клубов, первые в зачёте, последний старт).
/// </summary>
public sealed record SeoBody(string Heading, string? Lead, IReadOnlyList<SeoSection> Sections,
    IReadOnlyList<SeoTable>? Tables = null, string? Summary = null);

// ── Содержимое страницы в голом HTML (Search Console 03.12.2026) ────────────────────────
// 78 адресов «просканированы, но не проиндексированы»: тело из одних ссылок у всех пловцов
// одинаковое, ни одного результата в нём не было. Сервер кладёт туда то, чем страница
// отличается от соседних: пловцу — личные рекорды, соревнованию — программу.

/// <summary>
/// Зачётный личный заплыв пловца — сырьё для таблицы личных рекордов (<c>SeoText.PersonalBests</c>):
/// не эстафета, время есть, не дисквалификация и не помечен <c>SuspectReason</c> (Р76: «личный
/// рекорд» — наш вывод, помеченной строке его не даём).
/// </summary>
public sealed record SeoSwim(string Style, string Distance, string PoolType, int TimeMs, DateOnly Date,
    SeoCompetitionRef Competition);

/// <summary>
/// Строка программы соревнования: дисциплина и пол. Имён нет — годится и для детских стартов.
/// <see cref="FastestMs"/> — лучшее время без дисквалификаций и помеченных строк; null — таких нет.
/// </summary>
public sealed record SeoEventRow(string Style, string Distance, string Gender, int Swims, int? FastestMs);

/// <summary>Сколько пловцов клуба стартовало в соревновании.</summary>
public sealed record SeoClubCount(int ClubId, int Swimmers);

public sealed record SeoProgramme(IReadOnlyList<SeoEventRow> Events, IReadOnlyList<SeoClubCount> Clubs);

/// <summary>Строка клубного зачёта: название — как напечатано в протоколе (Р97).</summary>
public sealed record SeoClubStanding(int ClubId, string Name, int Points, int Gold, int Silver, int Bronze, int Swimmers);

/// <summary>
/// Клубный зачёт соревнования по ПРОТОКОЛЬНЫМ местам (не Combine All Results) — те же числа,
/// что у таба Clubs без тоггла. <paramref name="Unofficial"/> — шкалу выбрали мы (Р80);
/// <paramref name="HasAwards"/> false — ненаградное соревнование, медали не показываются.
/// </summary>
public sealed record SeoStandings(IReadOnlyList<SeoClubStanding> Rows, bool Unofficial, bool HasAwards);

/// <summary>Ячейка таблицы тела. <see cref="Path"/> — ячейка-ссылка.</summary>
public sealed record SeoCell(string Text, string? Path = null);

public sealed record SeoTable(string Title, IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<SeoCell>> Rows);

// ── Страницы дисциплин рекордов (Search Console 03.12.2026) ─────────────────────────────
// «/records?stroke=…&distance=…&gender=…&pool=…» Google счёл копиями одной страницы: голова и
// тело у всех были одинаковые. Теперь дисциплина — отдельная страница: свой заголовок,
// canonical на себя и рейтинг стран в теле.

/// <summary>
/// Дисциплина справочника рекордов в форме БАЗЫ: стиль «freestyle», дистанция «200m» / «4X100m»,
/// пол male / female / mixed, бассейн «25m» / «50m». Она же — адрес страницы (страна в адресе
/// только подсвечивает строку и дисциплиной не является).
/// </summary>
public sealed record SeoDiscipline(string Style, string Distance, string Gender, string PoolType);

/// <summary>
/// Строка рейтинга стран. <see cref="HolderName"/> — как в справочнике и на странице `/records`
/// (решение Влада 03.12.2026: национальный рекорд — официальная публичная запись, имя держателя
/// в серверном HTML есть); пусто, если источник отдал время без имени. <see cref="IssueReason"/> —
/// открытая претензия к записи (инвариант И11: показал время — покажи и его качество).
/// </summary>
public sealed record SeoRecordRow(int Rank, string RegionCode, string? CountryName, string Time,
    string? RecordDate, int? BehindWorldMs, string? IssueReason, string? HolderName = null,
    // Имя как в справочнике, когда оно на иврите: рейтинг витрины (международный экран) приводит
    // держателей к латинице, а в серверном HTML израильский держатель идёт ивритом (правило имён).
    string? HolderNameLocal = null);

/// <summary>Рейтинг стран в дисциплине. <see cref="WorldTime"/> null — мирового эталона нет.</summary>
public sealed record SeoRecordRanking(string? WorldTime, bool WorldUnderReview, IReadOnlyList<SeoRecordRow> Rows,
    string? WorldHolder = null);

// ── Страницы пар стран H2H (25.12.2026) ────────────────────────────────────────────────
// «/records?tab=h2h&a=…&b=…» — сравнение национальных рекордов двух стран. Раньше все пары
// были одной страницей /records без текста: ни найти, ни прочитать сравнение поисковик и
// ИИ-агент не могли. Теперь пара — отдельная страница со счётом и таблицей в HTML.

/// <summary>
/// Пара стран в КАНОНИЧЕСКОМ порядке (<c>SeoText.Pair</c>): «A против B» и «B против A» — одна
/// страница. Коды alpha-3 в верхнем регистре.
/// </summary>
public sealed record SeoCountryPair(string A, string B);

/// <summary>
/// Рекорд одной стороны. <see cref="Holder"/> — уже подпись (иврит первым, правило имён).
/// <see cref="IssueReason"/> — открытая претензия к записи (инвариант И11: показал время — покажи и его качество).
/// </summary>
public sealed record SeoCompareSide(string Time, string? Holder, string? RecordDate, string? IssueReason);

/// <summary>Дисциплина сравнения. <see cref="Outcome"/> — a / b / tie / no_data, как в <c>/api/records/compare</c>.</summary>
public sealed record SeoCompareRow(string Style, string Distance, string Gender, string PoolType,
    SeoCompareSide? A, SeoCompareSide? B, string Outcome, int? DeltaMs);

/// <summary>
/// Сравнение пары — те же числа, что на экране H2H (<c>RecordRepository.GetCompareAsync</c>).
/// <see cref="Compared"/> — дисциплины, где рекорд есть у обеих сторон: только они идут в счёт.
/// </summary>
public sealed record SeoRecordCompare(SeoCountryPair Pair, string? NameA, string? NameB,
    int Compared, int WinsA, int WinsB, int Ties, IReadOnlyList<SeoCompareRow> Rows);

/// <summary>Пара, которая индексируется (есть в sitemap), с числом общих дисциплин.</summary>
public sealed record SeoComparePairRef(SeoCountryPair Pair, string? NameA, string? NameB, int Compared);

/// <summary>
/// Адрес sitemap.xml. <see cref="LastModified"/> — дата последнего старта, который есть на
/// странице (null — не пишем <c>&lt;lastmod&gt;</c>).
/// </summary>
public sealed record SeoSitemapEntry(string Path, DateOnly? LastModified);

/// <summary>Пловец в списке «скрыт из поиска» на /Admin/Swimmers.</summary>
public sealed record SearchHiddenSwimmerDto(int Id, string Name, int BirthYear, string? ClubName);
