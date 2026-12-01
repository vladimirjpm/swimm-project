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

/** Зеркало `WorkoutRules.MaxHeats`. */
export const MAX_HEATS = 20;

/** Число заплывов, с которым поток становится «заплывами» (пример тренера 01.12.2026 — три). */
export const DEFAULT_HEATS = 3;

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

/** Поток вида «заплывы» (этап 3): на его дорожках люди стоят клетками сетки «заплыв × дорожка». */
export function isRaceStream(stream: WorkoutStream | null | undefined): boolean {
  return stream?.kind === 'race';
}

/**
 * Пометить поток «заплывами» или вернуть обычным. Обычному число заплывов не хранится (поля
 * снимаются, как у документов этапов 1–2); у «заплывов» оно есть всегда — сервер без него откажет.
 */
export function setStreamRace(workout: Workout, key: string, race: boolean): Workout {
  return {
    ...workout,
    streams: (workout.streams ?? []).map((s) => {
      if (s.key !== key) return s;
      const next = { ...s };
      if (race) {
        next.kind = 'race';
        next.heats = clampHeats(s.heats ?? DEFAULT_HEATS);
      } else {
        delete next.kind;
        delete next.heats;
      }
      return next;
    }),
  };
}

/** Число заплывов потока «заплывы», в границах 1..MAX_HEATS; у обычного потока — без изменений. */
export function setStreamHeats(workout: Workout, key: string, heats: number): Workout {
  return {
    ...workout,
    streams: (workout.streams ?? []).map((s) => (s.key === key && isRaceStream(s) ? { ...s, heats: clampHeats(heats) } : s)),
  };
}

function clampHeats(heats: number): number {
  return Math.min(MAX_HEATS, Math.max(1, Math.round(heats) || 1));
}
