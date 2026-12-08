// DTO публичного API групп (/api/hub-groups*) — ключи snake_case, как отдаёт сервер.

export interface HubGroupListItem {
  slug: string;
  name: string;
  name_en?: string | null;
  description?: string | null;
  icon_url?: string | null;
  location?: string | null;
  /** Alpha-3 код страны группы (ISR…), null — не задана. Флаг — через UI_FlagEmoji. */
  country?: string | null;
  club_name?: string | null;
  /** Официальная группа клуба (одобрена админом) — не путать с составом-watchlist. */
  is_official: boolean;
  member_count: number;
}

export interface HubGroupLink {
  kind: string; // whatsapp | telegram | instagram | site
  url: string;
}

export interface HubGroupMember {
  swimmer_id: number;
  name: string;
  name_en: string;
  birth_year: number;
  club_name?: string | null;
  role: 'member' | 'captain' | 'coach';
  /** Админ группы, чей аккаунт привязан к этому пловцу (сервер: HubGroupRosterOrder) — чип «admin». */
  is_admin?: boolean;
  /**
   * Пловец группы (Р71): завёл тренер, в федерации его нет, виден только своим. Приходит
   * отдельным личным запросом `/private-members`, страницы пловца у него нет — без ссылки.
   */
  is_private?: boolean;
}

export interface HubGroupBest {
  style_name: string;
  distance: string;
  pool_type?: string | null;
  gender: string;
  time_original: string;
  /** Ошибка протокола (И11). null — заплыв в порядке. */
  suspect_reason?: string | null;
  time_millisecond?: number | null;
  swimmer_id: number;
  swimmer_name: string;
  swimmer_name_en: string;
  /** День старта, где поставлен рекорд (Competitions.Id). */
  competition_id?: number;
  competition_name: string;
  date: string; // dd/MM/yyyy
  points: number;
}

/** Поля ResultDto, которые использует страница группы (полный контракт — server/ResultDto). */
export interface HubGroupRecentResult {
  id: number;
  competition: string;
  date: string; // dd/MM/yyyy
  event_style_name: string;
  event_style_len: string;
  pool_type?: string | null;
  position?: number | null;
  last_name: string;
  first_name: string;
  last_name_en: string;
  first_name_en: string;
  time: string;
  time_ms?: number | null;
  time_fail: boolean;
  /** Причина снятия («DQ / SW 4.4», «NS») — без неё у времени остаётся одна красная «*». */
  time_fail_note?: string | null;
  /** Ошибка протокола (И11): время, показанное без этого признака, выдаёт себя за чистое. */
  suspect_reason?: string | null;
  international_points: number;
  /** Входы единого правила медали (`HelperResults.isMedalPlace`). */
  is_award: boolean;
  heat_type?: string | null;
  round?: string | null;
  is_relay: boolean;
  relay_team_name?: string | null;
  /** Состав эстафеты текстом: строка принадлежит одной ноге, а плыла команда (docs/relays.md). */
  relay_swimmers_name?: string | null;
}

/**
 * Последний старт ростера ЦЕЛИКОМ — считает сервер (`HubGroupLastStartDto`). Резать его из
 * `recent_results` нельзя: лента обрезана до 25 строк, и на чемпионате её не хватает даже на
 * два дня из трёх.
 */
export interface HubGroupLastStart {
  competition_id: number;
  event_id?: number | null;
  name: string;
  date_from: string; // dd/MM/yyyy
  date_to: string;
  swims: number;
  golds: number;
  silvers: number;
  bronzes: number;
  /** Лучшие заплывы старта, уже отсортированы сервером: медали, места, снятые в конце. */
  rows: HubGroupRecentResult[];
}

/**
 * Строка списка стартов группы (таб Results, чип «Results»): турнир целиком — дни
 * многодневки сложены сервером, эстафеты по членству. Свежие сверху.
 */
export interface HubGroupCompetition {
  /** Последний день старта, в который плыл ростер. */
  competition_id: number;
  event_id?: number | null;
  name: string;
  /** Чемпионат (хоть один день турнира) — 🏆 у названия (`UI_CompetitionName`). */
  is_championship?: boolean;
  date_from: string; // dd/MM/yyyy
  date_to: string;
  swimmers: number;
  swims: number;
  golds: number;
  silvers: number;
  bronzes: number;
  /** Действующие рекорды группы, поставленные на этом старте. */
  records: number;
}

/**
 * Карточка ленты хайлайтов шапки группы (design_handoff_group_header).
 * Дискриминированный union по type; состав и порядок задаёт сервер
 * (HubGroupHighlightsBuilder) — клиент рендерит массив как есть.
 * Новый тип карточки = новый вариант union + ветка в HighlightCard.
 */
export type HubGroupHighlight =
  | { type: 'record'; badge: string; title: string; detail: string; url: string }
  | { type: 'medals'; badge: string; place: string; place_label: string;
      gold: number; silver: number; bronze: number; url: string }
  | { type: 'video'; label: string; duration?: string | null; thumb_url?: string | null; url: string }
  | { type: 'photo'; label: string; extra?: string | null; thumb_url?: string | null; url: string };

// Канонический тип медиа объявлен один раз в utils/interfaces/results.ts (HubGroupMediaItem).
import type { HubGroupMediaItem } from '../../utils/interfaces/results';
export type { HubGroupMediaItem };

