import type { Workout, WorkoutSet } from '../../../types';
import { workoutSetNumbers } from './workout-set-numbers';

/**
 * «Workout для уровня» (docs/plans/trainings-coach-flow-plan.md, §5.5, CF6) — что получит дорожка
 * уровня: сеты, отмеченные для него (или для всех), в ячейках — только его время. Зеркало
 * серверного `WorkoutRules.ForLevel` (участник получает версию от сервера; тренеру превью считает
 * клиент). Тесты — `workout-for-level.test.mjs`.
 */

/**
 * Поток дорожки (`Workout.streams`, 01.12.2026): ключ потока; `null` — потоки есть, но дорожка ни в
 * одном (плывёт только сеты «всем потокам»); `undefined` — потоков у workout нет или дорожку не
 * назвали, и отбор по потоку не делается. Зеркало серверного `WorkoutRules.StreamOfLane`.
 */
export function laneStreamKey(workout: Workout | null | undefined, laneNo: number | null | undefined): string | null | undefined {
  if (laneNo == null || !workout?.streams?.length) return undefined;
  return workout.streams.find((s) => s.lanes.includes(laneNo))?.key ?? null;
}

/**
 * Плывёт ли этот сет дорожка уровня `levelId` из потока `stream`: галочек уровней нет — плывут все;
 * сет без потока — все потоки. `stream` undefined — поток не учитывается (значение — из
 * `laneStreamKey`). Единственная проверка — её же зовёт `workout-totals.ts`.
 */
export function setSwumBy(set: WorkoutSet, levelId: number | null, stream?: string | null): boolean {
  if (stream !== undefined && set.stream != null && set.stream !== stream) return false;
  return set.level_ids == null || (levelId != null && set.level_ids.includes(levelId));
}

/**
 * `levelId` null — дорожка без уровня: только сеты для всех и без времён. Ничего нет — null.
 * `laneNo` — дорожка, для которой версия: у workout с потоками остаются сеты её потока. В версии
 * потоков уже нет (`streams` и `stream` сняты) — её метры считаются как у обычного workout.
 */
export function workoutForLevel(workout: Workout | null | undefined, levelId: number | null, laneNo?: number | null): Workout | null {
  return workoutForStream(workout, levelId, laneStreamKey(workout, laneNo));
}

/** То же по ключу потока (превью тренера выбирает поток сегментом); `stream` undefined — поток не учитывается. */
export function workoutForStream(workout: Workout | null | undefined, levelId: number | null, stream: string | null | undefined): Workout | null {
  if (!workout) return null;
  const key = levelId == null ? null : String(levelId);
  // Сет без названия — «Set N» по номеру ДО отсева (`workoutSetNumbers`): параллельные сеты разных
  // уровней делят номер, а уровень, пропускающий сет 2, видит дальше «Set 3». Зеркало серверного `ForLevel`.
  const numbers = workoutSetNumbers(workout.sets);
  const sets = workout.sets
    .map((set, i) => ({ set, no: numbers[i] }))
    .filter(({ set }) => setSwumBy(set, levelId, stream))
    .map(({ set, no }) => ({
      ...withoutStream(set),
      title: set.title ?? `Set ${no}`,
      level_ids: null,
      lines: set.lines.map((line) => {
        const cell = key != null ? line.per_level?.[key] : undefined;
        return { ...line, per_level: cell && key != null ? { [key]: { ...cell } } : null };
      }),
    }));
  if (sets.length === 0 && !workout.note) return null;
  return { note: workout.note ?? null, sets };
}

function withoutStream(set: WorkoutSet): WorkoutSet {
  const copy = { ...set };
  delete copy.stream;
  return copy;
}

/** Есть ли что показывать: хоть один сет. */
export function hasWorkout(workout: Workout | null | undefined): workout is Workout {
  return !!workout && workout.sets.length > 0;
}
