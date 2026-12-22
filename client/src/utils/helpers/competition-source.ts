// Общие хелперы для элементов /api/competitions (события/соревнования), вынесены из
// filter-data-source-ddl.tsx — используются и селектором, и секцией Meets на competitions.tsx.

import CategoryHelper from './category-helper';

// Правило «плитка содержательна» живёт в модуле без исполняемых импортов (ради юнит-теста).
export { competitionTileKind, hasTileContent, type CompetitionTileKind } from './competition-tile-content';

// Элемент /api/competitions: событие (свёрнуто в одну запись) или однодневное соревнование.
export type CompetitionSource = {
  kind: 'event' | 'competition';
  id: number;
  name: string;
  date: string; // dd/MM/yyyy
  date_end?: string | null;
  pool_type: string;
  /** Страна соревнования (alpha-3); пусто — своя либо дни события в разных странах. */
  country?: string;
  /** Канонический таб; null — только «All» + кастомные табы по categories. */
  category: 'kids8_11' | 'young11_14' | 'juniors' | 'adults' | 'masters' | null;
  /** Полное членство — сырые Category.Key из БД (включая кастомные, напр. result-maccabiah). */
  categories?: string[];
  status: 'live' | 'upcoming' | 'done';
  day_count: number;
  result_count: number;
  /** даты дней (dd/MM/yyyy, по возрастанию) — опции фильтра по дню в paged-режиме */
  day_dates: string[];
  /** id соревнований-дней по порядку (у однодневного — он сам). По нему адрес дня
   *  `/competitions/{dayId}` узнаёт своё событие — см. `findSourceForCompetitionId`. */
  day_ids?: number[];
  /** Чемпионат Израиля — ручной флаг из админки (Competition.IsChampionship). */
  is_championship?: boolean;
  /**
   * Адрес значка серии турнира (`/api/series-emblems/{id}/{sha256}`); нет — у соревнования нет
   * серии или у серии нет значка. Плитка шапки рисует его вместо значка сезона.
   */
  emblem_url?: string | null;
  /** «Результаты неполные» (Р114): подсказка чипа «Partial results»; null/нет — протокол полный. */
  partial_results?: string | null;
};

const MONTHS_SHORT = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
const MONTHS_FULL = [
  'January', 'February', 'March', 'April', 'May', 'June',
  'July', 'August', 'September', 'October', 'November', 'December',
];

export const parseDate = (d: string): Date | null => {
  const [day, month, year] = d.split('/').map(Number);
  if (!day || !month || !year) return null;
  return new Date(year, month - 1, day);
};

// «16 Jun» / «1–3 Jul» / «28 Jun – 2 Jul» / для upcoming — «starts 12 Jul»
export const dateLabel = (src: CompetitionSource): string => {
  const start = parseDate(src.date);
  if (!start) return src.date;
  const startLabel = `${start.getDate()} ${MONTHS_SHORT[start.getMonth()]}`;
  if (src.status === 'upcoming') return `starts ${startLabel}`;
  const end = src.date_end ? parseDate(src.date_end) : null;
  if (end && end.getTime() !== start.getTime()) {
    return end.getMonth() === start.getMonth()
      ? `${start.getDate()}–${end.getDate()} ${MONTHS_SHORT[end.getMonth()]}`
      : `${startLabel} – ${end.getDate()} ${MONTHS_SHORT[end.getMonth()]}`;
  }
  return startLabel;
};

export const monthLabel = (src: CompetitionSource): string => {
  const d = parseDate(src.date);
  return d ? `${MONTHS_FULL[d.getMonth()]} ${d.getFullYear()}` : '';
};

// --- Плитка соревнования (design_handoff_competition_overview3, вариант 11c) ---
// Данных для плитки в /api/competitions нет — выводим эвристикой из категории, даты и
// названия. Слот, который не удалось определить, НЕ рендерится (см. COMPETITION-TILE.md).

export type CompetitionTileData = {
  /**
   * Буква-бейдж категории: 'K' Kids, 'Y' Youth, 'J' Juniors, 'M' Masters; '' — категория
   * не определена. Источник — `Category.Badge` из БД через `CategoryHelper`, НЕ хардкод:
   * бейджи правятся в /Admin/Categories, и до 2026-07-30 здесь стояло `category ? 'K' : 'M'`,
   * из-за чего Youth и Juniors тоже показывались как «K».
   */
  letter: string;
  /** Возрастная лента: '8-11' | '11-14'; null — ленты нет. */
  ageGroup: string | null;
  /**
   * Сезон: зима или лето; null — не определён. Ключ, а не эмодзи: значок рисует плитка
   * (рисунки календаря), слово для плаката — `posterSeasonLabel`.
   */
  season: 'winter' | 'summer' | null;
  /** Тип соревнования = чемпионат → кубок в полосе. */
  isChampionship: boolean;
  /**
   * Значок серии турнира (docs/plans/series-emblem-plan.md); есть — плитка рисует его, а сезон,
   * кубок и букву — уменьшенной полосой сверху (`competitionTileKind`). Нет — обычная плитка.
   */
  emblemUrl?: string | null;
};