/** Медиа members-слоя (тренерские разборы, 2B′) — GET /api/hub-groups/{slug}/media/members. */
export interface HubGroupMemberMediaItem {
  id: number;
  media_type: HubGroupMediaItem['media_type'];
  source_type: HubGroupMediaItem['source_type'];
  url: string;
  caption?: string | null;
  created_at: string;
  swimmer_id?: number | null;
  swimmer_name?: string | null;
  swimmer_name_en?: string | null;
  result_id?: number | null;
  /** «freestyle 100 · 01/07/2026 · Competition» — контекст заплыва-якоря. */
  result_label?: string | null;
  /** Соревнование заплыва-якоря — без него подпись некликабельна (routes.competitionSwims). */
  competition_id?: number | null;
}

/** Одно регулярное занятие недели: день ISO (1 = Mon … 7 = Sun), часы «HH:mm». */
export interface GroupTrainingSlot {
  day: number;
  start: string;
  end?: string | null;
}

/** Регулярное расписание группы (HubGroups.TrainingSchedule). */
export interface GroupTrainingSchedule {
  slots: GroupTrainingSlot[];
  place?: string | null;
  pool_type?: string | null;
  note?: string | null;
  /** Сколько дорожек обычно (1..12) — вид по дорожкам без плана (Ш3). */
  usual_lanes?: number | null;
  /** auto — план, иначе раскладка на лету; plan — только план; off — вида нет. */
  lane_view?: LaneViewMode | null;
  /** members — имена «кто идёт» видят все участники; coach — только управляющие. */
  who_is_coming?: WhoIsComing | null;
  /** Режим «сверху» (Ш4): не ответившему участнику «Are you coming?» над фото. */
  rsvp_top?: boolean | null;
  /** Кто добавляет видео к тренировкам (Е2): members — все участники; coach — только управляющие. */
  training_media?: TrainingMediaPolicy | null;
  /**
   * Кого новый план дорожек считает пришедшим (09.11.2026): everyone — весь состав, кроме
   * «Can't come» и перерывов; answered — раз на дату есть «Going», не ответившие в «Not today».
   */
  lane_presence?: LanePresence | null;
}

export type LaneViewMode = 'auto' | 'plan' | 'off';
export type LanePresence = 'everyone' | 'answered';
export type WhoIsComing = 'members' | 'coach';
export type TrainingMediaPolicy = 'members' | 'coach';

// ── Тренировки группы как записи (docs/plans/group-events-media-plan.md, Е1–Е3) ──
// GET/POST/PUT/DELETE /api/hub-groups/{id}/sessions — личное, управляющим и участникам.

export interface TrainingSessionMedia {
  id: number;
  media_type: 'image' | 'video' | 'album';
  source_type: 'youtube' | 'vimeo' | 'album' | 'other';
  url: string;
  caption?: string | null;
  /** Добавил сам зритель. */
  mine: boolean;
  /** Своё — автор, любое — управляющий. */
  can_delete: boolean;
  /** Добавил другой после того, как зритель открывал ленту (не старше 14 дней) — «NEW» (Т1б). */
  is_new?: boolean;
  /** Кто на видео — метка тренера («Who's in it»); null — вся группа. Метка, не авторство: прав не даёт. */
  swimmer?: TrainingMediaSwimmer | null;
  /** Отмеченный пловец — «мой» для зрителя (сам или семья): только подсветка плитки. */
  for_me?: boolean;
}

/** Пловец, отмеченный на видео тренировки; имя — иврит первым, `name_en` — фоллбек. */
export interface TrainingMediaSwimmer {
  id: number;
  name: string;
  name_en: string;
}

/** Показатели карточки тренировки (Т1а, Р2): объём ОДНОГО пловца и сколько записано. */
export interface TrainingSessionStats {
  /** Метры; клиент пишет `2.4 km`. */
  meters: number;
  swimmers: number;
}

/** Строка «You» (Т1а, Р4): мой быстрейший повтор в сете, помеченном тренером ★. */
export interface TrainingMyKey {
  set_no: number;
  order_no: number;
  swimmer_id: number;
  kind: 'me' | 'family';
  name: string;
  name_en: string;
  distance: string;
  style: string;
  /** Время как записано — тренировочный замер (И11 к нему не применяется). */
  time: string;
}

/**
 * Тип тренировки — фиксированный список сайта (решение Влада 01.10.2026), зеркало серверного
 * `TrainingSessionType`. Подписи и значки — `components/trainings/training-types.ts`.
 */
export type TrainingType = 'swim' | 'technique' | 'dryland' | 'open-water' | 'test-set' | 'other';

export interface TrainingSession {
  id: number;
  /** yyyy-MM-dd */
  date: string;
  /** «HH:mm»; null — не задано. */
  start?: string | null;
  /** Название от тренера («Underwater filming»). */
  title?: string | null;
  /** План из источника у залитых скриптом («200->2x100»). */
  plan?: string | null;
  note?: string | null;
  pool_type?: string | null;
  /** Тип; у ответов до 01.10.2026 поля нет — читать через `trainingTypeOf`. */
  type?: TrainingType;
  /** Записаны времена: дату и бассейн не поменять, удалить нельзя. */
  has_results: boolean;
  created_in_app: boolean;
  media: TrainingSessionMedia[];
  /** null — времён нет (карточка без показателей). */
  stats?: TrainingSessionStats | null;
  /** Ключевой сет — ★ тренера; null — не помечен. */
  key_set_no?: number | null;
  /** «Ask who's coming» (Р9): разовое занятие — тренировка в Next, на неё отвечают. */
  asks_rsvp?: boolean;
  /** null — ★ нет или моих повторов в сете нет: строки «You» нет. */
  my_key?: TrainingMyKey | null;
}

