// Заплыв в виде, нужном карточке соревнования (`UI_SwimCard` / `UI_SwimCardRow`) и расчёту меток
// (`swim-marks.ts`): без медиа и реакций. `MySwimDto` (My media) расширяет его своими полями, поэтому
// строки `/api/me/swims` годятся сюда как есть; попапы страницы пловца кормят карточку тем же DTO.
// Вынесено из `my-media-project/use-my-swims.ts` (К2, 04.12.2026) — общий блок не должен
// импортировать тип из фичи.

export interface SwimCardSwim {
  result_id: number;
  swimmer_id: number;
  /** Клуб строки результата — на момент заплыва (у эстафеты — клуб команды). */
  club_id: number;
  /** Ивритское название клуба — для `UI_ClubLogo` в шапке карточки. */
  club_name: string;
  competition_id: number;
  /** Событие многодневки (дни — разные competition_id); null — однодневное. */
  event_id: number | null;
  competition_name: string;
  /** dd/MM/yyyy */
  competition_date: string;
  pool_type: string;
  /** Канонический таб соревнования — для плитки CompetitionTile в шапке карточки. */
  category: 'kids8_11' | 'young11_14' | 'juniors' | 'adults' | 'masters' | null;
  /** Чемпионат Израиля (флаг админки) — кубок в плитке. */
  is_championship: boolean;
  /** Публичный адрес значка серии турнира (`/api/series-emblems/…`); null — значка нет. */
  emblem_url?: string | null;
  /** Пол пловца — ключ ступени рекорда. */
  gender: string;
  /** Год рождения — ось возраста ступени рекорда. */
  birth_year: number | null;
  /** Возраст события из протокола («45», «13»). */
  event_style_age: string;
  /** yyyy-MM-dd — день заплыва (многодневные) */
  date: string;
  distance: string;
  style: string;
  style_id: number;
  is_relay: boolean;
  /** SwimmerId всех ног эстафеты — для чип-фильтра/счётчиков (эстафета принадлежит всем). */
  member_swimmer_ids: number[];
  /** Место, как напечатано в протоколе — включая предварительные заплывы. */
  place: number | null;
  /** Входы единого правила медали (`HelperResults.isMedalPlace`): место показываем как в
   *  протоколе, а медаль — только там, где её вручали. `is_award` здесь про СОРЕВНОВАНИЕ
   *  (вручает ли оно медали вообще), а не про эту строку. */
  heat_type: string | null;
  round: string | null;
  is_award: boolean;
  points: number;
  time: string;
  /** Ошибка протокола (И11). null — заплыв в порядке. */
  suspect_reason?: string | null;
  time_fail: boolean;
  /** Пометка протокола у строки без времени: NS/DNS, DQ…, DNF. */
  time_fail_note?: string | null;
  is_pb: boolean;
  /** Лучшее время сезона; сервер не ставит его там, где уже is_pb. */
  is_sb: boolean;
}