/** Возрастная лента по канонической категории: только детские ступени. */
const AGE_GROUP_BY_CATEGORY: Record<string, string> = {
  kids8_11: '8-11',
  young11_14: '11-14',
};

// Слово-маркер важнее даты: «Winter Championship» в апреле — всё-таки зимний чемпионат.
const WINTER_RX = /winter|חורף/i;
const SUMMER_RX = /summer|קיץ/i;
/**
 * Чемпионат = чемпионат ИЗРАИЛЯ: в названии есть и «אליפות», и «ישראל» (либо английские
 * championship + israel). Слова проверяются по отдельности, а не подстрокой «אליפות ישראל»:
 * между ними бывает вставлен спонсор — «אליפות "ארנה" ישראל», «אליפות arena ישראל».
 * Клубные/городские «אליפות מכבי», «אליפות חדרה» — НЕ чемпионаты.
 * Зеркало серверного `CompetitionAdminRepository.IsChampionship` (фильтр в /Admin/Competitions):
 * меняешь здесь — меняй и там.
 */
/**
 * Чемпионат ли соревнование: источник истины — ручной флаг из админки (`is_championship`).
 * Эвристика по названию остаётся фоллбеком для источников, где флага нет (старый кэш
 * /api/competitions, объекты, собранные из результатов) — см. [[isChampionshipName]].
 */
export const isChampionshipSource = (
  src: Pick<CompetitionSource, 'name'> & { is_championship?: boolean } | undefined | null,
): boolean =>
  src?.is_championship ?? isChampionshipName(src?.name);

export const isChampionshipName = (name: string | null | undefined): boolean => {
  if (!name) return false;
  const lower = name.toLowerCase();
  return (
    (name.includes('אליפות') && name.includes('ישראל'))
    || (lower.includes('championship') && lower.includes('israel'))
  );
};

/**
 * Что плитке реально нужно от источника. Форма, а не весь `CompetitionSource`: те же данные
 * есть у строки My media (`MySwimDto`), и городить ради плитки фальшивый объект с `kind`,
 * `status`, `day_dates` — значит потерять смысл проверки типов.
 */
export type CompetitionTileSource = Pick<CompetitionSource, 'name' | 'date' | 'category'>
  & { is_championship?: boolean; emblem_url?: string | null };

export function competitionTileData(src: CompetitionTileSource | undefined | null): CompetitionTileData {
  const name = src?.name ?? '';
  const category = src?.category ?? null;

  let season: CompetitionTileData['season'] = null;
  if (WINTER_RX.test(name)) season = 'winter';
  else if (SUMMER_RX.test(name)) season = 'summer';
  else {
    const d = src ? parseDate(src.date) : null;
    if (d) {
      const m = d.getMonth() + 1; // 1..12
      season = m >= 11 || m <= 3 ? 'winter' : 'summer';
    }
  }

  return {
    letter: category ? CategoryHelper.getBadgeByCanonicalKeySync(category) ?? '' : '',
    ageGroup: category ? AGE_GROUP_BY_CATEGORY[category] ?? null : null,
    season,
    isChampionship: isChampionshipSource(src),
    emblemUrl: src?.emblem_url || null,
  };
}

export const sourceUrlParam = (src: CompetitionSource): [string, string] =>
  src.kind === 'event' ? ['eventId', String(src.id)] : ['competitionId', String(src.id)];

/**
 * Источник для адреса `/competitions/{id}`. Однодневное — оно само. День многодневки в списке
 * отдельной записью не живёт (событие свёрнуто), поэтому его ищем по `day_ids` события и
 * открываем ВСЁ событие: адрес дня приходит из поиска, sitemap и по номеру isr.org.il
 * (OrgCompId лежит на одном дне), а один день читался как «не хватает заплывов» —
 * чемпионат 6594: день 1 = 43 строки из 3968 (08.11.2026).
 */
export const findSourceForCompetitionId = (
  sources: CompetitionSource[],
  competitionId: string,
): CompetitionSource | undefined =>
  sources.find((s) => s.kind === 'competition' && String(s.id) === competitionId)
  ?? sources.find((s) => s.kind === 'event' && (s.day_ids ?? []).some((d) => String(d) === competitionId));
