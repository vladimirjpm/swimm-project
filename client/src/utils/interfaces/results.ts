import type { CompetitionSource } from '../helpers/competition-source';

export interface ResultWrap {
    title?:string;
    /** Выбранное соревнование целиком. Список селектора зависит от фильтра страны, а открытое
     *  соревнование — нет: российский старт по ссылке открыт и при фильтре «Израиль». */
    source?: CompetitionSource;
    results?: Result[];
    is_masters?: boolean;
    is_award?: boolean;
    /** paged-режим: { eventId } | { competitionId } источника — нужен для Show more и рефетча по фильтрам. */
    sourceParams?: Record<string, string>;
    /** paged-режим: даты дней источника (dd/MM/yyyy, по возрастанию) — опции фильтра по дню. */
    day_dates?: string[];
    /** Курс источника из /api/competitions (`25m` | `50m` | `openwater`). Известен ДО результатов —
     *  по нему Swims открытой воды открывается без бассейнового умолчания «freestyle · 50m». */
    course?: string;
    /** Страна соревнования из /api/competitions (alpha-3); пусто — своя. Не задано (группа, прямая
     *  ссылка вне списка) — определяется по строкам, см. `competitionRegion`. */
    country?: string;
  }
  
  /** Поле `record` строки /api/results: класс — как у `UI_RecordBadge`, scope — ступень («13», «45-49»). */
  export interface ResultRecordMark {
    kind: 'national' | 'age' | 'masters';
    scope: string | null;
  }

  export interface Result {
    /** DB id заплыва — есть только у данных с /api/results, на статике отсутствует. */
    id?: number;
    /*group data*/
    /** Страна ПЛОВЦА (флаг), не соревнования. */
    country: string;
    /** Страна соревнования (alpha-3); нет поля — не задана, то есть своя. */
    competition_country?: string | null;
    competition: string;
    is_masters?:boolean;
    is_award?:boolean;
    /** Чемпионат (ручной флаг из админки, /api/results) — 🏆 у названия рисует `UI_CompetitionName`. */
    is_championship?: boolean;
    /** per-competition: показывать объединённую таблицу (с серверного /api/results) */
    show_combine_all_results?: boolean;
    age_group: string;
    date: string;
    /* многодневные соревнования (с серверного /api/results; на статике отсутствуют) */
    event_id?: number | null;
    event_name?: string | null;
    day_number?: number | null;
    sub_name?: string | null;
    event: string;
    event_style_name: string;
    event_style_len: string;
    event_style_gender: string;
    event_style_age: string;
    /**
     * Категория заплыва из протокола: 'open' | 'para' | 'mix' | возрастная ('17', '25-29').
     * null/undefined — данные импортированы до появления поля.
     *
     * В отличие от event_style_age НЕ производна от года рождения: в открытом заплыве
     * плывут разные возрасты, а паралимпийская программа идёт отдельно от основной.
     */
    event_category?: string | null;
    /**
     * Заплыв помечен как недостоверный — ошибка САМОГО протокола (docs/data-integrity.md).
     * Строку не прячем и не правим: протокол напечатан так, как напечатан. Но и молчать
     * нельзя — бессмыслица вроде 200 вольным за 1:53 у 13-летнего иначе выглядит как
     * достижение и получает бейдж рекорда. null/undefined — строка в порядке.
     */
    suspect_reason?: string | null;
    /**
     * Рекорд, установленный ЭТИМ заплывом (бейдж «★ REC·AGE 13»), — считает сервер по всему
     * соревнованию тем же детектором, что карточку New records (вариант A, 29.11.2026). Клиент
     * его не пересчитывает: экраны соревнования только показывают. null/нет — рекорда нет,
     * строка помечена (Р76) или выдача не привязана к соревнованию.
     */
    record?: ResultRecordMark | null;
    /** Курс: длина бассейна или открытая вода (`openwater`); пусто — курс неизвестен. */
    pool_type: '25' | '50' | '25m' | '50m' | 'openwater' | '';
    /*individual data*/
    swimmer_id?: number;
    position: number | null;
    position_age_group: number | null;
    heat: number;
    lane: number;
    last_name: string;
    first_name: string;    
    last_name_en: string;
    first_name_en: string;
    birth_year: number;
    /** Id клуба — для ссылки на /clubs/{id}. Опционален: у статических источников его нет. */
    club_id?: number;
    /** Клуб КАК НАПЕЧАТАН в протоколе (Р97): после переименования клуба — прежнее название. */
    club: string;
    club_en: string;
    /** Текущее название клуба, если `club` — прежнее (подсказка «now: …», `UI_ClubNowHint`). */
    club_now?: string | null;
    time: string;
    time_split: string;
    time_fail: boolean;
    time_fail_note: string | null;
    international_points: number;
    /**
     * Очки источника — пара-шкала (Р67): `international_points` тогда 0, строка пишет «para»
     * вместо числа (`HelperResults.pointsLabel`). С FINA такие очки не сравниваются.
     */
    para_points?: boolean;
    note?:string;

    /**
     * Клубные очки за заплыв — считает СЕРВЕР по правилу соревнования (Э6).
     * Клиент их только показывает: он не видит привязку соревнования к правилу и,
     * подбирая правило по дате, расходился с зачётом. Может отсутствовать у старых
     * статических источников — тогда работает локальный фоллбек (ClubPointsHelper).
     */
    club_points?: number;

    /** Клубные очки по объединённому месту дисциплины («Combine All Results»).
     *  null/undefined — соревнование объединённый зачёт не считает. */
    combined_club_points?: number | null;

    /** Части `club_points` в зачётах юниоров и взрослых — только у соревнования со схемой
     *  «юниоры + взрослые» (И-72), иначе null. Сумма пары = `club_points`. */
    club_points_youth?: number | null;
    club_points_adult?: number | null;

    /** Возрастная категория строки для клубного зачёта по категориям (ключ категории,
     *  `results-youth-team`). Считает сервер: возраст в сезоне, эстафета — по старшему из ног.
     *  null — возраст неизвестен, строка видна только в «All». */
    age_band?: string | null;

    /** Место в объединённом зачёте дисциплины по всему событию (считает сервер). */
    combined_place?: number | null;

    /** Протокольное место, сохранённое при включённом тоггле «Combine All Results»:
     *  в position тогда лежит объединённое (см. applyCombinedPositions). */
    position_original?: number | null;

    /** Этот заплыв — лучший у пловца в дисциплине за событие (считает сервер). */
    is_best_result?: boolean | null;

    /** Тип заплыва: 'prelim' | 'final'; null/undefined — единственный заплыв дисциплины
     *  за день (timed final) либо данные без признака. Место prelim-заплыва — ранжир
     *  сессии, не награда: бейдж места рисуется без медали (как non-award). */
    heat_type?: string | null;

    /** Раунд зачёта источника: 'timed-final' (утренний зачёт возрастных групп) | 'final'
     *  (финал первенства) | 'prelim'; null/undefined — источник раундов не различает.
     *  У чемпионата «мокдамот и финал» один пловец законно занимает первое место ДВАЖДЫ —
     *  в утреннем и вечернем зачёте, — поэтому строку помечает UI_RoundLabel. */
    round?: string | null;

    /* training-specific data */
    training?: TrainingInfo;

     /* === ДОБАВЛЕНО ДЛЯ RELAY (опционально) === */

    /** если true — это эстафета */
    is_relay?: boolean;
    
    /** название команды / клуба */
    relay_team_name?: string;
    /** имена пловцов клуба */
    relay_swimmers_name?: string;
    /** состав ног (RelayMembers) — матчить пловца к эстафете по нему, не по swimmer_id
     *  владельца строки (docs/relays.md); null/отсутствует у личных заплывов */
    member_swimmer_ids?: number[] | null;

    /** состав команды */
    relay_swimmers?: RelaySwimmer[];

    /* === ДОБАВЛЕНО ДЛЯ ГАЛЕРЕИ (опционально) === */
    gallery?: GalleryItem[];
  }
  export interface RelaySwimmer {
  order: number; // 1..4
  /** Id карточки ноги — приходит из API (RelayMembers); у легаси-JSON нет. */
  swimmer_id?: number;
  last_name: string;
  first_name: string;
  birth_year?: number;
  club?: string;
  /** Время этапа («00:30.25»); null — промежуточных у источника нет. */
  split_time?: string | null;
}
export interface GalleryItem {
  type: 'image' | 'video';

