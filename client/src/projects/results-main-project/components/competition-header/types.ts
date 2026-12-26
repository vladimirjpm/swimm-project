// Типы модульной шапки соревнования (design_handoff_competition_overview, вариант 1b).
// DTO зеркалят server/Swimm.Application/Dtos/CompetitionOverviewDto.cs (snake_case).

// 'overview' — мастер-детейл с цветными модулями (design_handoff_competition_overview2, 9d/9f).
export type CompetitionTab = 'overview' | 'swims' | 'clubs' | 'records' | 'media' | 'startlist';

export interface OverviewSummary {
  result_count: number;
  day_count: number;
  swimmer_count: number;
  club_count: number;
  /** «Результаты неполные» (Р114): чего ещё нет, по-английски; null/нет — протокол полный. */
  partial_results?: string | null;
}

export interface OverviewDay {
  competition_id: number;
  /** dd/MM/yyyy — формат Competition.Date. */
  date: string;
  day_number: number | null;
  sub_name: string | null;
  /** Отметка «результаты неполные» этого дня; null — день полный. */
  partial_results?: string | null;
  result_count: number;
}

export interface OverviewBestSwim {
  result_id: number;
  swimmer_id: number;
  first_name: string;
  last_name: string;
  first_name_en: string;
  last_name_en: string;
  club: string;
  /** Id клуба — ссылка на /clubs/{id} с эмблемы. */
  club_id: number;
  style_name: string;
  distance: string;
  gender: string;
  time: string;
  /** Ошибка протокола (И11). null — заплыв в порядке. */
  suspect_reason?: string | null;
  international_points: number;
  is_relay: boolean;
  relay_team_name: string | null;
  day_number: number | null;
  competition_id: number;
}

/** Строка клубного зачёта — контракт /api/club-summary (useClubSummary). */
export interface OverviewClub {
  /** Клуб как напечатан в протоколе (Р97) — после переименования прежнее название. */
  club: string;
  /** Текущее название, когда `club` — напечатанное прежнее; подсказка «now: …». */
  clubNow?: string | null;
  /** Id клуба — ссылка на /clubs/{id}. */
  clubId: number;
  points: number;
  swimmerCount: number;
  successfulCount: number;
  gold: number;
  silver: number;
  bronze: number;
}

/** Строка шкалы правила клубных очков: место → очки. */
export interface ClubPointsRuleEntry {
  place: number;
  points: number;
}

/** Объяснение расхождения с официальным зачётом: тексты по языкам + табличка расхождения. */
export interface CompetitionMismatchNote {
  /** Язык ('en'|'ru'|'he') → текст. Языка нет — вкладка в попапе выключена. */
  texts: Record<string, string>;
  /** Строки «место / кому / по регламенту / начислено официально»; пусто — только проза.
   *  subject — клуб или пловец: без него перестановка очков не читается как доказательство. */
  scale_diff: {
    place: number; expected: number; actual: number;
    /** Номер заплыва — часто он и есть причина расхождения (очки по заплыву, а не по месту). */
    heat?: number | null;
    /** Время строки: доказывает, что места расставлены верно и спорны именно очки. */
    time?: string | null;
    /** Кто плыл — по нему читатель находит строку в протоколе. */
    swimmer?: string | null;
    /** Кому достались очки: перестановка видна как «два призовых начисления одному клубу». */
    club?: string | null;
  }[];
  /** Какой заплыв разобран в табличке («50 m backstroke · girls 17-18 · final»). */
  scale_diff_caption?: string | null;
  /** Ссылка на регламент соревнования (תקנון) — доказательство объяснения. Сервер отдаёт
   *  только http(s), но клиент проверяет ещё раз перед тем, как класть её в href. */
  source_url?: string | null;
}

