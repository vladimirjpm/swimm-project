import type { Workout } from '../../../types';
import { isRaceStream, streamLabel } from '../workout/workout-streams';

/**
 * Сетка заплывов в редакторе дорожек тренера (docs/plans/trainings-coach-flow-plan.md, §5.5 «Потоки
 * занятия», этап 3) — чистые функции, без React. Поток вида «заплывы» даёт сетку «заплыв × дорожка»:
 * в клетке один пловец. Пловец стоит в корзине своей дорожки (как любой другой), а номер заплыва
 * лежит рядом, в `HeatMap`.
 *
 * Действует ли клетка, решается здесь на лету, а не правкой черновика: дорожка должна быть в потоке
 * «заплывы», номер заплыва — в пределах его числа. Тренер убавил заплывы и вернул — расстановка на
 * месте (так же редактор обходится с дорожками сверх их числа). На сервер заплыв уходит как записан
 * (`heatsForSave`), там он проверяется так же на чтении — `WorkoutRules.EffectiveHeat`.
 * Тесты — `heat-grid.test.mjs`.
 */

/** Корзины редактора дорожек: индекс дорожки — номер − 1. */
export interface LaneBuckets {
  lanes: number[][];
  unassigned: number[];
  out: number[];
}

/** Заплыв пловца, как записан: id пловца → номер заплыва (1 — первый). */
export type HeatMap = ReadonlyMap<number, number>;

export interface GridState {
  buckets: LaneBuckets;
  heats: HeatMap;
}

/** Сетка одного потока «заплывы»: столбцы — его дорожки в пределах плана. */
export interface RaceGrid {
  key: string;
  label: string;
  heats: number;
  lanes: number[];
}

export interface CellRef {
  gridKey: string;
  laneNo: number;
  heatNo: number;
}

/** Занятые клетки: у кого какая и кто в какой. */
export interface Cells {
  bySwimmer: Map<number, CellRef>;
  byCell: Map<string, number>;
}

/** Клетка сервера (`auto-heats`, вход плана). */
export interface ServerCell {
  swimmer_id: number;
  lane_no: number;
  heat_no: number;
}

export const cellKey = (laneNo: number, heatNo: number): string => `${laneNo}:${heatNo}`;

/** Сетки потоков «заплывы» черновика workout; поток без дорожек плана сетки не даёт. */
export function raceGrids(workout: Workout | null | undefined, laneCount: number): RaceGrid[] {
  return (workout?.streams ?? [])
    .filter(isRaceStream)
    .map((s) => ({
      key: s.key,
      label: streamLabel(workout?.streams, s.key),
      heats: Math.max(1, s.heats ?? 1),
      lanes: s.lanes.filter((no) => no >= 1 && no <= laneCount).sort((a, b) => a - b),
    }))
    .filter((g) => g.lanes.length > 0);
}

/**
 * Заплыв, который действует при этом workout (зеркало `WorkoutRules.EffectiveHeat`): дорожка — потока
 * «заплывы», номер — в пределах его числа заплывов; иначе null — пловец стоит на дорожке списком.
 */
export function effectiveHeat(
  workout: Workout | null | undefined, laneNo: number | null | undefined, heatNo: number | null | undefined,
): number | null {
  if (laneNo == null || heatNo == null) return null;
  const stream = workout?.streams?.find((s) => s.lanes.includes(laneNo));
  return stream && isRaceStream(stream) && heatNo >= 1 && heatNo <= (stream.heats ?? 0) ? heatNo : null;
}

/** Номера дорожек всех сеток: на них нет карточек дорожек и на них не ставит Auto-arrange. */
export function raceLaneNos(grids: readonly RaceGrid[]): Set<number> {
  return new Set(grids.flatMap((g) => g.lanes));
}

/**
 * Действующие клетки. Двое в одной клетке (так не бывает, но черновик — не база) — клетка у того, кто
 * раньше в корзине дорожки; второй считается без клетки.
 */
export function buildCells(buckets: LaneBuckets, heats: HeatMap, grids: readonly RaceGrid[]): Cells {
  const cells: Cells = { bySwimmer: new Map(), byCell: new Map() };
  grids.forEach((grid) => {
    grid.lanes.forEach((laneNo) => {
      (buckets.lanes[laneNo - 1] ?? []).forEach((id) => {
        const heatNo = heats.get(id);
        if (heatNo == null || heatNo < 1 || heatNo > grid.heats) return;
        const key = cellKey(laneNo, heatNo);
        if (cells.byCell.has(key)) return;
        cells.byCell.set(key, id);
        cells.bySwimmer.set(id, { gridKey: grid.key, laneNo, heatNo });
      });
    });
  });
  return cells;
}