  sourceType?: 'youtube' | 'vimeo' | 'other';
  url?: string;
  code?: string;
  /**
   * Id медиа пользователя (Sys_UserMedia) — есть только у пользовательских медиа, пришедших с
   * сервера. Задан и не `isMine` — лайтбокс показывает «Report» (Р62). У медиа группы от тренера
   * (HubGroupMedia) и статики его нет — жаловаться там не на что.
   */
  mediaId?: number;
  /** Своё медиа зрителя — «Report» не показываем. Неизвестно (общие ленты) — решает сервер. */
  isMine?: boolean;
}

// Канонический wire-контракт медиа группы/тренировки (HubGroupMediaDto, snake_case).
// Единственное объявление — hub-groups-project/types.ts и хук управления его реиспользуют.
export interface HubGroupMediaItem {
  id: number;
  media_type: 'image' | 'video' | 'album';
  source_type: 'youtube' | 'vimeo' | 'album' | 'other';
  url: string;
  caption?: string | null;
  /** Id Sys_UserMedia — только у публикаций участников (id < 0) в `group.gallery`; для «Report». */
  media_id?: number | null;
}

/** Алиас для контекста тренировок (TrainingInfo.media) — форма та же. */
export type TrainingMediaItem = HubGroupMediaItem;

  export interface TrainingInfo {
  trainingId: number;            // уникальный ID тренировки
  sessionId?: number;             // настоящий PK Sys_TrainingSessions.Id (для медиа тренировки)
  trainingName: string;
  note?: string | null;          // заметка к тренировке (одна на сессию), напр. кто плыл в ластах
  set: number;                   // номер сета
  order: number;                 // порядок в сете
  interval?: number;             // интервал (секунд)
  intensity?: 'v1' | 'v2' | 'v3' | 'v4' | 'v5'| 'S'; // уровень интенсивности
  expected_time?: string;        // ожидаемое время

  /* biometrics (optional) */
  hrStart?: number;              // пульс в начале (bpm)
  hrEnd?: number;                // пульс в конце (bpm)

  isFins: boolean;               // использовались ласты
  isSnorkel: boolean;            // использовалась трубка
  isPaddles: boolean;            // использовались лопатки
  isBuoy: boolean;               // использовалась колобашка
  isBoard: boolean;              // использовалась доска
  /** Старт с прыжка (с тумбочки); false/нет — из воды или неизвестно (Р131, data-integrity.md). */
  isDive?: boolean;

  /** Медиа этой тренировочной сессии — одинаково у всех строк одной тренировки. */
  media?: TrainingMediaItem[];
}

export type TrainingGroup = {
  title: string;       // заголовок группы (имя или "Set X" или "All results")
  date: string;        // дата группы (может быть '')
  items: Result[];     // элементы в группе
  // опционально мета:
  name?: string;       // имя спортсмена (для groupByName)
  set?: number;        // номер сета (для groupBySet)
};
