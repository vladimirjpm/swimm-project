// Юнит-тесты сетки заплывов редактора (потоки занятия, этап 3). Запуск: `npm --prefix client test`.

import '../workout/ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const {
  applyAutoFill, autoFillRequest, buildCells, cellLabel, effectiveHeat, heatLabel, heatRows, heatsForSave, placeInCell,
  raceGrids, raceLaneNos, waitingRacers, withoutHeat,
} = await import('./heat-grid.ts');
const { regularLanesRequest, regularLanesResult } = await import('./arrange-regular-lanes.ts');

// Дорожки 3–5 — заплывы (2 заплыва), 1, 2, 6 — обычная тренировка.
const workout = {
  note: null,
  sets: [],
  streams: [
    { key: 's1', title: 'תחרויות', kind: 'race', heats: 2, lanes: [5, 3, 4] },
    { key: 's2', title: null, lanes: [1, 2, 6] },
  ],
};
const lanes = (byLane) => Array.from({ length: 12 }, (_, i) => byLane[i + 1] ?? []);
const buckets = (byLane, unassigned = [], out = []) => ({ lanes: lanes(byLane), unassigned, out });
const grids = raceGrids(workout, 6);
const [grid] = grids;
const show = (state) => {
  const cells = buildCells(state.buckets, state.heats, grids);
  return [...cells.byCell].map(([key, id]) => `${key}=${id}`).sort().join(' ');
};

test('сетки: только потоки «заплывы», дорожки по порядку и в пределах плана; обычный поток сетки не даёт', () => {
  assert.deepEqual(grids, [{ key: 's1', label: 'תחרויות', heats: 2, lanes: [3, 4, 5] }]);
  assert.deepEqual([...raceLaneNos(grids)], [3, 4, 5]);
  assert.deepEqual(raceGrids(workout, 4)[0].lanes, [3, 4], 'дорожки 5 в плане из 4 дорожек нет');
  assert.deepEqual(raceGrids(workout, 2), [], 'ни одной дорожки потока в плане — сетки нет');
  assert.deepEqual(raceGrids({ note: null, sets: [] }, 6), []);
  assert.deepEqual(raceGrids(null, 6), []);
});

test('действующий заплыв: дорожка потока «заплывы» и номер в пределах его числа', () => {
  assert.equal(effectiveHeat(workout, 3, 2), 2);
  assert.equal(effectiveHeat(workout, 3, 3), null, 'заплывов всего два');
  assert.equal(effectiveHeat(workout, 1, 1), null, 'обычный поток');
  assert.equal(effectiveHeat(workout, 9, 1), null, 'дорожка ни в одном потоке');
  assert.equal(effectiveHeat(workout, null, 1), null);
  assert.equal(effectiveHeat(null, 3, 1), null);
});

test('клетки: заплыв вне сетки не действует; двое в одной клетке — она у первого на дорожке', () => {
  const b = buckets({ 1: [9], 3: [1, 2, 3], 4: [4] });
  const heats = new Map([[1, 2], [2, 2], [3, 5], [4, 1], [9, 1]]);
  const cells = buildCells(b, heats, grids);
  assert.deepEqual([...cells.byCell], [['3:2', 1], ['4:1', 4]]);
  assert.deepEqual(cells.bySwimmer.get(4), { gridKey: 's1', laneNo: 4, heatNo: 1 });
  assert.equal(cells.bySwimmer.has(2), false, 'клетку занял первый');
  assert.equal(cells.bySwimmer.has(3), false, 'заплыва 5 нет');
  assert.equal(cells.bySwimmer.has(9), false, 'дорожка 1 — обычная');
});

test('в клетку: с дорожки и из Unassigned; порядок на дорожке заплывов — последний заплыв сверху', () => {
  let state = { buckets: buckets({ 1: [1, 2] }, [3]), heats: new Map() };
  state = placeInCell(state, grids, 1, 4, 1);
  state = placeInCell(state, grids, 3, 4, 2);
  assert.equal(show(state), '4:1=1 4:2=3');
  assert.deepEqual(state.buckets.lanes[3], [3, 1], 'заплыв 2 выше заплыва 1');
  assert.deepEqual(state.buckets.lanes[0], [2]);
  assert.deepEqual(state.buckets.unassigned, []);
  assert.equal(placeInCell(state, grids, 3, 4, 2), state, 'уже в этой клетке — без изменений');
});

test('занятая клетка: из клетки — обмен, с дорожки — прежний хозяин ждёт заплыва в Unassigned', () => {
  const start = { buckets: buckets({ 1: [7], 3: [1], 4: [2] }), heats: new Map([[1, 2], [2, 1]]) };

  const swapped = placeInCell(start, grids, 1, 4, 1);
  assert.equal(show(swapped), '3:2=2 4:1=1', 'поменялись клетками');

  const pushed = placeInCell(start, grids, 7, 4, 1);
  assert.equal(show(pushed), '3:2=1 4:1=7');
  assert.deepEqual(pushed.buckets.unassigned, [2]);
  assert.equal(pushed.heats.has(2), false, 'заплыв за ушедшим не тянется');
  assert.deepEqual(start.buckets.lanes[3], [2], 'исходное состояние не тронуто');
});

