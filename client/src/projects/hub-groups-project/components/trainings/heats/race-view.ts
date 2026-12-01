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

/** Дорожка, на которой зритель стоит в виде по дорожкам; null — дорожки у него нет. */
function myLaneNo(r: TrainingRsvp): number | null {
  return r.lane_view?.lanes.find((l) => l.people.some((p) => p.is_me))?.lane_no ?? null;
}

/**
 * Что показать участнику в блоке «Races»:
 * - `hidden` — у занятия нет сетки заплывов (и он от них не отказывался): всё как до этапа 3;
 * - `cell` — он в сетке: «Heat 2 · Lane 6». Своя клетка главнее отказа: тренер поставил его в
 *   заплыв уже после «Not racing» — он плывёт;
 * - `opted-out` — нажал «Not racing»: в заплывах не участвует, стоит на обычной дорожке;
 * - `waiting` — он идёт, а места у него ещё нет: в плане он без дорожки или стоит на дорожке
 *   заплывов без клетки — клетку даёт тренер;
 * - `grid` — только сетка, без личной строки: он стоит на ОБЫЧНОЙ дорожке (тренер мог оставить его
 *   там намеренно — 01.12 так плыли пятеро на дорожках 1, 2, 8, и «No heat yet» им писать нельзя),
 *   сам не идёт или не пловец (родитель, тренер в режиме «View»).
 */
export type RaceStatus = 'hidden' | 'cell' | 'opted-out' | 'waiting' | 'grid';

export function raceStatus(r: TrainingRsvp): RaceStatus {
  const races = r.lane_view?.races ?? [];
  const going = r.mine?.answer === 'yes' || r.mine?.answer === 'maybe';
  const optedOut = going && !!r.mine?.race_opt_out && !!r.has_races;
  if (races.length === 0 && !optedOut) return 'hidden';
  if (myCell(races)) return 'cell';
  if (optedOut) return 'opted-out';
  if (!going) return 'grid';
  const laneNo = myLaneNo(r);
  return laneNo == null || races.some((race) => race.lanes.includes(laneNo)) ? 'waiting' : 'grid';
}

/**
 * Можно ли менять «Not racing»: только участник, пока занятие не началось (то же окно, что у ответа),
 * только идущий («Going» / «Not sure») и только тот, кому есть от чего отказаться или что вернуть, —
 * он в клетке, ждёт клетку или уже отказался. Стоящему на обычной дорожке кнопки нет.
 * Тренеру за человека — карточка переклички.
 */
export function canToggleRacing(r: TrainingRsvp): boolean {
  const answer = r.mine?.answer;
  if (!r.can_answer || !r.is_member || (answer !== 'yes' && answer !== 'maybe')) return false;
  const status = raceStatus(r);
  return status === 'cell' || status === 'waiting' || status === 'opted-out';
}
