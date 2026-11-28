// Юнит-тест бейджа рекорда в строке: рекорд держит самое быстрое время, а не всякое,
// что быстрее старого. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { pickRecordMarks } from './record-best-marks-model.ts';

const age14 = { kind: 'age', scope: '14', key: 'mixed|25m|individual_medley|4X100m|age|14' };
const age15 = { kind: 'age', scope: '15', key: 'mixed|25m|individual_medley|4X100m|age|15' };
const open = { kind: 'national', scope: null, key: 'mixed|25m|individual_medley|4X100m|national|' };

test('16862, эстафета 600: две команды бьют старый рекорд — бейдж только у быстрейшей', () => {
  const marks = pickRecordMarks([
    { id: 1, seconds: 257.52, beaten: [age14] },
    { id: 2, seconds: 258.62, beaten: [age14] },
    { id: 3, seconds: 262.0, beaten: [age15] },
  ]);
  assert.deepEqual(marks.get(1), { kind: 'age', scope: '14' });
  assert.equal(marks.has(2), false);
  // 3-я команда — другая ступень: её рекорд ступени остаётся.
  assert.deepEqual(marks.get(3), { kind: 'age', scope: '15' });
});

test('обогнали по старшему классу — держит младший, если там быстрейшая', () => {
  const marks = pickRecordMarks([
    { id: 'a', seconds: 50.0, beaten: [open, age14] },
    { id: 'b', seconds: 50.5, beaten: [open, age15] },
  ]);
  assert.deepEqual(marks.get('a'), { kind: 'national', scope: null });
  assert.deepEqual(marks.get('b'), { kind: 'age', scope: '15' });
});

test('ничья с лучшим временем — рекорд у обеих', () => {
  const marks = pickRecordMarks([
    { id: 1, seconds: 25.09, beaten: [age14] },
    { id: 2, seconds: 25.09, beaten: [age14] },
  ]);
  assert.equal(marks.size, 2);
});

test('ничего не побито или время не число — бейджа нет', () => {
  const marks = pickRecordMarks([
    { id: 1, seconds: 30, beaten: [] },
    { id: 2, seconds: Number.NaN, beaten: [age14] },
  ]);
  assert.equal(marks.size, 0);
});