/** Правило клубных очков, применённое к этому зачёту (overview.club_points_rules). */
export interface ClubPointsRule {
  version: string;
  description: string | null;
  /** 'all' | 'masters' | 'non-masters'. */
  scope: string;
  /** 'yyyy-MM-dd'. */
  effective_from: string;
  default_points: number;
  max_scoring_place: number | null;
  relay_multiplier: number;
  /** Общая категория: абсолют по времени (все возрасты, внутри пола) — очки шкалы × вес. */
  overall_multiplier?: number | null;
  /** Минимум стартовавших в категории для очков. */
  min_entrants?: number | null;
  /** Зачётные дистанции через запятую («1600»); пусто — все. */
  distances?: string | null;
  /** Возрастные категории по году рождения («12-13,14-15»); пусто — из протокола. */
  age_bands?: string | null;
  /** Способ зачёта: 'places' | 'swimmer-points' (сумма очков пловцов из протокола, шкалы нет). */
  method?: string;
  /** Зачёт по правилу неофициальный — организатор клубного зачёта не ведёт. */
  unofficial?: boolean;
  /** Пояснение правила для посетителя; пусто — стандартное. */
  note?: string | null;
  points_by_place: ClubPointsRuleEntry[];
}

export interface OverviewMedalist {
  swimmer_id: number;
  first_name: string;
  last_name: string;
  first_name_en: string;
  last_name_en: string;
  club: string;
  /** Id клуба — ссылка на /clubs/{id} с эмблемы. */
  club_id: number;
  gold: number;
  silver: number;
  bronze: number;
  /** Сколько из медалей эстафетные (медаль эстафеты идёт каждому участнику). */
  relay_medals: number;
  /** true — такой же набор медалей ещё у кого-то: награда делится. */
  is_tie: boolean;
}

/** Одна награда High Point Award (лучший по сумме очков в возраст × пол). */
export interface OverviewHighPoint {
  age: number;
  /** Masters: возрастная группа как в фильтрах ("25-29"); пусто для не-masters. */
  age_group: string;
  /** "male" | "female" */
  gender: string;
  swimmer_id: number;
  first_name: string;
  last_name: string;
  first_name_en: string;
  last_name_en: string;
  club: string;
  /** Id клуба — ссылка на /clubs/{id} с эмблемы. */
  club_id: number;
  points: number;
  is_tie: boolean;
  /** Правило требует «только финалы», но признака типа заплыва в данных нет —
   *  посчитано по всем заплывам (сноска в карточке). */
  finals_only_unavailable?: boolean;
}

/** Призёр группы официальной награды (регламент серии турнира, official-awards-plan §5.4). */
export interface OverviewOfficialAwardPlace {
  /** Место по rank(): при ничьей двое на 2-м, следующий — 4-й. */
  place: number;
  swimmer_id: number;
  first_name: string;
  last_name: string;
  first_name_en: string;
  last_name_en: string;
  club: string;
  club_id: number;
  points: number;
  /** Очки стартов, вошедших в сумму, по убыванию («674+650+598»). */
  parts: number[];
  /** Приз из регламента («1,000 ₪ + Cup»); null — у места приза нет. */
  prize: string | null;
  is_tie: boolean;
}

/** Группа награды: пол и сезонный возраст (null — без границы). Подпись строит клиент. */
export interface OverviewOfficialAwardGroup {
  gender: 'male' | 'female' | null;
  min_age: number | null;
  max_age: number | null;
  places: OverviewOfficialAwardPlace[];
}

export interface OverviewOfficialAward {
  title: string;
  /** "points-sum" — сумма очков FINA лучших стартов. */
  kind: string;
  /** Сколько лучших стартов в сумме; null — все. */
  count_best: number | null;
  groups: OverviewOfficialAwardGroup[];
}

/** Официальные награды одного дня — по регламенту серии, к части которой привязан день. */
export interface OverviewOfficialAwardsDay {
  competition_id: number;
  day_number: number | null;
  /** dd/MM/yyyy */
  date: string;
  series_name: string;
  series_name_en: string | null;
  part_name: string;
  part_name_en: string | null;
  regulation: {
    /** yyyy-MM-dd */
    effective_from: string;
    /** PDF регламента — ссылка «per meet regulations». */
    source_url: string | null;
    /** Админ сверил регламент этого выпуска; false — считается по прошлой версии без проверки. */
    checked: boolean;
  };
  awards: OverviewOfficialAward[];
}