/** Убрать запись о заплыве (пловец ушёл с дорожки заплывов). */
export function withoutHeat(heats: HeatMap, swimmerId: number): HeatMap {
  if (!heats.has(swimmerId)) return heats;
  const next = new Map(heats);
  next.delete(swimmerId);
  return next;
}

/**
 * Поставить пловца в клетку. Клетка занята — меняются местами, если пловец сам пришёл из клетки;
 * пришёл с дорожки или из Unassigned — прежний хозяин клетки уходит в Unassigned (ждёт заплыва).
 */
export function placeInCell(
  state: GridState, grids: readonly RaceGrid[], swimmerId: number, laneNo: number, heatNo: number,
): GridState {
  const cells = buildCells(state.buckets, state.heats, grids);
  const occupant = cells.byCell.get(cellKey(laneNo, heatNo)) ?? null;
  if (occupant === swimmerId) return state;
  const from = cells.bySwimmer.get(swimmerId) ?? null;

  const strip = (list: number[]) => list.filter((id) => id !== swimmerId && id !== occupant);
  const buckets: LaneBuckets = {
    lanes: state.buckets.lanes.map(strip), unassigned: strip(state.buckets.unassigned), out: strip(state.buckets.out),
  };
  const heats = new Map(state.heats);
  // Чужая недействующая запись о той же клетке не должна ожить вместо нового хозяина.
  buckets.lanes[laneNo - 1].forEach((id) => { if (heats.get(id) === heatNo) heats.delete(id); });
  buckets.lanes[laneNo - 1].push(swimmerId);
  heats.set(swimmerId, heatNo);

  if (occupant != null) {
    if (from) {
      buckets.lanes[from.laneNo - 1].push(occupant);
      heats.set(occupant, from.heatNo);
    } else {
      buckets.unassigned.push(occupant);
      heats.delete(occupant);
    }
  }
  return { buckets: sortRaceLanes(buckets, heats, grids), heats };
}

/**
 * Порядок на дорожках заплывов: последний заплыв сверху, без клетки — в конце. Так план читается и
 * там, где сетки нет (список дорожки у участника, старые экраны).
 */
export function sortRaceLanes(buckets: LaneBuckets, heats: HeatMap, grids: readonly RaceGrid[]): LaneBuckets {
  const raceLanes = raceLaneNos(grids);
  const cells = buildCells(buckets, heats, grids);
  const rank = (id: number) => cells.bySwimmer.get(id)?.heatNo ?? 0;
  return {
    ...buckets,
    lanes: buckets.lanes.map((ids, index) => (raceLanes.has(index + 1)
      ? ids.map((id, at) => ({ id, at })).sort((a, b) => rank(b.id) - rank(a.id) || a.at - b.at).map((x) => x.id)
      : ids)),
  };
}

/** Все, кто в плане на воде: видимые дорожки, Unassigned и люди убранных дорожек. */
export function presentIds(buckets: LaneBuckets, laneCount: number): number[] {
  return [...buckets.lanes.slice(0, laneCount).flat(), ...buckets.unassigned, ...buckets.lanes.slice(laneCount).flat()];
}

/**
 * «No heat yet» — участники заплывов без клетки: все в плане, кроме отказавшихся («Not racing») и
 * тех, кого тренер закрепил на обычной дорожке (он так решил — не напоминаем). Кто стоит на дорожке
 * заплывов без клетки (план до этапа 3, сокращённые заплывы), виден здесь всегда: карточки у такой
 * дорожки нет, и иначе он пропал бы с экрана.
 */
export function waitingRacers(
  buckets: LaneBuckets, laneCount: number, grids: readonly RaceGrid[], cells: Cells,
  optedOut: ReadonlySet<number>, pinned: ReadonlySet<number>,
): number[] {
  const onRaceLane = new Set([...raceLaneNos(grids)].flatMap((no) => buckets.lanes[no - 1] ?? []));
  return presentIds(buckets, laneCount)
    .filter((id) => !cells.bySwimmer.has(id) && (onRaceLane.has(id) || (!optedOut.has(id) && !pinned.has(id))));
}