test('ушёл с дорожки заплывов — запись о заплыве снята', () => {
  const heats = new Map([[1, 2]]);
  assert.equal(withoutHeat(heats, 5), heats, 'нечего снимать — тот же объект');
  assert.deepEqual([...withoutHeat(heats, 1)], []);
});

test('«No heat yet»: все в плане без клетки, кроме отказавшихся и закреплённых на обычной дорожке', () => {
  const b = buckets({ 1: [1, 2, 3], 3: [4, 5] }, [6], [7]);
  const heats = new Map([[4, 2]]);
  const cells = buildCells(b, heats, grids);
  const waiting = waitingRacers(b, 6, grids, cells, new Set([2, 5]), new Set([3]));
  // 2 отказался, 3 закреплён на обычной дорожке, 4 в клетке, 7 — Not today. 5 отказался, но стоит на
  // дорожке заплывов без клетки — виден: карточки у этой дорожки нет.
  assert.deepEqual(waiting, [1, 5, 6]);
});

test('заплывы для записи: как записаны, на видимой дорожке; дубль клетки — только первому', () => {
  const b = buckets({ 1: [9], 3: [1, 2, 3], 8: [4] }, [5]);
  const heats = new Map([[9, 1], [1, 2], [2, 2], [3, 7], [4, 1], [5, 1]]);
  // Заплыв 7 (сейчас не действует) и заплыв на обычной дорожке уходят как есть — их проверит чтение;
  // дорожка 8 сверх плана из 6 и Unassigned — без заплыва.
  assert.deepEqual([...heatsForSave(b, heats, 6)], [[9, 1], [1, 2], [3, 7]]);
});

test('запрос Auto-fill: закреплённый в клетке — занятая клетка, закреплённый на обычной дорожке не едет', () => {
  const state = { buckets: buckets({ 1: [1, 2], 3: [3], 4: [4] }, [5], [6]), heats: new Map([[3, 2], [4, 1]]) };
  const request = autoFillRequest(state, grid, grids, 6, new Set([2, 3]));
  assert.deepEqual(request, {
    lanes: [3, 4, 5], heats: 2, swimmer_ids: [1, 4, 5], pinned: [{ swimmer_id: 3, lane_no: 3, heat_no: 2 }],
  });
});

test('раскладка Auto-fill: получившие клетку — в неё; не поместившийся с дорожки заплывов — в Unassigned', () => {
  const state = { buckets: buckets({ 1: [1, 2], 3: [3], 4: [4] }, [5]), heats: new Map([[3, 2], [4, 1]]) };
  // 3 закреплён (в запросе его нет), 4 клетки не получил, 2 клетки не получил и остаётся на дорожке 1.
  const next = applyAutoFill(state, grid, grids, [1, 2, 4, 5], [
    { swimmer_id: 1, lane_no: 4, heat_no: 2 }, { swimmer_id: 5, lane_no: 5, heat_no: 2 },
  ]);
  assert.equal(show(next), '3:2=3 4:2=1 5:2=5');
  assert.deepEqual(next.buckets.lanes[0], [2]);
  assert.deepEqual(next.buckets.unassigned, [4]);
  assert.equal(next.heats.has(4), false);
});

test('подписи: «Heat 3 · last», «Heat 2 · Lane 6», заплывы сверху вниз', () => {
  assert.equal(heatLabel(3, 3), 'Heat 3 · last');
  assert.equal(heatLabel(2, 3), 'Heat 2');
  assert.equal(heatLabel(1, 1), 'Heat 1', 'единственный заплыв — без пометки');
  assert.equal(cellLabel(2, 6), 'Heat 2 · Lane 6');
  assert.deepEqual(heatRows(3), [3, 2, 1]);
});

test('Auto-arrange у занятия с заплывами: серверу — только обычные дорожки, ответ — в настоящих номерах', () => {
  const regular = [1, 2, 6];
  const request = regularLanesRequest(regular, [{ swimmer_id: 7, lane_no: 6 }, { swimmer_id: 8, lane_no: 4 }]);
  assert.deepEqual(request, { lane_count: 3, pinned: [{ swimmer_id: 7, lane_no: 3 }] }, 'закреплённый на дорожке заплывов не едет');

  const result = regularLanesResult(regular, {
    lanes: [{ lane_no: 1, level_id: 11 }, { lane_no: 2, level_id: 12 }, { lane_no: 3, level_id: null }],
    swimmers: [
      { swimmer_id: 1, lane_no: 1 }, { swimmer_id: 2, lane_no: 2 }, { swimmer_id: 7, lane_no: 3, pinned: true },
      { swimmer_id: 9, lane_no: null },
    ],
  });
  assert.deepEqual(result.lanes.map((l) => [l.lane_no, l.level_id]), [[1, 11], [2, 12], [6, null]]);
  assert.deepEqual(result.swimmers.map((s) => [s.swimmer_id, s.lane_no]), [[1, 1], [2, 2], [7, 6], [9, null]]);
  assert.equal(result.swimmers[2].pinned, true);
});