export interface TrainingSessionList {
  sessions: TrainingSession[];
  can_manage: boolean;
  can_add_media: boolean;
  /** Медиа других после `PUT …/sessions/seen` зрителя (не старше 14 дней) — акцентная метка (Т1б). */
  new_media_count?: number;
}

/** Строка «Sets & times»: `1.1 · имя · время · V3 · уровень` (5a #4). */
export interface TrainingSetRow {
  order_no: number;
  swimmer_id: number;
  name: string;
  name_en: string;
  distance: string;
  style: string;
  /** null — повтор без замера. */
  time: string | null;
  /** v1..v5; null — не задана. */
  intensity: string | null;
  /** Старт с прыжка (Р131, data-integrity.md); false/нет — из воды или неизвестно. */
  dive?: boolean;
  level: { id: number; rank: number; name: string; color?: string | null } | null;
  /** Мой пловец (сам или семья) — подсветка и фильтр «Me». */
  mine: boolean;
}

export interface TrainingSet {
  set_no: number;
  /** Помечен тренером ★. */
  is_key: boolean;
  rows: TrainingSetRow[];
}

/** `GET /api/hub-groups/{id}/sessions/{sid}/sets` — лениво при раскрытии (Т1а). */
export interface TrainingSessionSets {
  session_id: number;
  key_set_no: number | null;
  /** Управляющий — может ставить ★. */
  can_manage: boolean;
  sets: TrainingSet[];
}

export interface TrainingSessionInput {
  date: string;
  title: string;
  start?: string | null;
  note?: string | null;
  pool_type?: string | null;
  /** Не прислали — при создании swim, при правке не меняется. */
  type?: TrainingType;
  /**
   * «Ask who's coming» (Р9). Не прислали — при создании false, при правке не меняется. Поставить
   * можно только тренировке с началом и датой не раньше сегодняшней; снять — всегда.
   */
  asks_rsvp?: boolean;
}

export interface TrainingSessionMediaInput {
  media_type: TrainingSessionMedia['media_type'];
  source_type: TrainingSessionMedia['source_type'];
  url: string;
  caption?: string | null;
  /** «Who's in it» — только управляющий; null / не задан — вся группа. */
  swimmer_id?: number | null;
}

/** Ближайшее занятие — СЧИТАЕТ СЕРВЕР в поясе Израиля, клиент только рисует. */
export interface NextTraining {
  /** Ключ занятия `yyyy-MM-dd-HHmm` — адрес ответов (`/api/hub-groups/{id}/rsvp/{id}`). */
  id?: string;
  /** yyyy-MM-dd */
  date: string;
  start: string;
  end?: string | null;
  place?: string | null;
  pool_type?: string | null;
  // Р9 (разовые занятия и отмены) — только в приватном списке `GET /api/hub-groups/{id}/next-trainings`;
  // в кэшируемом ответе страницы группы их нет.
  /** Название разовой тренировки; у занятия по расписанию — нет. */
  title?: string | null;
  type?: TrainingType | null;
  /** Id тренировки (`Sys_TrainingSessions`), если у занятия она есть. */
  training_id?: number | null;
  /** Занятие только разовое: такого слота в расписании нет. */
  one_off?: boolean;
  /** Отменено тренером: остаётся в списке с пометкой «Cancelled», ответить нельзя. */
  cancelled?: boolean;
  cancel_reason?: string | null;
}

/**
 * Прошедшее занятие в списке «Past» тренера (CF9 docs/plans/trainings-coach-flow-plan.md) —
 * `GET /api/hub-groups/{id}/past-trainings`. Управляющему — занятия с ответами или планом и счётчики
 * (сколько ответило; знаменателя нет: состав группы с тех пор мог поменяться). Участнику (решение Влада
 * 26.11.2026) — только занятия с опубликованным планом и БЕЗ счётчиков: `yes / maybe / no` нет.
 */
export interface PastTraining {
  session: NextTraining;
  yes?: number;
  maybe?: number;
  no?: number;
}

/**
 * Строка inbox-а модерации (GroupPublicationInboxItemDto, snake_case):
 * GET /api/hub-groups/{id}/media/publications. ⚠ Только модераторам — в ней владелец медиа.
 * Ленты зрителя (GET .../media/published?level=...) отдают {@link PublishedMediaItem}.
 */
export interface GroupPublicationItem {
  id: number;
  level: 'public' | 'members';
  status: 'pending' | 'approved' | 'rejected';
  created_at: string;
  media_type: HubGroupMediaItem['media_type'];
  source_type: HubGroupMediaItem['source_type'];
  url: string;
  owner_user_id: number;
  owner_email: string;
  /** Id медиа (Sys_UserMedia). */
  media_id?: number;
  /** Жалобы «Report» (Р62): null | under_review (спрятано до решения админа сайта) | removed. */
  moderation_state?: 'under_review' | 'removed' | null;
  /** Открытые жалобы: причина → сколько. Без имён и текста — их видит только админ сайта. */
  open_reports?: Record<string, number>;
  swimmer_id?: number | null;
  swimmer_name?: string | null;
  result_id?: number | null;
  result_label?: string | null;
  /** Соревнование медиа: день заплыва, либо само соревнование у медиа без заплыва. */
  competition_id?: number | null;
}

