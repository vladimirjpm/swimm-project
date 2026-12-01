import type { Workout, WorkoutLine, WorkoutSet } from '../../../types';
import { laneStreamKey, setSwumBy } from './workout-for-level';

/**
 * Метры workout по уровням (docs/plans/trainings-coach-flow-plan.md, §5.5, CF6): считает клиент,
 * сервер их не хранит. Метры уровня = сумма по сетам, которые он плывёт:
 * `repeat` сета × повторы (своё число уровня, иначе строки) × дистанция. Строка без дистанции —
 * 0 м. Тесты — `workout-totals.test.mjs`.
 *
 * `levelId` null — дорожка без уровня: только сеты «для всех», без своих повторов.
 *
 * Потоки (`Workout.streams`, 01.12.2026): `stream` — ключ потока дорожки (`laneStreamKey`), тогда
 * считаются сеты её потока; не передан — поток не учитывается. Плывёт ли сет — `setSwumBy`.
 */

export function lineMeters(line: WorkoutLine, levelId: number | null): number {
  const own = levelId != null ? line.per_level?.[String(levelId)]?.reps : null;
  return (own ?? line.reps) * (line.distance ?? 0);
}

/** Метры сета для уровня; сет не его — 0. */
export function setMeters(set: WorkoutSet, levelId: number | null, stream?: string | null): number {
  if (!setSwumBy(set, levelId, stream)) return 0;
  return set.repeat * set.lines.reduce((sum, line) => sum + lineMeters(line, levelId), 0);
}

export function levelMeters(workout: Workout, levelId: number | null, stream?: string | null): number {
  return workout.sets.reduce((sum, set) => sum + setMeters(set, levelId, stream), 0);
}

/** Метры дорожки плана: её уровень и, у workout с потоками, её поток. */
export function laneMeters(workout: Workout, levelId: number | null, laneNo: number): number {
  return levelMeters(workout, levelId, laneStreamKey(workout, laneNo));
}

/**
 * Разброс км по плану дорожек — «2.1–2.8 km». Без потоков — по уровням дорожек (уровней нет — одна
 * сумма); с потоками — по каждой дорожке: её поток и её уровень. Плана нет — по `fallbackLevelIds`.
 */
export function planKmRange(
  workout: Workout,
  lanes: ReadonlyArray<{ lane_no: number; level?: { id: number } | null }> | null | undefined,
  fallbackLevelIds: readonly number[] = [],
): string | null {
  if (workout.sets.length === 0) return null;
  if (workout.streams?.length && lanes?.length) {
    return kmRange(lanes.map((l) => laneMeters(workout, l.level?.id ?? null, l.lane_no)));
  }
  const laneLevels = [...new Set((lanes ?? []).map((l) => l.level?.id).filter((id): id is number => id != null))];
  const ids: (number | null)[] = laneLevels.length > 0 ? laneLevels : fallbackLevelIds.length > 0 ? [...fallbackLevelIds] : [null];
  return kmRange(ids.map((id) => levelMeters(workout, id)));
}

/** «2.8 km»: километры с одним знаком (так пишут на листе: 2.1, 2.8). */
export function formatKm(meters: number): string {
  return `${(Math.round(meters / 100) / 10).toFixed(1)} km`;
}

/** «750 m». */
export function formatMeters(meters: number): string {
  return `${meters} m`;
}

/** Разброс по уровням: «2.1–2.8 km», все равны — «2.8 km»; пусто — null. */
export function kmRange(meters: number[]): string | null {
  if (meters.length === 0) return null;
  const lo = Math.min(...meters);
  const hi = Math.max(...meters);
  if (formatKm(lo) === formatKm(hi)) return formatKm(hi);
  return `${formatKm(lo).replace(' km', '')}–${formatKm(hi)}`;
}

/** Разброс метров одного сета: «650–750 m» / «750 m». */
export function metersRange(meters: number[]): string {
  const lo = Math.min(...meters);
  const hi = Math.max(...meters);
  return lo === hi ? formatMeters(hi) : `${lo}–${hi} m`;
}