/** Зарезервированный контракт карточки рекорда (v1 сервер отдаёт пусто). */
export interface OverviewRecord {
  kind: string;
  style_name: string;
  distance: string;
  gender: string;
  time: string;
  /** Пометка качества строки (И11). Не null — рекорд заявлен протоколом, но строка под
   *  сомнением: показываем с чипом «Under review», в счётчики не берём (Р76, 25.10.2026). */
  suspect_reason?: string | null;
  holder_name: string;
  swimmer_id: number;
  /** Возрастная группа держателя ("25-29"); пусто, если нет в данных. */
  age_group: string;
  club: string | null;
  day_number: number | null;
  result_id: number | null;
}

/** Рекорд без пометки качества — только такие идут в счётчики («2 records», таб, плитка). */
export const isConfirmedRecord = (r: OverviewRecord): boolean => !r.suspect_reason;

/** Заплыв и все рекорды, которые он бьёт (open + возрастной — два рекорда, один заплыв). */
export interface OverviewRecordSwim {
  /** Первый рекорд заплыва — источник времени, пловца, дня, пометки. */
  swim: OverviewRecord;
  /** Виды рекордов заплыва: Open первым, дальше в порядке сервера. */
  kinds: string[];
}

/**
 * Склейка рекордов по заплыву (result_id) для показа: одна строка на заплыв, бейджи рядом.
 * Только вид — счётчики («N records», таб, «N rec») считают рекорды, не заплывы.
 * Без result_id не склеиваем: одинаковое время у разных пловцов — не один заплыв.
 */
export function groupRecordsBySwim(records: OverviewRecord[]): OverviewRecordSwim[] {
  const out: OverviewRecordSwim[] = [];
  const byResult = new Map<number, OverviewRecordSwim>();
  for (const r of records) {
    const same = r.result_id != null ? byResult.get(r.result_id) : undefined;
    if (same) {
      if (r.kind === 'Open record') same.kinds.unshift(r.kind);
      else same.kinds.push(r.kind);
      continue;
    }
    const swim = { swim: r, kinds: [r.kind] };
    out.push(swim);
    if (r.result_id != null) byResult.set(r.result_id, swim);
  }
  return out;
}

/** Один источник стартового протокола: compID + подпись подтаба (дата и номер). */
export interface StartListSource {
  org_comp_id: number;
  competition_id: number;
  /** Порядковый номер подтаба с единицы — назначает сервер, чтобы не зависеть от порядка массива. */
  index: number;
  /** dd/MM для подписи; null — даты у привязки нет. */
  date: string | null;
  /** Та же дата в ISO (yyyy-MM-dd) — из неё чип сессии считает день недели («Sun 15/02»). */
  date_iso: string | null;
  /** Имя протокола у федерации (иврит) — только в title-тултип, не в подпись. */
  source_name: string | null;
  entry_count: number;
}

/** Возрастная категория клубного зачёта — значение `?ageBand=` у /api/club-summary. */
export interface ClubAgeBand {
  /** Ключ категории (`results-youth-team`); он же `age_band` строки результата. */
  key: string;
  /** Подпись кнопки: «≤10», «11–14», «Masters 25+»; у российских стартов — группа протокола. */
  label: string;
  min_age: number;
  max_age: number | null;
  /** В категории есть клубные очки. false — только у групп протокола (Россия, младшие). */
  has_points?: boolean;
}

/** Клуб в одном зачёте схемы «юниоры + взрослые» — столбцы итоговой таблицы федерации. */
export interface OverviewClubDivisionLine {
  /** Ключ клуба — тот же, что у `top_clubs` (напечатанное название). */
  club: string;
  club_id: number;
  club_now?: string | null;
  men: number;
  women: number;
  /** Всего — со смешанными эстафетами, поэтому бывает больше men + women. */
  points: number;
}

/** Два зачёта чемпионата «לנוער ובוגרים» (И-72): полные таблицы, по убыванию очков. */
export interface OverviewClubDivisions {
  /** Пока одна схема — 'youth-adult'. */
  scheme: string;
  youth: OverviewClubDivisionLine[];
  adult: OverviewClubDivisionLine[];
}