/**
 * Одобренная публикация в ленте зрителя (PublishedMediaItemDto): GET .../media/published
 * (public и members). Без владельца медиа — кто подал, знают только модераторы.
 */
export interface PublishedMediaItem {
  /** Id ПУБЛИКАЦИИ (не медиа). */
  id: number;
  /** Id медиа (Sys_UserMedia) — для жалобы «Report» (Р62). */
  media_id?: number;
  media_type: HubGroupMediaItem['media_type'];
  source_type: HubGroupMediaItem['source_type'];
  url: string;
  swimmer_id?: number | null;
  swimmer_name?: string | null;
  result_id?: number | null;
  result_label?: string | null;
  /** Соревнование медиа: день заплыва, либо само соревнование у медиа без заплыва. */
  competition_id?: number | null;
}

export interface HubGroupStanding {
  swimmer_id: number;
  name: string;
  name_en: string;
  role: 'member' | 'captain' | 'coach';
  swims: number;
  golds: number;
  silvers: number;
  bronzes: number;
  club_points: number;
  best_fina: number;
}

export interface HubGroupDetails {
  /** Числовой id — для самозаписи; 0 у виртуального «избранного». */
  id: number;
  slug: string;
  name: string;
  name_en?: string | null;
  description?: string | null;
  icon_url?: string | null;
  cover_image_url?: string | null;
  /** Фото шапки, УЖЕ разрешённое сервером (указатель hero.mediaId → обложка). */
  hero_image_url?: string | null;
  /** Фото шапки для телефона (4:3), УЖЕ разрешённое сервером; null — полоса из десктопного. */
  hero_image_mobile_url?: string | null;
  /** Сырой url мобильного фото (колонка) — его правит форма Admin. */
  cover_image_mobile_url?: string | null;
  /** Какое медиа помечено мобильным фото шапки; null — берётся колонка. */
  hero_mobile_media_id?: number | null;
  /** Показывать блок фото (настройка hero.show). */
  show_hero_image?: boolean;
  /** Какое медиа помечено фото шапки; null — берётся обложка. */
  hero_media_id?: number | null;
  /** Id Sys_UserMedia фото шапки, если оно из публикации участника, — для «Report» в лайтбоксе. */
  hero_user_media_id?: number | null;
  location?: string | null;
  /** Alpha-3 код страны группы (ISR…), null — не задана. Флаг — через UI_FlagEmoji. */
  country?: string | null;
  club_name?: string | null;
  /** Официальная группа клуба (одобрена админом) — не путать с составом-watchlist. */
  is_official: boolean;
  /**
   * Доверенная группа (Р56: флаг «Trusted» или официальная): её public-медиа видны всем и в
   * протоколе, и на карточке пловца. false — таб Admin показывает управляющим сообщение Р58.
   */
  is_trusted?: boolean;
  /** open | approval — политика самозаписи (кнопка «Вступить» vs «Подать заявку»). */
  join_policy?: 'open' | 'approval';
  /** Группа только для участников (§6-6). Участник видит её целиком, с пометкой. */
  is_private?: boolean;
  /**
   * Заглушка для НЕ-участника приватной группы: только имя, иконка и как вступить (заявкой) —
   * ни состава, ни результатов, ни медиа. Массивы в ней пустые.
   */
  members_only?: boolean;
  /** Клуб, на который подписана группа (состав из клуба); null — подписки нет. */
  followed_club_id?: number | null;
  followed_club_name?: string | null;
  /**
   * Официальная группа клуба подписки, если это не эта группа: копию клуба открыли по ссылке
   * мимо каталога — шапка показывает, где «лицо клуба» (П4 плана подписки).
   */
  official_group_slug?: string | null;
  official_group_name?: string | null;
  links: HubGroupLink[];
  is_virtual: boolean;
  members: HubGroupMember[];
  recent_results: HubGroupRecentResult[];
  /** Последний старт целиком; null — ростер ещё не плыл. */
  last_start?: HubGroupLastStart | null;
  bests: HubGroupBest[];
  /** Лучшее по той же оси, но за текущий сезон (`season_label`). Старый сервер не шлёт. */
  season_bests?: HubGroupBest[];
  /** Все старты ростера, свежие сверху. Старый сервер поля не шлёт — отсюда `?`. */
  competitions?: HubGroupCompetition[];
  season_label: string;
  standings: HubGroupStanding[];
  /** Публичная галерея группы (HubGroupMedia с TrainingId == null). */
  gallery: HubGroupMediaItem[];
  /** Лента хайлайтов шапки; пустая/отсутствует — модуль скрыт (старый вид шапки). */
  highlights?: HubGroupHighlight[];
  /** Регулярное расписание; null/отсутствует — не заведено, слоты шапки скрыты. */
  training_schedule?: GroupTrainingSchedule | null;
  /** Ближайшее занятие по расписанию (считает сервер). */
  next_training?: NextTraining | null;
  /** До трёх ближайших занятий (первое = `next_training`) — вид Next таба Trainings (Т1б). */
  next_trainings?: NextTraining[];
}

// ── Уровни пловцов группы (docs/plans/lane-plans-plan.md, L1) ─────────────────
// GET/PUT /api/me/hub-groups/{id}/levels — только управляющим; camelCase, как весь /api/me.

