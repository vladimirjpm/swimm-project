// Юнит-тест подписи полосы рекорда. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { recordBandLabel } from './record-band.ts';

test('полоса без нижней границы — «≤N», в том числе после категории', () => {
  assert.equal(recordBandLabel('0-17'), '≤17');
  assert.equal(recordBandLabel('junior 0-18'), 'junior ≤18');
});

test('остальные ступени не меняются', () => {
  for (const s of ['', '10', '15', '45-49', '14-17', 'masters 100-104', 'open'])
    assert.equal(recordBandLabel(s), s);
});