export interface CompetitionOverview {
  summary: OverviewSummary;
  /** compID сайта федерации — адрес стартового протокола. null — соревнование завели
   *  руками, штампа нет: таб Start list не показываем (шаг 0, start-list-ui-sonnet.md). */
  org_comp_id?: number | null;
  /** Все источники стартового протокола — по одному compID федерации на подтаб. У окружных
   *  чемпионатов их несколько на одно соревнование. Пусто — привязок нет, падаем на
   *  org_comp_id; пусто и там — таба Start list нет. Один элемент — подтабы не рисуем. */
  start_list_sources?: StartListSource[];
  /**
   * Наградное ли соревнование (Competition.IsAward). У ненаградных (лиги, отборы) места в
   * протоколе есть, а медалей нет — Overview прячет всё медальное: Most decorated, медали
   * в клубном зачёте, High Point. Сами расчёты сервер отдаёт всегда, флаг влияет на показ.
   */
  has_awards: boolean;
  days: OverviewDay[];
  best_swim: OverviewBestSwim | null;
  best_swim_male: OverviewBestSwim | null;
  best_swim_female: OverviewBestSwim | null;
  top_clubs: OverviewClub[];
  /** Правила, по которым посчитан клубный зачёт (обычно одно) — попап «How points are scored». */
  club_points_rules: ClubPointsRule[];
  /** Итог ручной проверки очков: 'official' | 'accepted' | 'mismatch' | null (не проверялось
   *  либо в выборке смешаны разные итоги). */
  club_points_verified: string | null;
  /** Чем именно наши очки расходятся с официальными: проза на трёх языках + табличка
   *  «место / по регламенту / начислено». Показывается в попапе «Points system».
   *  Приходит только вместе с 'mismatch'. */
  club_points_mismatch_note: CompetitionMismatchNote | null;
  /** Официального клубного зачёта нет (loglig без таблицы / «зачёт не ведётся») — очки наша
   *  оценка по шкале правила, витрина ставит чип «Unofficial». true — если так у ВСЕХ
   *  соревнований выборки. */
  club_points_unofficial?: boolean;
  /** Кнопки разбивки клубного зачёта по возрастным категориям (таб Clubs): категории с очками
   *  в выборке, по лестнице. Пусто/нет — разбивки у соревнования нет (меньше двух категорий).
   *  Считает сервер (AgeBandRule), тем же правилом, что `age_band` строки результата. */
  club_age_bands?: ClubAgeBand[];
  /** Два клубных зачёта — юниоры и взрослые (правило со схемой 'youth-adult'). Тогда
   *  `top_clubs` — их сумма. null/нет — зачёт один. Считает сервер, клиент только показывает. */
  club_divisions?: OverviewClubDivisions | null;
  top_clubs_men: OverviewClub[];
  top_clubs_women: OverviewClub[];
  /** Самые титулованные: при равном наборе медалей — все, а не первый попавшийся. */
  top_medalists: OverviewMedalist[];
  top_medalists_male: OverviewMedalist[];
  top_medalists_female: OverviewMedalist[];
  high_point_awards: OverviewHighPoint[];
  /** Официальное награждение по регламенту серии турнира — РЯДОМ с High Point, по блоку на день.
   *  Пусто — карточки нет. Старый сервер поля не знает → undefined. */
  official_awards?: OverviewOfficialAwardsDay[];
  records: OverviewRecord[];
  /** Клубы, напечатанные в протоколе под прежним названием (Р97): id → текущее название.
   *  Карточки пишут название как в протоколе, «now: …» — по этой карте (`ClubNowProvider`). */
  club_now?: Record<string, string>;
}

export interface CompetitionHeaderProps {
  /** Заголовок источника (title из dataSourceSelected). */
  title: string;
  /** { competitionId } | { eventId } источника — для overview-API и Add media. */
  sourceParams: Record<string, string>;
  overview: CompetitionOverview | null;
  activeTab: CompetitionTab;
  onTabChange(tab: CompetitionTab): void;
  /** Число публичных медиа соревнования (бейдж таба Media); null — ещё не известно. */
  mediaCount: number | null;
  /** Число заявок стартового протокола (бейдж таба Start list); null — ещё не известно
   *  или таба нет (org_comp_id пуст). */
  startListEntries?: number | null;
}
