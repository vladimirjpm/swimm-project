using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Swimm.Domain.Entities;

/// <summary>
/// Справочник соревнований.
/// </summary>
public class Competition
{
  [Key]
  [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
  public int Id { get; set; }

  /// <summary>Название соревнования</summary>
  [MaxLength(300)]
  public string Name { get; set; } = string.Empty;

  /// <summary>Страна проведения — FK на справочник Countries (как у Swimmer/Club/HubGroup).
  /// null — страна не задана (старые/ручные соревнования).</summary>
  public int? CountryId { get; set; }

  [ForeignKey(nameof(CountryId))]
  public Country? Country { get; set; }

  /// <summary>Дата соревнования в формате dd/MM/yyyy</summary>
  [MaxLength(20)]
  public string Date { get; set; } = string.Empty;

  /// <summary>
  /// ДЛИНА БАССЕЙНА: 25m / 50m. У открытой воды (<see cref="WaterKind"/> = openwater) — пустая
  /// строка: бассейна нет. Не «тип соревнования»: это ось справочников рекордов и нормативов.
  /// Пару (WaterKind, PoolType) держит CHECK CK_Competitions_WaterKind_PoolType (инвариант WK1).
  /// </summary>
  [MaxLength(5)]
  public string PoolType { get; set; } = string.Empty;

  /// <summary>
  /// Площадка: <c>pool</c> | <c>openwater</c> (константы <c>WaterKinds</c> в Application).
  /// Открытая вода не сверяется с бассейновыми справочниками: у её заплывов нет нормативных
  /// уровней, рекордов и season best, а роль в зачёте — своя (<c>StandingKinds.OpenWater</c>).
  /// Наружу два поля едут ОДНИМ токеном курса — <c>WaterKinds.Course(WaterKind, PoolType)</c>.
  /// См. docs/plans/open-water-course-plan.md.
  /// </summary>
  [MaxLength(20)]
  public string WaterKind { get; set; } = "pool";

  public bool IsMasters { get; set; }

  public bool IsAward { get; set; }

  /// <summary>
  /// Чемпионат Израиля (אליפות ישראל). Ставится вручную на /Admin/Competitions/Edit;
  /// при добавлении колонки проставлен бэкфиллом по названию. Даёт 🏆 в списке админки,
  /// в плитке соревнования и фильтр «только чемпионаты» в селекторе на клиенте.
  /// </summary>
  public bool IsChampionship { get; set; }

  /// <summary>
  /// В результатах есть промежуточные времена (сейчас — этапы эстафет из пособытийных PDF
  /// loglig, docs/relays.md). Ставит импорт, когда хоть у одной ноги пришло промежуточное;
  /// сам не снимает — переимпорт без промежуточных не должен молча стирать признак.
  /// Правится руками на /Admin/Competitions/Edit.
  /// </summary>
  public bool HasSplits { get; set; }

  /// <summary>
  /// На loglig ЕСТЬ промежуточные (этап 2а, docs/plans/loglig-2a-probe-spec.md): <c>true</c> / <c>false</c> —
  /// ответ пробы, доклейки или руки; <c>null</c> — не проверяли. Не то же, что <see cref="HasSplits"/>
  /// («лежат у нас»). Всем дням одного прогона — одинаково. Наружу не выходит.
  /// </summary>
  public bool? LogligHasSplits { get; set; }

  /// <summary>Когда записан ответ <see cref="LogligHasSplits"/> (проба, доклейка или рука). null — ответа нет.</summary>
  public DateTime? LogligSplitsProbedAt { get; set; }

  /// <summary>Сколько проб кончилось без ответа («PDF у дисциплины нет»); на <c>MaxTries</c> ответ становится «нет».</summary>
  public int LogligSplitsProbeTries { get; set; }

  /// <summary>
  /// Признак: отображать объединённую таблицу всех результатов (без разбивки по полу/возрасту).
  /// </summary>
  public bool ShowCombineAllResults { get; set; }

  // ── Многодневные соревнования ──────────────────────────────────────────────

  /// <summary>
  /// Ссылка на событие, если этот день — часть многодневного соревнования.
  /// null — обычное однодневное соревнование.
  /// </summary>
  public int? EventId { get; set; }

  [ForeignKey(nameof(EventId))]
  public CompetitionEvent? Event { get; set; }

  /// <summary>Порядковый номер дня внутри события (1..N). null для однодневных.</summary>
  public int? DayNumber { get; set; }

  /// <summary>
  /// Оригинальный заголовок соревнования из файла этого дня.
  /// Для дней события <see cref="Name"/> = общее имя события, а специфичный заголовок дня тут.
  /// </summary>
  [MaxLength(300)]
  public string? SubName { get; set; }

  // ── Внешний ID соревнования у организатора (loglig.com и т.п.) ─────────────

  /// <summary>
  /// ID соревнования во внешней системе организатора (например loglig.com competitionId).
  /// null — у старых/ручных соревнований этого ID пока нет.
  /// Связь с <see cref="CompetitionResultUrl"/> идёт по этому полю (не по <see cref="Id"/>);
  /// FK-констрейнт создан raw SQL в миграции — не смоделирован в EF (alternate key требует NOT NULL).
  /// </summary>
  public int? OrgCompId { get; set; }

  /// <summary>
  /// Ключ внешнего источника, из которого внесено соревнование (`swim4you`), — пара с
  /// <see cref="SourceExternalKey"/> повторяет ключ строки журнала `Sys_SourceCompetitions`
  /// (SourceKey, ExternalKey). Внешнего ключа (FK) нет намеренно: журнал — служебная таблица и
  /// с прода в локальную копию не едет, а соревнования едут. null — соревнование из loglig или
  /// загружено руками. Ставится импортом при создании дня (21.12.2026, шаг И3 плана источников).
  /// </summary>
  [MaxLength(32)]
  public string? SourceKey { get; set; }

  /// <summary>Ключ соревнования у источника (например `mad-wave-challenge-2026-ruza`).</summary>
  [MaxLength(200)]
  public string? SourceExternalKey { get; set; }

  /// <summary>
  /// Вид спорта: swimming | artistic | other (см. <c>Disciplines</c> в Application).
  /// У нас пока только плавание, но федерация проводит и артистическое — признак нужен,
  /// чтобы витрины могли его отделить, если такие протоколы когда-нибудь импортируют.
  /// </summary>
  [MaxLength(20)]
  public string Discipline { get; set; } = "swimming";

  // ── Проверка качества результатов ──────────────────────────────────────────

  /// <summary>
  /// Когда по этому дню в последний раз гоняли проверку качества («⚑ Качество»).
  /// null — не гоняли ни разу, и это НЕ то же самое, что «ошибок нет»: пустой список
  /// без отметки о прогоне читался бы как «всё чисто», хотя никто не смотрел.
  /// Ставится <c>SuspectResultService.ScanAsync</c> по всему скоупу прогона.
  /// </summary>
  public DateTime? QualityScannedAt { get; set; }

  // ── Неполный протокол (Р114 в docs/data-integrity.md) ──

  /// <summary>
  /// Результаты дня НЕПОЛНЫЕ: чего не хватает, по-русски для админки — тот же текст, что даёт
  /// <c>CompetitionProgress</c> у results-auto («ждут 2 из 16 событий; …»). null — протокол
  /// полный. Ставит и снимает импорт (<c>PartialResultsRule.Apply</c>) по разобранному файлу этого
  /// дня; руками не правится, только «принять как есть» (<see cref="PartialResultsAcceptedAt"/>).
  /// </summary>
  [MaxLength(1000)]
  public string? PartialResults { get; set; }

  /// <summary>То же для витрины — по-английски (видимый UI сайта только English). null вместе с <see cref="PartialResults"/>.</summary>
  [MaxLength(1000)]
  public string? PartialResultsEn { get; set; }

  /// <summary>Когда импорт в последний раз нашёл протокол неполным (с этим текстом). null — полный.</summary>
  public DateTime? PartialResultsAt { get; set; }

  /// <summary>
  /// «Принято как есть»: админ сказал «остального не будет» (/Admin/Competitions/Edit). Отметка
  /// тогда не показывается ни на сайте, ни в «Требует внимания». Принятие относится к ТЕКСТУ
  /// <see cref="PartialResults"/> на момент нажатия: повторный импорт того же неполного протокола
  /// (тот же текст) его сохраняет, другой неполный — сбрасывает, полный — снимает всё.
  /// </summary>
  public DateTime? PartialResultsAcceptedAt { get; set; }

  // ── Правила очков (Э0 — только привязка, расчёт не читает) ─────────────────

  /// <summary>Правило клубных очков, привязанное вручную. null — подбор по дате и scope.</summary>
  public int? PointRuleClubsId { get; set; }

  [ForeignKey(nameof(PointRuleClubsId))]
  public PointRuleClubs? PointRuleClubs { get; set; }

  /// <summary>
  /// Ручное переопределение роли соревнования в КЛУБНОМ ЗАЧЁТЕ сезона:
  /// <c>winter</c> | <c>summer</c> | <c>openwater</c> | <c>none</c> (явно исключить).
  /// null — обычный случай: роль выводится сама из <see cref="IsChampionship"/> +
  /// <see cref="PoolType"/> (25m → зимний ❄, 50m → летний ☀).
  ///
  /// Правило проверено на всех 23 чемпионатах в БД (2026-08-01): 12 в 25м — январь/февраль,
  /// 11 в 50м — июль/август, исключений нет. Поле заведено под будущие исключения — прежде
  /// всего открытую воду, где бассейна нет вовсе. Подробности — docs/plans/club-page-model.md §2.1.
  /// </summary>
  [MaxLength(20)]
  public string? StandingKindOverride { get; set; }

  /// <summary>
  /// Клубный зачёт на этом соревновании НЕ ВЕДЁТСЯ — очки клубам тут не считает никто
  /// (лиги, товарищеские старты, отборочные). Отличает «правило не нужно» от «правило
  /// забыли привязать»: в БД оба выглядели как <see cref="PointRuleClubsId"/> = null, и
  /// проверка реестра не могла их различить (решение Р19, docs/data-integrity.md).
  ///
  /// Пометка, а не выключатель: расчёт очков она пока НЕ трогает — это отдельное решение,
  /// меняющее цифры на публичных страницах.
  /// </summary>
  public bool ClubPointsDisabled { get; set; }

  /// <summary>
  /// Опубликован ли у соревнования ОФИЦИАЛЬНЫЙ клубный зачёт — тот, что на loglig показывает
  /// кнопка «דירוג מועדונים». Проставляется автоматически при затягивании соревнования
  /// (см. <c>IOfficialClubStandingService</c>).
  ///
  /// Три состояния, и <c>null</c> здесь значимый: <b>не проверяли</b> (нет LogligId, сайт был
  /// недоступен) — это не то же самое, что «зачёта нет». <c>false</c> — проверили, зачёта нет:
  /// наши клубные очки сверять не с чем (лиги, мокдамот, региональные этапы — таких
  /// большинство). <c>true</c> — официальные очки есть, расхождение с ними значимо.
  ///
  /// Кнопка на странице loglig НЕ признак: она в шаблоне у всех соревнований
  /// (docs/points-rules-per-competition-plan.md §10.1).
  /// </summary>
  public bool? HasOfficialClubStanding { get; set; }

  /// <summary>
  /// Клубные очки этого соревнования — НАША оценка, а не официальный зачёт: loglig проверен
  /// и таблицы нет (<see cref="HasOfficialClubStanding"/> = false) либо не проверялся, но стоит
  /// пометка «зачёт не ведётся» (<see cref="ClubPointsDisabled"/>). Явное true главнее пометки.
  /// Правило очков, привязанное ВРУЧНУЮ (<see cref="PointRuleClubsId"/>), снимает признак:
  /// шкалу тогда выбрал регламент, а не автоподбор, — так у чемпионатов, чей зачёт на loglig не
  /// публикуется (решение Влада 08.10.2026).
  /// Витрина подписывает такие очки чипом «Unofficial» (решение Р80, docs/data-integrity.md).
  /// Статический, чтобы звать на проекции запроса без загрузки сущности; выборка из нескольких
  /// соревнований неофициальна, только если неофициально КАЖДОЕ.
  /// </summary>
  public static bool IsClubPointsUnofficial(
      bool? hasOfficialClubStanding, bool clubPointsDisabled, int? pointRuleClubsId) =>
      pointRuleClubsId == null
      && (hasOfficialClubStanding == false || (hasOfficialClubStanding == null && clubPointsDisabled));

  /// <summary>Правило очков пловца (High Point). null — legacy-расчёт по FINA.</summary>
  public int? PointRuleSwimmersId { get; set; }

  [ForeignKey(nameof(PointRuleSwimmersId))]
  public PointRuleSwimmers? PointRuleSwimmers { get; set; }

  // ── Серия турнира (официальное награждение, docs/plans/official-awards-plan.md §5) ──

  /// <summary>
  /// Часть серии, к которой относится этот день выпуска. Серия выводится через часть — своего
  /// SeriesId у дня нет, иначе два источника правды. null — соревнование не из серии.
  /// </summary>
  public int? SeriesPartId { get; set; }

  [ForeignKey(nameof(SeriesPartId))]
  public CompetitionSeriesPart? SeriesPart { get; set; }

  /// <summary>
  /// Когда админ подтвердил, что этот выпуск идёт по действующему регламенту серии (§5.8, шаг 4):
  /// привязка доказывает, что турнир тот же, но не что регламент не поменялся. null — не
  /// подтверждено, Health напоминает.
  /// </summary>
  public DateTime? SeriesRegulationCheckedAt { get; set; }

  /// <summary>Кто подтвердил регламент (логин админа).</summary>
  [MaxLength(200)]
  public string? SeriesRegulationCheckedBy { get; set; }

  // ── Ручная сверка очков (админская отметка, на публику не влияет) ──────────

  /// <summary>
  /// Когда админ вручную проверил КЛУБНЫЙ зачёт этого соревнования. null — не проверялся.
  /// Отметка ставится на /Admin/PointsRules, нужна чтобы не перепроверять дважды и
  /// на расчёт очков не влияет. Чем именно кончилась проверка — в
  /// <see cref="ClubPointsVerifiedKind"/>.
  /// </summary>
  public DateTime? ClubPointsVerifiedAt { get; set; }

  /// <summary>Кто поставил отметку клубного зачёта (логин админа).</summary>
  [MaxLength(200)]
  public string? ClubPointsVerifiedBy { get; set; }

  /// <summary>Итог проверки клубного зачёта: см. <see cref="PointsVerifiedKinds"/>.
  /// null — не проверялся.</summary>
  [MaxLength(20)]
  public string? ClubPointsVerifiedKind { get; set; }

  /// <summary>Когда вручную проверен HIGH POINT этого соревнования. См. <see cref="ClubPointsVerifiedAt"/>.</summary>
  public DateTime? SwimmersPointsVerifiedAt { get; set; }

  /// <summary>Кто поставил отметку High Point (логин админа).</summary>
  [MaxLength(200)]
  public string? SwimmersPointsVerifiedBy { get; set; }

  /// <summary>Итог проверки High Point: см. <see cref="PointsVerifiedKinds"/>. null — не проверялся.</summary>
  [MaxLength(20)]
  public string? SwimmersPointsVerifiedKind { get; set; }

  /// <summary>
  /// Затянуто, пока loglig.com:2053 был закрыт выключателем (решение Влада 09.12.2026): не добраны карточки
  /// loglig на импорте (узнавание перешедшего пловца), клубный зачёт, промежуточные, игроки по строкам и
  /// пол. null — затянуто с открытым :2053 (или до флага). Ставит импорт и ночной обход loglig-строк;
  /// снимает перезатягивание с открытым :2053. Список — полоса «Темп запросов» на /Admin/Jobs.
  /// </summary>
  public DateTime? Loglig2053SkippedAt { get; set; }
}

/// <summary>
/// Итог ручной проверки очков соревнования (<see cref="Competition.ClubPointsVerifiedKind"/>).
/// Состояния взаимоисключающие: «сверено с официальным протоколом» и «официальных очков нет,
/// принято как верное после проверки» — разные степени доверия к цифре.
/// </summary>
public static class PointsVerifiedKinds
{
    /// <summary>Сверено с официальным протоколом организатора — цифры совпали.</summary>
    public const string Official = "official";

    /// <summary>Официальных очков не публиковали; проверено вручную и принято как верное.</summary>
    public const string Accepted = "accepted";

    /// <summary>Официальные очки есть, но в них ошибка: сверено вручную, верны наши.</summary>
    public const string Mismatch = "mismatch";

    public static bool IsKnown(string? kind) => kind is Official or Accepted or Mismatch;
}
