// Юнит-тесты подписей сета ленты тренировок. Запуск: `npm --prefix client test`.

import '../workout/ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { rowEventLabel, setSummary, shortStyle } = await import('./feed-format.ts');

const row = (order_no, distance, style) => ({ order_no, distance, style });

test('однородный сет: всё в заголовке, у строк подписи нет', () => {
  const set = { rows: [row(1, '100', 'freestyle'), row(2, '100', 'freestyle')] };
  assert.equal(setSummary(set), ' · 2×100 free');
  assert.equal(rowEventLabel(set, set.rows[0]), null);
});

test('дистанция общая, стили разные: дистанция в заголовке, стиль у строки', () => {
  const set = { rows: [row(1, '100', 'freestyle'), row(1, '100', 'backstroke'), row(2, '100', 'individual_medley')] };
  assert.equal(setSummary(set), ' · 2×100');
  assert.equal(rowEventLabel(set, set.rows[1]), 'back');
  assert.equal(rowEventLabel(set, set.rows[2]), 'IM');
});

test('дистанции разные: заголовок пуст, у строки дистанция и стиль', () => {
  const set = { rows: [row(1, '100', 'freestyle'), row(2, '50', 'butterfly')] };
  assert.equal(setSummary(set), '');
  assert.equal(rowEventLabel(set, set.rows[1]), '50 fly');
  assert.equal(setSummary({ rows: [] }), '');
});

test('комплекс из базы приходит как individual_medley', () => {
  assert.equal(shortStyle('individual_medley'), 'IM');
});
