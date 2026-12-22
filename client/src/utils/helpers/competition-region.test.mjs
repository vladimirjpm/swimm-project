// Юнит-тест страны открытого протокола. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { competitionRegion } from './competition-region.ts';

const row = (competition_country) => ({ competition_country });

test('страна источника главнее строк и известна при пустом срезе', () => {
  assert.equal(competitionRegion('RUS', [], 'ISR'), 'RUS');
  assert.equal(competitionRegion('RUS', [row('ISR')], 'ISR'), 'RUS');
});

test('страна не задана — своя', () => {
  assert.equal(competitionRegion('', [row('RUS')], 'ISR'), 'ISR');
  assert.equal(competitionRegion(undefined, [], 'ISR'), 'ISR');
  assert.equal(competitionRegion(undefined, [row(null), row(undefined)], 'ISR'), 'ISR');
});

test('источник страны не знает — берём из строк, разные страны — своя', () => {
  assert.equal(competitionRegion(undefined, [row('RUS'), row('RUS')], 'ISR'), 'RUS');
  assert.equal(competitionRegion(undefined, [row('RUS'), row(null)], 'ISR'), 'ISR');
});