export interface HubGroupLevel {
  id: number;
  /** 1 — сильнейший; сервер нумерует по порядку списка. */
  rank: number;
  name: string;
  description?: string | null;
  /** «#rrggbb»; null — цвет по рангу (`levelColor`). */
  color?: string | null;
  /** Сколько подуровней: 1 — нет, 2..5 — «Advanced 1», «Advanced 2»… (порядок перелива). */
  subLevels?: number;
  /** Пловцов состава на этом уровне. */
  swimmerCount: number;
  /** Аккаунтов-участников на этом уровне (Ш3.1). */
  accountCount?: number;
}

export interface HubGroupLevelSwimmer {
  swimmerId: number;
  /** Иврит по умолчанию, EN — фоллбек. */
  name: string;
  nameEn: string;
  /** Имя и фамилия порознь (иврит, без ивритского — английские) — короткая подпись в редакторе дорожек. */
  firstName?: string;
  lastName?: string;
  birthYear: number;
  gender?: string | null;
  clubName?: string | null;
  levelId: number | null;
  /** Подуровень (1 — верхний); null — не задан или у уровня подуровней нет. */
  subLevel?: number | null;
}

/** Активный участник-аккаунт со своим уровнем — действует, когда у него нет пловца на дорожке. */
export interface HubGroupLevelAccount {
  userId: number;
  name: string;
  /** Метка тренера (за какого пловца аккаунт); null — не привязан. */
  swimmerId: number | null;
  levelId: number | null;
}

export interface HubGroupLevels {
  levels: HubGroupLevel[];
  swimmers: HubGroupLevelSwimmer[];
  accounts?: HubGroupLevelAccount[];
}

// ── План дорожек (docs/plans/lane-plans-plan.md, L2–L3) ──────────────────────
// /api/hub-groups/{id}/lane-plans — snake_case (его читают и участники).

export type LanePlanStatus = 'draft' | 'published';

export interface LanePlanSummary {
  /** yyyy-MM-dd */
  date: string;
  /** Начало занятия «HH:mm» (CF5); `null` — план дня без занятия (архив, только чтение). */
  start?: string | null;
  /**
   * Ключ занятия плана `yyyy-MM-dd-HHmm` — тот же, что у ответов, и адрес плана; `null` — план дня
   * без занятия (адрес — дата). Ключ для запросов — `planKey()` из `lane-plan-key.ts`.
   */
  session_id?: string | null;
  status: LanePlanStatus;
  lane_count: number;
  /** Лимит людей на дорожку (перелив по подуровням); null — без лимита. */
  max_per_lane?: number | null;
  /** Сколько дорожек Auto-arrange всегда оставляет пустыми про запас. */
  reserved_lanes?: number;
}

/** Что случилось с опубликованным планом (CF8 потока тренера): лента «Since publishing». */
export type LanePlanEventKind = 'published' | 'going' | 'cant_come' | 'moved'
  /** «Not racing» (этап 3 потоков): отказался от заплывов и переехал на обычную дорожку. */
  | 'not_racing'
  /** «Race after all»: вернулся в участники заплывов; место то же (откуда = куда). */
  | 'racing';

/**
 * Строка ленты «Since publishing» (`GET …/lane-plans/{sessionId}/events`, только управляющему).
 * Место: `null` — не в плане («Not today»), `0` — Unassigned, N — дорожка N.
 */
export interface LanePlanEvent {
  id: number;
  /** ISO, UTC. */
  at: string;
  kind: LanePlanEventKind;
  swimmer_id: number | null;
  name: string;
  name_en: string;
  from_lane: number | null;
  to_lane: number | null;
  /** У `published`: сколько людей стояло на дорожках. */
  on_lanes: number | null;
  /** Ответ поставил тренер за человека. */
  by_coach: boolean;
  /** Кто сделал; `null` — аккаунт удалён. */
  actor_name: string | null;
  /** Сделал сам смотрящий — «You …». */
  by_me: boolean;
}

export interface LanePlanLevel {
  id: number;
  rank: number;
  name: string;
  color?: string | null;
}

export interface LanePlanSwimmer {
  swimmer_id: number;
  /** Иврит по умолчанию, EN — фоллбек. */
  name: string;
  name_en: string;
  birth_year: number;
  /** ТЕКУЩИЙ уровень пловца в группе (не снимок). */
  level_id?: number | null;
  /** ТЕКУЩИЙ подуровень (1 — верхний); null — не задан. */
  sub_level?: number | null;
  /** Ушёл из состава — в плане остался (план — снимок). */
  left_group?: boolean;
  /** На перерыве в день плана (Ш3.1): в Unassigned новой раскладки не кладётся. */
  on_break?: boolean;
  /** Закреплён на дорожке (тренер перенёс руками, CF2): Auto-arrange не двигает. Только управляющему. */
  pinned?: boolean;
  /**
   * Заплыв на дорожке (потоки занятия, этап 3) — клетка сетки потока «заплывы»; нет — стоит списком.
   * Управляющему — как сохранён (действует ли клетка при нынешнем workout, решает `heats/heat-grid.ts`),
   * участнику — только действующий.
   */
  heat_no?: number | null;
}

export interface LanePlanLane {
  lane_no: number;
  level?: LanePlanLevel | null;
  workout?: string | null;
  /** В порядке дорожки: первый ведёт. */
  swimmers: LanePlanSwimmer[];
}

