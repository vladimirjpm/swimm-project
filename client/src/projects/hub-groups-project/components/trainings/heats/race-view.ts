import type { TrainingRace, TrainingRaceCell, TrainingRsvp } from '../../../types';

/**
 * Заплывы глазами участника (потоки занятия, этап 3) — чистые функции над `lane_view.races` ответа
 * занятия: своя клетка, строки сетки и что показать в блоке «Races». Сетку считает сервер по
 * опубликованному плану; здесь только раскладка для отрисовки. Тесты — `race-view.test.mjs`.
 */

/** Своя клетка зрителя и её сетка; нет — он не в сетке. */
export function myCell(races: readonly TrainingRace[] | null | undefined): { race: TrainingRace; cell: TrainingRaceCell } | null {
  for (const race of races ?? []) {
    const cell = race.cells.find((c) => c.is_me);
    if (cell) return { race, cell };
  }
  return null;
}

/** Строки сетки сверху вниз (последний заплыв первым), в строке — клетка на каждую дорожку или null. */
export function raceRows(race: TrainingRace): { heatNo: number; cells: (TrainingRaceCell | null)[] }[] {
  return Array.from({ length: race.heats }, (_, i) => race.heats - i).map((heatNo) => ({
    heatNo,
    cells: race.lanes.map((laneNo) => race.cells.find((c) => c.heat_no === heatNo && c.lane_no === laneNo) ?? null),
  }));
}

/**
 * Что показать участнику в блоке «Races»:
 * - `hidden` — у занятия нет сетки заплывов (и он от них не отказывался): всё как до этапа 3;
 * - `cell` — он в сетке: «Heat 2 · Lane 6»;
 * - `opted-out` — нажал «Not racing»: в заплывах не участвует, стоит на обычной дорожке;
 * - `waiting` — он идёт, заплывы есть, а клетки у него нет: её даёт тренер;
 * - `grid` — сетка есть, но сам он не идёт или не пловец (родитель, тренер в режиме «View») — только
 *   сетка, без личной строки.
 */
export type RaceStatus = 'hidden' | 'cell' | 'opted-out' | 'waiting' | 'grid';

export function raceStatus(r: TrainingRsvp): RaceStatus {
  const races = r.lane_view?.races ?? [];
  const going = r.mine?.answer === 'yes' || r.mine?.answer === 'maybe';
  const optedOut = going && !!r.mine?.race_opt_out && !!r.has_races;
  if (races.length === 0 && !optedOut) return 'hidden';
  if (optedOut) return 'opted-out';
  if (myCell(races)) return 'cell';
  return going ? 'waiting' : 'grid';
}

/**
 * Можно ли менять «Not racing»: только участник, пока занятие не началось (то же окно, что у ответа),
 * и только идущий — «Going» или «Not sure». Тренеру за человека — карточка переклички.
 */
export function canToggleRacing(r: TrainingRsvp): boolean {
  const answer = r.mine?.answer;
  return r.can_answer && r.is_member && (answer === 'yes' || answer === 'maybe');
}
