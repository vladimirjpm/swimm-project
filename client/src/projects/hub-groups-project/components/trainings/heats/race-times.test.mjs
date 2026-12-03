// Юнит-тесты ввода результатов заплывов в сетке (потоки занятия, этап 4). Запуск: `npm --prefix client test`.

import '../workout/ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { parseRaceTime } = await import('./race-time-input.ts');
const {
  canDive, changedEntries, enteredCount, firstInvalid, indexTimes, nextCell, rowDive, sheetRows, startLabel,
  startsOfStream, strokeLabel, timeOf,
} = await import('./race-times.ts');

// 01.12.2026: поток «заплывы» — 100, 100, 50, 50; во временах тренировки это сеты 1.1, 1.2, 2.1, 2.2.
const starts = [
  { stream: 'race', no: 1, distance: 100, set: 1, order: 1 },
  { stream: 'race', no: 2, distance: 100, set: 1, order: 2 },
  { stream: 'race', no: 3, distance: 50, set: 2, order: 1 },
  { stream: 'race', no: 4, distance: 50, set: 2, order: 2 },
];
const time = (swimmer_id, set, order, text, ms, style = 'freestyle', dive = false) =>
  ({ swimmer_id, set, order, time: text, time_ms: ms, style, dive });
const times = {
  starts: [...starts, { stream: 'sprint', no: 1, distance: 25, set: 3, order: 1 }],
  times: [time(7, 1, 2, '1:11.08', 71080, 'freestyle', true), time(7, 2, 1, '32.3', 32300, 'butterfly', true), time(9, 1, 1, '2:28', 148000)],
  can_enter: true,
};
const index = indexTimes(times);

// Те же примеры, что в серверном RaceTimesRulesTests: правило набора одно на обе стороны.
test('время без двоеточия: последние две цифры до точки — секунды', () => {
  const cases = [
    ['129', 89000, '1:29'], ['39', 39000, '0:39'], ['111.08', 71080, '1:11.08'], ['32.3', 32300, '0:32.3'],
    ['32,3', 32300, '0:32.3'], [' 1:29 ', 89000, '1:29'], ['1:11.08', 71080, '1:11.08'], ['0:39', 39000, '0:39'],
    ['2:28', 148000, '2:28'], ['1005', 605000, '10:05'], ['5', 5000, '0:05'], ['39.90', 39900, '0:39.90'],
  ];
  cases.forEach(([raw, ms, text]) => assert.deepEqual(parseRaceTime(raw), { ms, text }, raw));
});

test('не время: секунды больше 59, ноль, длиннее часа, три знака долей, буквы', () => {
  [null, undefined, '', '  ', '75', '1:75', '0', '0:00', '12345', '1:2:3', '1.234', 'abc', '-39']
    .forEach((raw) => assert.equal(parseRaceTime(raw), null, String(raw)));
});

test('старты потока и подписи', () => {
  assert.deepEqual(startsOfStream(times, 'race').map((s) => s.no), [1, 2, 3, 4]);
  assert.deepEqual(startsOfStream(times, 'sprint').map((s) => s.distance), [25]);
  assert.deepEqual(startsOfStream(null, 'race'), []);
  assert.equal(startLabel(starts[2]), '3 · 50 m');
  assert.equal(strokeLabel('individual_medley'), 'IM');
  assert.equal(strokeLabel('medley_relay'), 'medley_relay', 'незнакомое имя — как есть');
});

test('время находится по пловцу и старту, а не по клетке', () => {
  assert.equal(timeOf(index, 7, starts[1]).time, '1:11.08');
  assert.equal(timeOf(index, 7, starts[0]), null, 'первую сотню пропустил — строки нет');
  assert.equal(timeOf(index, null, starts[1]), null, 'имя в клетке скрыто — пловца не знаем');
  assert.equal(timeOf(index, 7, null), null);
  assert.equal(enteredCount(index, [7, 9, 11], starts[0]), 1);
  assert.equal(enteredCount(index, [7, 9, 11], starts[1]), 1);
});

test('строки шторки: сохранённое — как записано, остальное пусто и вольным', () => {
  const rows = sheetRows(starts, index, 7);
  assert.deepEqual(rows.map((r) => [r.start.no, r.time, r.style, r.dive]), [
    [1, '', 'freestyle', null], [2, '1:11.08', 'freestyle', true], [3, '32.3', 'butterfly', true], [4, '', 'freestyle', null],
  ]);
});

test('прыжок: не тронут — как у предыдущего старта; на спине — нет и не наследуется', () => {
  let rows = sheetRows(starts, index, 7);
  assert.deepEqual(rows.map((_, i) => rowDive(rows, i)), [false, true, true, true], 'четвёртый — как третий');

  // Третий старт — на спине: прыжка нет, четвёртый берёт у второго.
  rows = rows.map((r, i) => (i === 2 ? { ...r, style: 'backstroke' } : r));
  assert.equal(canDive(rows[2]), false);
  assert.deepEqual(rows.map((_, i) => rowDive(rows, i)), [false, true, false, true]);

  // Тренер сам снял прыжок на четвёртом.
  rows = rows.map((r, i) => (i === 3 ? { ...r, dive: false } : r));
  assert.equal(rowDive(rows, 3), false);
});

test('на сервер уходят только изменённые строки', () => {
  const rows = sheetRows(starts, index, 7);
  assert.deepEqual(changedEntries(rows), [], 'ничего не трогали');

  // «32.3» ручной заливки и набранное «0:32.3» — одно время, не правка.
  assert.deepEqual(changedEntries(rows.map((r, i) => (i === 2 ? { ...r, time: '0:32.3' } : r))), []);

  const edited = rows.map((r, i) => {
    if (i === 0) return { ...r, time: '129' };                  // новое время
    if (i === 1) return { ...r, time: ' ' };                    // стёрли сохранённое
    if (i === 2) return { ...r, style: 'breaststroke' };        // сменили стиль
    return r;                                                   // пустое несохранённое — ничего
  });
  assert.deepEqual(changedEntries(edited), [
    { no: 1, time: '129', style: 'freestyle', dive: false },
    { no: 2, time: null },
    { no: 3, time: '32.3', style: 'breaststroke', dive: true },
  ]);
});

test('негодное время называет свой старт; пустое поле годится', () => {
  const rows = sheetRows(starts, index, 7);
  assert.equal(firstInvalid(rows), null);
  assert.equal(firstInvalid(rows.map((r, i) => (i === 3 ? { ...r, time: '75' } : r))), 4);
});

test('«Next lane»: по дорожкам заплыва, затем следующий заплыв; пустые клетки пропускает', () => {
  // Заплыв 1: дорожки 3 и 5; заплыв 2: дорожка 4.
  const cells = new Map([['3:1', 1], ['5:1', 2], ['4:2', 3]]);
  const occupant = (laneNo, heatNo) => cells.get(`${laneNo}:${heatNo}`) ?? null;
  const lanes = [3, 4, 5];
  assert.deepEqual(nextCell(lanes, 2, occupant, 3, 1), { laneNo: 5, heatNo: 1 });
  assert.deepEqual(nextCell(lanes, 2, occupant, 5, 1), { laneNo: 4, heatNo: 2 });
  assert.equal(nextCell(lanes, 2, occupant, 4, 2), null, 'дальше никого');
});