export interface LanePlan {
  date: string;
  /** См. `LanePlanSummary.start`. */
  start?: string | null;
  /** См. `LanePlanSummary.session_id`. */
  session_id?: string | null;
  status: LanePlanStatus;
  lane_count: number;
  max_per_lane?: number | null;
  /** Сколько дорожек Auto-arrange всегда оставляет пустыми про запас. */
  reserved_lanes?: number;
  note?: string | null;
  updated_at: string;
  /** Workout занятия (CF6) — только управляющему; участнику — `level_workout` в виде по дорожкам. */
  workout?: Workout | null;
  lanes: LanePlanLane[];
  unassigned: LanePlanSwimmer[];
  /** Только управляющему; участнику — пустой. */
  not_today: LanePlanSwimmer[];
  can_edit: boolean;
  /**
   * «Мои» пловцы этого плана — карточка «Your lane». Только подсветка, прав не даёт:
   * `me` — сам зритель, `family` — за кого он смотрит. Сперва `me`.
   */
  my_swimmers: {
    swimmer_id: number;
    kind: 'me' | 'family';
    /**
     * С какой дорожки тренер перенёс пловца в опубликованном плане после того, как зритель
     * открывал Lanes (`PUT …/lane-plans/seen`) — золотая метка (Т1б). null — не переносили / видел.
     */
    moved_from_lane?: number | null;
  }[];
}

// ── Workout занятия (docs/plans/trainings-coach-flow-plan.md, §5.5, CF6) ────────
// Один документ при плане дорожек, публикуется с ним. Метры не хранятся — считает клиент
// (`trainings/workout/workout-totals.ts`).

/** Ячейка уровня: время выхода строкой («:35», «1:40», «rest :20») и своё число повторов. */
export interface WorkoutCell {
  send_off?: string | null;
  /** Перекрывает `reps` строки для этого уровня («3 או 100X4»). */
  reps?: number | null;
}

export interface WorkoutLine {
  reps: number;
  /**
   * Как печатать повторы на листе: запись тренера диапазоном, без скобок («2-3» у строки «200X2-3»).
   * Лист ставит «(2-3)×200» вместо «3×200»; сайт — серой подписью рядом, «3×200 (2-3)»; в подсчёте метров работает
   * `reps`. Нет — печатается число.
   */
  reps_print?: string | null;
  /** Метров в повторе; null — строка без дистанции (отдых, пояснение). */
  distance?: number | null;
  text?: string | null;
  /** «2V», «2-3V». */
  intensity?: string | null;
  /** Ключ — id уровня группы (строкой, как в JSON). */
  per_level?: Record<string, WorkoutCell> | null;
}

export interface WorkoutSet {
  title?: string | null;
  /** Повтор сета целиком; 1 — один раз. */
  repeat: number;
  /** null — сет плывут все уровни; список — только названные. */
  level_ids?: number[] | null;
  /** Главный сет (תרגיל מרכזי): отмечает тренер галочкой «Main set»; главных может быть несколько. */
  main?: boolean;
  /** Ключ потока (`Workout.streams`), которому принадлежит сет; нет — сет плывут все потоки. */
  stream?: string | null;
  /**
   * «Timed» (этап 4 потоков): строки сета — старты заплывов, по ним тренер вводит результаты в сетке.
   * Только у сета потока «заплывы» — у остальных сервер галочку снимает. false не хранится.
   */
  timed?: boolean;
  lines: WorkoutLine[];
}

/**
 * Поток занятия (01.12.2026, «אימון תחרויות»): в одном занятии идут две программы — заплывы на
 * дорожках 3–7 и обычная тренировка на 1, 2, 8, — и кто в какой, от уровня не зависит. Поток —
 * название и номера его дорожек; уровень отбирает сеты и времена уже внутри потока.
 */
export interface WorkoutStream {
  key: string;
  title?: string | null;
  /** Номера дорожек плана; дорожка — не более чем в одном потоке. */
  lanes: number[];
  /**
   * Вид потока (этап 3): `race` — «заплывы»: на его дорожках люди стоят клетками сетки «заплыв ×
   * дорожка», а не списком. Нет — обычный поток.
   */
  kind?: 'race' | null;
  /** Число заплывов потока «заплывы» (1..20); у обычного потока нет. */
  heats?: number | null;
}

export interface Workout {
  note?: string | null;
  sets: WorkoutSet[];
  /** Потоки занятия; нет — один workout на всех. В версии уровня (`level_workout`) их уже нет. */
  streams?: WorkoutStream[] | null;
}

/** `GET …/lane-plans/{date}/publish-check`: кто мешает опубликовать (решение 10 потока тренера). */
export interface LanePlanPublishCheck {
  blockers: { swimmer_id: number; name: string; name_en: string }[];
}

export interface LanePlanInput {
  lane_count: number;
  /** Лимит людей на дорожку; null — без лимита (перелива по подуровням нет). */
  max_per_lane: number | null;
  /** Сколько дорожек Auto-arrange всегда оставляет пустыми про запас. */
  reserved_lanes: number;
  note: string | null;
  lanes: { lane_no: number; level_id: number | null; workout: string | null }[];
  /** Порядок в массиве = порядок внутри дорожки; кого нет — «Not today». `heat_no` — клетка сетки заплывов. */
  swimmers: { swimmer_id: number; lane_no: number | null; pinned?: boolean; heat_no?: number | null }[];
}

// ── Ответы «иду / не приду» (docs/plans/entity-hero-roles-plan.md, Ш2) ──────────
// GET/PUT /api/hub-groups/{id}/rsvp/{session} — личный ответ, только участникам и управляющим.

