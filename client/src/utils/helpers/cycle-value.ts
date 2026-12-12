/**
 * КЛИК ПО ЧИПУ ФИЛЬТРА = «следующее значение по кругу». Одно правило на все полосы
 * выбранных фильтров (`FilterBar`): Position на results (all → top → podium → all),
 * Pool на `/season-best` (25m ↔ 50m). Новому фильтру достаточно назвать свой список
 * значений — логика клика задаётся данными, а не новой функцией на каждой странице.
 *
 * Текущего значения в списке нет (мусор из адреса, устаревшая опция) — отдаём первое:
 * клик обязан привести к валидному состоянию, а не оставить чип «мёртвым».
 */
export function nextInCycle<T>(
  values: readonly T[],
  current: T,
  same: (a: T, b: T) => boolean = Object.is,
): T {
  if (values.length === 0) return current;
  const i = values.findIndex((v) => same(v, current));
  return values[(i + 1) % values.length];
}

/**
 * Готовый `onClick` чипа: `onClick: cycleClick(SB_POOLS, filters.poolType, (pool) => …)`.
 * Один вариант в списке — переключать нечего, клика нет (чип остаётся ненажимаемым).
 */
export function cycleClick<T>(
  values: readonly T[],
  current: T,
  onPick: (next: T) => void,
  same?: (a: T, b: T) => boolean,
): (() => void) | undefined {
  if (values.length < 2) return undefined;
  return () => onPick(nextInCycle(values, current, same));
}
