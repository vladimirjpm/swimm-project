// Юнит-тест лидера плитки Champions. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { championsLeader } from './champions-model.ts';

const swim = (points) => ({ international_points: points });
const a = { swimmer_id: 1, gold: 4 };
const b = { swimmer_id: 2, gold: 4 };

test('очки есть — лучший заплыв, медали не важны', () => {
  const best = swim(800);
  const overview = { best_swim: null, best_swim_male: swim(700), best_swim_female: best, top_medalists: [a] };
  assert.deepEqual(championsLeader(overview, true), { by: 'points', swim: best });
  assert.deepEqual(championsLeader(overview, false), { by: 'points', swim: best });
});

test('очков нет — первый титулованный и число равных ему', () => {
  assert.deepEqual(championsLeader({ top_medalists: [a, b] }, true), { by: 'medals', swimmer: a, tied: [b] });
  assert.deepEqual(championsLeader({ top_medalists: [a] }, true), { by: 'medals', swimmer: a, tied: [] });
});

test('очков нет и медалей не вручали — лидера нет', () => {
  assert.equal(championsLeader({ top_medalists: [a] }, false), null);
  assert.equal(championsLeader({ top_medalists: [] }, true), null);
  assert.equal(championsLeader({}, true), null);
});
