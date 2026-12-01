import type { Workout, WorkoutSet, WorkoutStream } from '../../../types';

/**
 * Правка потоков занятия (docs/plans/trainings-coach-flow-plan.md, §5.5 «Потоки занятия», этап 2):
 * чистые функции панели потоков редактора — добавить, назвать, убрать поток, отдать ему дорожку,
 * поставить сет в поток. Что дорожка получает из потока — `workout-for-level.ts`. Границы — зеркало
 * серверного `WorkoutRules` (до 6 потоков, дорожка — не более чем в одном). Тесты —
 * `workout-streams.test.mjs`.
 */

/** Зеркало `WorkoutRules.MaxStreams`. */
export const MAX_STREAMS = 6;

/** Подпись потока: название тренера, а пока его нет — «Stream 2» по месту в списке. */
export function streamLabel(streams: readonly WorkoutStream[] | null | undefined, key: string): string {
  const index = streams?.findIndex((s) => s.key === key) ?? -1;
  if (index < 0) return key;
  return streams![index].title?.trim() || `Stream ${index + 1}`;
}

/** Подпись потока сета; сет без потока (плывут все) — null. */
export function setStreamLabel(workout: Workout, set: WorkoutSet): string | null {
  return set.stream ? streamLabel(workout.streams, set.stream) : null;
}

/** Сколько сетов стоит в потоке — предупредить перед удалением. */
export function setsInStream(workout: Workout, key: string): number {
  return workout.sets.filter((s) => s.stream === key).length;
}

/** Новый поток без названия и дорожек; ключ — первый свободный «s1», «s2»… Потоков уже максимум — без изменений. */
export function addStream(workout: Workout): Workout {
  const streams = workout.streams ?? [];
  if (streams.length >= MAX_STREAMS) return workout;
  let n = 1;
  while (streams.some((s) => s.key === `s${n}`)) n += 1;
  return { ...workout, streams: [...streams, { key: `s${n}`, title: null, lanes: [] }] };
}

export function renameStream(workout: Workout, key: string, title: string): Workout {
  return { ...workout, streams: (workout.streams ?? []).map((s) => (s.key === key ? { ...s, title } : s)) };
}

/**
 * Убрать поток: его сеты становятся «всем потокам» (не пропадают). Последний поток — потоков больше
 * нет, документ снова обычный (`streams` снято: сервер пустой список тоже читает как «нет»).
 */
export function removeStream(workout: Workout, key: string): Workout {
  const streams = (workout.streams ?? []).filter((s) => s.key !== key);
  const sets = workout.sets.map((s) => (s.stream === key ? setStream(s, null) : s));
  const next = { ...workout, sets };
  if (streams.length === 0) delete next.streams;
  else next.streams = streams;
  return next;
}

/** Дорожка потока: нажали на свою — убрать, на чужую или свободную — забрать себе (дорожка в одном потоке). */
export function toggleStreamLane(workout: Workout, key: string, laneNo: number): Workout {
  const mine = workout.streams?.find((s) => s.key === key)?.lanes.includes(laneNo) ?? false;
  return {
    ...workout,
    streams: (workout.streams ?? []).map((s) => {
      const lanes = s.lanes.filter((n) => n !== laneNo);
      return { ...s, lanes: s.key === key && !mine ? [...lanes, laneNo].sort((a, b) => a - b) : lanes };
    }),
  };
}

/** Чей поток у дорожки (для подсказки «Lane 3 is in Races»); свободна — null. */
export function laneOwner(streams: readonly WorkoutStream[] | null | undefined, laneNo: number): string | null {
  return streams?.find((s) => s.lanes.includes(laneNo))?.key ?? null;
}

/** Сет в поток; `null` — «всем потокам» (поле снимается, как у документов до потоков). */
export function setStream(set: WorkoutSet, key: string | null): WorkoutSet {
  const next = { ...set };
  if (key) next.stream = key;
  else delete next.stream;
  return next;
}
