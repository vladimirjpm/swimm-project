// Чистая логика двух клубных зачётов «All · Youth · Adults» (чемпионат «לנוער ובוגרים»,
// И-72, docs/competition-overview-cards.md «Два зачёта: юниоры и взрослые»). Таблицы и очки
// строк по зачётам считает СЕРВЕР (`club_divisions` overview, `club_points_youth/adult` у
// строки /api/results); клиент только выбирает вид. Тест — club-division-model.test.mjs.

/** Вид зачёта: таблица юниоров, взрослых или их сумма (общий зачёт, как у всех соревнований). */
export type ClubDivision = 'youth' | 'adult' | 'both';

/** Порядок и подписи кнопок (Влад, 26.12.2026: стоят на месте возрастных чипов, первый — «All»). */
export const DIVISION_OPTIONS: { key: ClubDivision; label: string; title: string }[] = [
  { key: 'both', label: 'All', title: 'Youth + Adults together — not an official standing' },
  { key: 'youth', label: 'Youth', title: 'Youth standing: morning swims by age group + youth relays (official)' },
  { key: 'adult', label: 'Adults', title: 'Adults standing: overall place in the evening final + adult relays (official)' },
];

/** Минимум, что модели нужно от `club_divisions` overview. */
export interface DivisionsLike<L> {
  youth: L[];
  adult: L[];
}

/** Чтение ?division= (null — нет или не наше значение). */
export function readDivisionParam(search: string): ClubDivision | null {
  const v = new URLSearchParams(search).get('division');
  return v === 'youth' || v === 'adult' || v === 'both' ? v : null;
}

/** Адрес с ?division= (null — убрать); остальные параметры не трогаются. */
export function withDivisionParam(href: string, division: ClubDivision | null): string {
  const url = new URL(href);
  if (division) url.searchParams.set('division', division);
  else url.searchParams.delete('division');
  return url.toString();
}

/**
 * Выбранный вид: у соревнования без двух зачётов — всегда 'both' (обычный общий зачёт, ряда
 * кнопок нет); иначе выбор из адреса, без него — «All».
 */
export function effectiveDivision(divisions: unknown | null | undefined, param: ClubDivision | null): ClubDivision {
  if (!divisions) return 'both';
  return param ?? 'both';
}

/** Таблица выбранного зачёта; 'both' — null (рисуется общий зачёт). */
export function divisionLines<L>(divisions: DivisionsLike<L> | null | undefined, division: ClubDivision): L[] | null {
  if (!divisions || division === 'both') return null;
  return division === 'youth' ? divisions.youth : divisions.adult;
}

/** Очки строки протокола в выбранном зачёте; 'both' — общие очки строки (`fallback`). */
export function divisionPointsOf(
  row: { club_points_youth?: number | null; club_points_adult?: number | null },
  division: ClubDivision,
  fallback: number,
): number {
  if (division === 'youth') return row.club_points_youth ?? 0;
  if (division === 'adult') return row.club_points_adult ?? 0;
  return fallback;
}

/** Топ по одному полу из таблицы зачёта: по убыванию очков этого пола, без нулей. */
export function topByGender<L extends { men: number; women: number; club: string }>(
  lines: readonly L[], gender: 'men' | 'women', take: number,
): L[] {
  return lines
    .filter((l) => l[gender] > 0)
    .sort((a, b) => b[gender] - a[gender] || a.club.localeCompare(b.club))
    .slice(0, take);
}