export type RsvpAnswer = 'yes' | 'maybe' | 'no';
export type RsvpNote = 'late' | 'first-hour' | 'leaving-early';

/** Человек в списке тренера: аккаунт (`user_id`) или пловец группы без аккаунта (`swimmer_id`, Р73). */
export interface TrainingRsvpPerson {
  user_id: number | null;
  /** Пловец группы — за него отвечает только тренер. */
  swimmer_id?: number | null;
  name: string;
  /** Имя без фамилии — подпись в ряду «кто идёт» шапки (08.12.2026); нет — `name`. */
  first_name?: string | null;
  gender?: 'male' | 'female' | null;
  /** null — не ответил. */
  answer: RsvpAnswer | null;
  note?: RsvpNote | null;
  set_by_coach: boolean;
  /** На перерыве в день занятия (Ш3.1). */
  on_break?: boolean;
  /** «Не тренируется с группой» (Р74): вне знаменателя, пока не ответит; ответ статус не снимает. */
  not_training?: boolean;
  /** Сам вернулся с перерыва недавно — сколько дней был на нём. */
  back_after_days?: number | null;
  /** «Not racing»: отказался от заплывов занятия (этап 3 потоков); Auto-fill его в клетку не ставит. */
  race_opt_out?: boolean;
  /**
   * Пловец состава, которым человек стоит в группе (CF4): у аккаунта — метка тренера / привязка /
   * «Me», у пловца без аккаунта — он сам; null — аккаунт ни с кем не связан.
   */
  linked_swimmer_id?: number | null;
  /** Имя связанного пловца — «Account: linked to …» карточки человека. */
  linked_swimmer_name?: string | null;
  /** Уровень в группе: пловца, иначе аккаунта. */
  level_id?: number | null;
  sub_level?: number | null;
}

/** Место пловца в плане дорожек (CF4): нет в плане — «Not today»; `lane_no` null — Unassigned. */
export interface LanePlace {
  in_plan: boolean;
  lane_no: number | null;
  order_no: number;
  pinned: boolean;
  /** Заплыв на дорожке (этап 3 потоков); нет — стоит списком. */
  heat_no?: number | null;
}

/** Ответ сдвинул пловца в плане дорожек даты (§5.3 плана trainings-coach-flow) — тост и Undo. */
export interface LaneChange {
  swimmer_id: number;
  before: LanePlace;
  after: LanePlace;
}

export interface TrainingNeedPerson {
  user_id: number | null;
  swimmer_id: number | null;
  name: string;
  /** Подсказка «Who is this?»: «Me» человека в составе, иначе совпадение по имени. */
  suggested_swimmer_id: number | null;
}

/** Полоса «Needs you» рабочего стола (CF4) — только управляющему; считает сервер. */
export interface TrainingNeeds {
  /** Идущие пловцы без уровня (и не стоящие на дорожке руками). */
  no_level: TrainingNeedPerson[];
  /** Дорожки плана сверх «Max per lane». */
  over_lanes: { lane_no: number; count: number; max: number }[];
  /** Ожидающие заявки на вступление. */
  requests: TrainingNeedPerson[];
  /** Аккаунты без связи с пловцом. */
  unlinked: TrainingNeedPerson[];
}

/** Человек в бассейне вида по дорожкам (Ш3.2). Поля null — имя скрыто («Who's coming: coach»). */
export interface TrainingLanePerson {
  user_id: number | null;
  swimmer_id: number | null;
  name: string | null;
  /** Имя без фамилии — подпись плашки на дорожке (08.12.2026); нет — плашка показывает `name`. */
  first_name?: string | null;
  gender: 'male' | 'female' | null;
  /**
   * «не уверен» тоже занимает место — рисуется пунктиром. Пусто — зритель на своей дорожке
   * прошедшего занятия, на которое не отвечал (стоит по плану, 26.11.2026).
   */
  answer: 'yes' | 'maybe' | '';
  note?: RsvpNote | null;
  is_me: boolean;
  /** Сколько аккаунтов называют себя этим пловцом; 2+ — «2 claim». */
  claims: number;
}

export interface TrainingLane {
  lane_no: number;
  level: LanePlanLevel | null;
  /** Старое текстовое задание дорожки (до CF6). */
  workout?: string | null;
  /**
   * Workout занятия в версии уровня этой дорожки (CF6) — только на своей дорожке зрителя: сеты его
   * уровня, в ячейках — только его время. null — нет. Управляющему и участнику на ПРОШЕДШЕМ
   * занятии (26.11.2026) — на каждой дорожке.
   */
  level_workout?: Workout | null;
  /** Поток дорожки у workout с потоками — приходит вместе с `level_workout`; нет — потоков нет. */
  stream?: { key: string; title?: string | null; kind?: 'race' | null } | null;
  people: TrainingLanePerson[];
}

export interface TrainingLaneView {
  /** plan — план тренера; auto — раскладка на лету; water — дорожек не знаем, одна «вода». */
  source: 'plan' | 'auto' | 'water';
  lane_count: number;
  lanes: TrainingLane[];
  no_lane: TrainingLanePerson[];
  names_hidden: boolean;
  /**
   * Сетки заплывов опубликованного плана (этап 3 потоков): потоки «заплывы», где занята хотя бы одна
   * клетка. Нет — занятие выглядит как без заплывов. Клетки — из плана, не из ответов.
   */
  races?: TrainingRace[] | null;
}