/**
 * Заплыв пловца для записи плана: как записан, если он стоит на видимой дорожке и его клетку никто
 * раньше на этой дорожке не занял (база держит клетку уникальной). Уходит на сервер и недействующий
 * сейчас заплыв: действует ли он, решает чтение — workout мог ещё не загрузиться или не сохраниться.
 */
export function heatsForSave(buckets: LaneBuckets, heats: HeatMap, laneCount: number): Map<number, number> {
  const result = new Map<number, number>();
  buckets.lanes.slice(0, laneCount).forEach((ids) => {
    const taken = new Set<number>();
    ids.forEach((id) => {
      const heatNo = heats.get(id);
      if (heatNo == null || taken.has(heatNo)) return;
      taken.add(heatNo);
      result.set(id, heatNo);
    });
  });
  return result;
}

/**
 * Запрос «Auto-fill» одной сетки: раскладываются все в плане, кроме закреплённых (в клетке — она
 * занята; на обычной дорожке — стоят где стоят) и стоящих в клетках другой сетки. Отказавшихся
 * сервер уберёт сам — он знает ответы.
 */
export function autoFillRequest(
  state: GridState, grid: RaceGrid, grids: readonly RaceGrid[], laneCount: number, pinned: ReadonlySet<number>,
): { lanes: number[]; heats: number; swimmer_ids: number[]; pinned: ServerCell[] } {
  const cells = buildCells(state.buckets, state.heats, grids);
  const ids: number[] = [];
  const pinnedCells: ServerCell[] = [];
  presentIds(state.buckets, laneCount).forEach((id) => {
    const cell = cells.bySwimmer.get(id);
    if (cell && cell.gridKey !== grid.key) return;
    if (pinned.has(id)) {
      if (cell) pinnedCells.push({ swimmer_id: id, lane_no: cell.laneNo, heat_no: cell.heatNo });
      return;
    }
    ids.push(id);
  });
  return { lanes: grid.lanes, heats: grid.heats, swimmer_ids: ids, pinned: pinnedCells };
}

/**
 * Раскладка «Auto-fill» → черновик. Кому досталась клетка — в неё. Кому не досталась, а он стоял на
 * дорожке этой сетки (не поместился или отказался), — в Unassigned: на дорожках заплывов остаются
 * только клетки. Остальные из запроса стоят где стояли.
 */
export function applyAutoFill(
  state: GridState, grid: RaceGrid, grids: readonly RaceGrid[], requested: readonly number[], placed: readonly ServerCell[],
): GridState {
  const cellOf = new Map(placed.map((c) => [c.swimmer_id, c]));
  const gridLanes = new Set(grid.lanes);
  const onGrid = new Set(grid.lanes.flatMap((no) => state.buckets.lanes[no - 1] ?? []));
  const moving = new Set(requested.filter((id) => cellOf.has(id) || onGrid.has(id)));

  const strip = (list: number[]) => list.filter((id) => !moving.has(id));
  const buckets: LaneBuckets = {
    lanes: state.buckets.lanes.map(strip), unassigned: strip(state.buckets.unassigned), out: strip(state.buckets.out),
  };
  const heats = new Map(state.heats);
  requested.forEach((id) => {
    const cell = cellOf.get(id);
    if (cell && gridLanes.has(cell.lane_no)) {
      buckets.lanes[cell.lane_no - 1].push(id);
      heats.set(id, cell.heat_no);
      return;
    }
    heats.delete(id);
    if (moving.has(id)) buckets.unassigned.push(id);
  });
  return { buckets: sortRaceLanes(buckets, heats, grids), heats };
}

/** «Heat 3 · last» — последний заплыв самый быстрый; у единственного заплыва пометки нет. */
export function heatLabel(heatNo: number, heats: number): string {
  return heatNo === heats && heats > 1 ? `Heat ${heatNo} · last` : `Heat ${heatNo}`;
}

/** «Heat 2 · Lane 6» — строка у пловца и подпись клетки. */
export function cellLabel(heatNo: number, laneNo: number): string {
  return `Heat ${heatNo} · Lane ${laneNo}`;
}

/** Номера заплывов сверху вниз: последний первым. */
export function heatRows(heats: number): number[] {
  return Array.from({ length: heats }, (_, i) => heats - i);
}