/** Сетка «заплыв × дорожка» одного потока «заплывы»; последний заплыв — самый быстрый. */
export interface TrainingRace {
  key: string;
  title?: string | null;
  heats: number;
  /** Дорожки потока по возрастанию — столбцы сетки. */
  lanes: number[];
  cells: TrainingRaceCell[];
}

/** Старт заплывов (этап 4 потоков): строка сета «Timed» потока «заплывы». */
export interface RaceStart {
  /** Ключ потока — у каждой сетки свои старты. */
  stream: string;
  /** Номер старта в потоке (1..) — им же старт называют при записи. */
  no: number;
  distance: number;
  /** Место во временах тренировки: «Sets & times» покажет старт как «set.order». */
  set: number;
  order: number;
}

/** Время пловца на старте (старт — пара `set` + `order`). Клетку ответ не называет: время — пловца. */
export interface RaceTime {
  swimmer_id: number;
  set: number;
  order: number;
  /** Как записано: «1:29», «0:32.3». */
  time: string;
  time_ms: number | null;
  /** Имя стиля: freestyle, backstroke, breaststroke, butterfly, individual_medley. */
  style: string;
  /** Старт с прыжка (Р131); false — из воды или неизвестно. */
  dive: boolean;
}

/** Ответ `GET …/lane-plans/{key}/race-times`: старты и времена заплывов занятия. */
export interface RaceTimes {
  starts: RaceStart[];
  times: RaceTime[];
  /** Зритель может вводить: управляющий и занятие не в будущем. */
  can_enter: boolean;
  /** Почему управляющему вводить нельзя (занятие ещё впереди). */
  blocked?: string | null;
}

/** Одно время в записи `PUT …/race-times/{swimmerId}`: `time: null` — стереть результат старта. */
export interface RaceTimeEntry {
  no: number;
  time: string | null;
  style?: string;
  dive?: boolean;
}

export interface TrainingRaceCell {
  heat_no: number;
  lane_no: number;
  /** null — имя скрыто («Who's coming: coach»), клетка просто занята. */
  swimmer_id: number | null;
  name: string | null;
  /** Клетка зрителя. */
  is_me: boolean;
}

export interface TrainingRsvp {
  session_id: string;
  /** yyyy-MM-dd */
  date: string;
  start: string;
  end?: string | null;
  /** Занятие отменено тренером (Р9): ответить нельзя, ответы на месте. */
  cancelled?: boolean;
  cancel_reason?: string | null;
  /** Название и тип разового занятия — для шапки; у занятия по расписанию нет. */
  title?: string | null;
  type?: TrainingType | null;
  yes: number;
  maybe: number;
  no: number;
  /** Активные участники-аккаунты и пловцы группы без аккаунта — знаменатель полосы. */
  total: number;
  mine: {
    answer: RsvpAnswer; note?: RsvpNote | null; set_by_coach: boolean;
    /** «Not racing»: идёт, но в заплывах не участвует (этап 3 потоков). */
    race_opt_out?: boolean;
  } | null;
  is_member: boolean;
  can_manage: boolean;
  can_answer: boolean;
  /** Только управляющему. */
  people: TrainingRsvpPerson[] | null;
  /** Зритель на перерыве в день занятия: «Going» его снимет. */
  on_break?: boolean;
  /** Зритель «не тренируется с группой» (Р74): ответить может, статус останется. */
  not_training?: boolean;
  /** yyyy-MM-dd — последний день перерыва зрителя; null — бессрочно. */
  break_until?: string | null;
  /** Вид по дорожкам (Ш3.2); null — выключен у группы или «только план», а плана нет. */
  lane_view?: TrainingLaneView | null;
  /** «Needs you» — только управляющему. */
  needs?: TrainingNeeds | null;
  /** Только в ответе PUT: ответ сдвинул пловца в плане дорожек. */
  lane_change?: LaneChange | null;
  /** У занятия есть поток «заплывы» (этап 3 потоков): управляющему — по любому плану, участнику — по опубликованному. */
  has_races?: boolean;
}

// ── «On break» (Ш3.1) — GET/PUT /api/hub-groups/{id}/breaks, личное ──────────────

export interface HubGroupBreak {
  user_id: number | null;
  swimmer_id: number | null;
  name: string;
  /** yyyy-MM-dd */
  since: string;
  /** yyyy-MM-dd — последний день; null — бессрочно. */
  until: string | null;
  set_by_coach: boolean;
  back_after_days?: number | null;
  /** break | not_training (Р74). */
  kind?: 'break' | 'not_training';
}

export interface HubGroupBreaks {
  mine: HubGroupBreak | null;
  /** Только управляющему. */
  breaks: HubGroupBreak[] | null;
  returns: HubGroupBreak[] | null;
  /** «Не тренируется с группой» (Р74) — всем своим: пометка серым в Following. */
  not_training?: HubGroupBreak[];
  can_manage: boolean;
}

/**
 * Статус человека в группе (Р74, Влад 30.09.2026): active — в строю, break — перерыв,
 * not_training — в группе, но с ней не тренируется (только тренер). «Inactive» — не здесь: это
 * скрытие строки состава (`…/members/by-swimmer/{id}/excluded`).
 */
export type PersonStatus = 'active' | 'break' | 'not_training';

/** Запись статуса: `status` (новое) или старый флаг `on_break`; без субъекта — себе. */
export interface BreakInput {
  status?: PersonStatus;
  on_break?: boolean;
  until?: string | null;
  user_id?: number | null;
  swimmer_id?: number | null;
}
